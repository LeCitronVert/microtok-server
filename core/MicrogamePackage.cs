namespace Microtok.Core;

using System.Buffers.Binary;
using System.IO.Compression;
using System.Text.Json;
using System.Text.RegularExpressions;

/// <summary>The message can be shown to the player.</summary>
public sealed class InvalidPackageException(string message) : Exception(message);

/// <summary>
/// A .microtok file: a zip with manifest.json, game.json (the microgame, as made by the editor) and its pictures and sounds.
/// Every way of sharing moves this same file, and everything received goes through <see cref="Read"/>, on the server and in the game.
/// A microgame is only ever data, never code: that keeps strangers' microgames safe to play, and possible on consoles.
/// </summary>
public sealed partial class MicrogamePackage
{
    public const string Extension = ".microtok";
    public const string ManifestFile = "manifest.json", GameFile = "game.json";
    public const int CurrentFormat = 1;

    public const int MaxPackedBytes = 8 * 1024 * 1024;
    public const int MaxUnpackedBytes = 32 * 1024 * 1024;
    public const int MaxFiles = 256;
    public const int MaxPictureSize = 2048;

    public MicrogameManifest Manifest { get; }
    /// <summary>Everything but the manifest, by path in the package.</summary>
    public IReadOnlyDictionary<string, byte[]> Files { get; }

    /// <summary>Throws <see cref="InvalidPackageException"/> when something in it can't be accepted.</summary>
    public MicrogamePackage(MicrogameManifest manifest, IReadOnlyDictionary<string, byte[]> files)
    {
        manifest.Validate();
        if (!files.ContainsKey(GameFile)) throw new InvalidPackageException($"{GameFile} is missing.");
        // The manifest counts as a file too.
        if (files.Count + 1 > MaxFiles) throw new InvalidPackageException($"Too many files ({MaxFiles} max).");
        if (files.Values.Sum(f => (long)f.Length) > MaxUnpackedBytes) throw new InvalidPackageException("The microgame is too big.");
        foreach (var (path, data) in files) CheckFile(path, data);
        Manifest = manifest;
        Files = files;
    }

    public byte[] Write()
    {
        using var stream = new MemoryStream();
        using (var zip = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true))
        {
            Add(zip, ManifestFile, JsonSerializer.SerializeToUtf8Bytes(Manifest, CoreJson.Default.MicrogameManifest));
            foreach (var (path, data) in Files) Add(zip, path, data);
        }
        if (stream.Length > MaxPackedBytes) throw new InvalidPackageException($"The microgame is too big ({MaxPackedBytes / 1024 / 1024} MB max).");
        return stream.ToArray();
    }

    static void Add(ZipArchive zip, string path, byte[] data)
    {
        using var entry = zip.CreateEntry(path).Open();
        entry.Write(data);
    }

    /// <summary>Throws <see cref="InvalidPackageException"/> for anything that isn't a proper package.</summary>
    public static MicrogamePackage Read(byte[] package)
    {
        if (package.Length > MaxPackedBytes) throw new InvalidPackageException("The file is too big.");
        try
        {
            using var zip = new ZipArchive(new MemoryStream(package), ZipArchiveMode.Read);
            if (zip.Entries.Count > MaxFiles) throw new InvalidPackageException($"Too many files ({MaxFiles} max).");
            var files = new Dictionary<string, byte[]>();
            int left = MaxUnpackedBytes;
            foreach (var entry in zip.Entries)
            {
                byte[] data = Unpack(entry, left);
                left -= data.Length;
                if (!files.TryAdd(entry.FullName, data)) throw new InvalidPackageException($"{entry.FullName} is there twice.");
            }
            if (!files.Remove(ManifestFile, out byte[]? json)) throw new InvalidPackageException($"{ManifestFile} is missing.");
            var manifest = JsonSerializer.Deserialize(json, CoreJson.Default.MicrogameManifest) ?? throw new InvalidPackageException($"{ManifestFile} is empty.");
            return new MicrogamePackage(manifest, files);
        }
        catch (Exception e) when (e is InvalidDataException or JsonException or IOException or NotSupportedException)
        {
            throw new InvalidPackageException("This isn't a valid Microtok file.");
        }
    }

    /// <summary>Counts what really comes out: the size written in a zip can lie.</summary>
    static byte[] Unpack(ZipArchiveEntry entry, int max)
    {
        using var input = entry.Open();
        using var output = new MemoryStream();
        var buffer = new byte[81920];
        int read;
        while ((read = input.Read(buffer)) > 0)
        {
            if (output.Length + read > max) throw new InvalidPackageException("The microgame is too big.");
            output.Write(buffer, 0, read);
        }
        return output.ToArray();
    }

    static void CheckFile(string path, byte[] data)
    {
        if (path.Length > 100 || path == ManifestFile || !AllowedPath().IsMatch(path)) throw new InvalidPackageException($"File not allowed: {path}");
        bool valid = Path.GetExtension(path) switch
        {
            ".json" => IsJson(data),
            ".png" => IsPng(data),
            ".ogg" => data.AsSpan().StartsWith("OggS"u8),
            ".wav" => data.Length >= 12 && data.AsSpan().StartsWith("RIFF"u8) && data.AsSpan(8).StartsWith("WAVE"u8),
            _ => false,
        };
        if (!valid) throw new InvalidPackageException($"{path} isn't a valid {Path.GetExtension(path)} file.");
    }

    static bool IsJson(byte[] data)
    {
        try
        {
            using var _ = JsonDocument.Parse(data);
            return true;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    /// <summary>Also checks its size: a tiny file can unpack to a gigantic picture.</summary>
    static bool IsPng(byte[] data)
    {
        if (data.Length < 24 || !data.AsSpan().StartsWith(PngSignature)) return false;
        uint width = BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(16)), height = BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(20));
        return width is > 0 and <= MaxPictureSize && height is > 0 and <= MaxPictureSize;
    }

    static ReadOnlySpan<byte> PngSignature => [0x89, (byte)'P', (byte)'N', (byte)'G', 0x0D, 0x0A, 0x1A, 0x0A];

    // Lowercase only: "A.png" and "a.png" are the same file on some systems. No dots in names, so no "..".
    [GeneratedRegex(@"\A[a-z0-9_-]+(/[a-z0-9_-]+)*\.(json|png|ogg|wav)\z")]
    private static partial Regex AllowedPath();
}
