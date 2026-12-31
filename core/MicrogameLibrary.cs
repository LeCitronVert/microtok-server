namespace Microtok.Core;

/// <summary>The microgames on this device, one .microtok file each. Sharing by file is <see cref="ImportFile"/> and <see cref="ExportFile"/>.</summary>
public sealed class MicrogameLibrary(string folder)
{
    string PathOf(Guid id) => Path.Combine(folder, id + MicrogamePackage.Extension);

    /// <summary>Unreadable files are skipped: one broken microgame must not hide the others.</summary>
    public IReadOnlyList<MicrogameManifest> List()
    {
        if (!Directory.Exists(folder)) return [];
        var manifests = new List<MicrogameManifest>();
        foreach (string path in Directory.EnumerateFiles(folder, "*" + MicrogamePackage.Extension))
        {
            try
            {
                manifests.Add(ReadFile(path).Manifest);
            }
            catch (InvalidPackageException)
            {
            }
        }
        return [.. manifests.OrderBy(m => m.Title, StringComparer.OrdinalIgnoreCase)];
    }

    public MicrogamePackage Load(Guid id) => ReadFile(PathOf(id));

    /// <summary>Checks a package and adds it, replacing the version already there.</summary>
    public MicrogameManifest Import(byte[] package)
    {
        var manifest = MicrogamePackage.Read(package).Manifest;
        Directory.CreateDirectory(folder);
        // Never leaves half a file behind.
        string path = PathOf(manifest.Id), temporary = path + ".tmp";
        File.WriteAllBytes(temporary, package);
        File.Move(temporary, path, overwrite: true);
        return manifest;
    }

    public MicrogameManifest ImportFile(string path) => Import(ReadBytes(path));

    public void ExportFile(Guid id, string path) => File.Copy(PathOf(id), path, overwrite: true);

    public void Delete(Guid id) => File.Delete(PathOf(id));

    static MicrogamePackage ReadFile(string path) => MicrogamePackage.Read(ReadBytes(path));

    static byte[] ReadBytes(string path)
    {
        if (new FileInfo(path).Length > MicrogamePackage.MaxPackedBytes) throw new InvalidPackageException("The file is too big.");
        return File.ReadAllBytes(path);
    }
}
