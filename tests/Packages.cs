namespace Microtok.Tests;

using System.IO.Compression;
using Microtok.Core;

static class Packages
{
    public static MicrogameManifest Manifest(string title = "Dodge the pie") => new(MicrogamePackage.CurrentFormat, Guid.NewGuid(), title, "Shion");

    public static byte[] Make(MicrogameManifest? manifest = null) =>
        new MicrogamePackage(manifest ?? Manifest(), new Dictionary<string, byte[]> { [MicrogamePackage.GameFile] = "{}"u8.ToArray() }).Write();

    /// <summary>A zip without any of our checks, with a valid manifest and game.json, plus these files.</summary>
    public static byte[] MakeRaw(params (string Path, byte[] Data)[] files)
    {
        using var stream = new MemoryStream(Make());
        using var copy = new MemoryStream();
        stream.CopyTo(copy);
        using (var zip = new ZipArchive(copy, ZipArchiveMode.Update, leaveOpen: true))
        {
            foreach (var (path, data) in files)
            {
                using var entry = zip.CreateEntry(path).Open();
                entry.Write(data);
            }
        }
        return copy.ToArray();
    }
}
