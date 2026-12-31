namespace Microtok.Tests;

using Microtok.Core;

public sealed class PackageTests : IDisposable
{
    readonly string _folder = Directory.CreateTempSubdirectory("microtok-tests").FullName;

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    [Fact]
    public void Reads_what_it_writes()
    {
        var manifest = Packages.Manifest();
        var package = MicrogamePackage.Read(Packages.Make(manifest));
        Assert.Equal(manifest, package.Manifest);
        Assert.Equal("{}"u8.ToArray(), package.Files[MicrogamePackage.GameFile]);
    }

    [Theory]
    [InlineData("../evil.json")]
    [InlineData("/evil.json")]
    [InlineData("a/../../evil.json")]
    [InlineData("..\\evil.json")]
    [InlineData("script.gd")]
    [InlineData("scene.tscn")]
    [InlineData("mod.dll")]
    [InlineData("Upper.json")]
    [InlineData("game.json")] // Twice.
    public void Refuses_files_that_have_no_business_there(string path) =>
        Assert.Throws<InvalidPackageException>(() => MicrogamePackage.Read(Packages.MakeRaw((path, "{}"u8.ToArray()))));

    [Fact]
    public void Refuses_a_file_that_lies_about_its_type() =>
        Assert.Throws<InvalidPackageException>(() => MicrogamePackage.Read(Packages.MakeRaw(("a.png", "MZ, honest"u8.ToArray()))));

    [Fact]
    public void Checks_picture_sizes()
    {
        static byte[] Png(byte widthHigh) =>
            [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0, 0, 0, 13, .. "IHDR"u8, 0, 0, widthHigh, 0, 0, 0, 1, 0];
        MicrogamePackage.Read(Packages.MakeRaw(("ok.png", Png(1))));
        Assert.Throws<InvalidPackageException>(() => MicrogamePackage.Read(Packages.MakeRaw(("huge.png", Png(255)))));
    }

    [Fact]
    public void Refuses_a_zip_bomb()
    {
        byte[] bomb = Packages.MakeRaw(("bomb.json", new byte[MicrogamePackage.MaxUnpackedBytes + 1]));
        Assert.True(bomb.Length < MicrogamePackage.MaxPackedBytes);
        Assert.Throws<InvalidPackageException>(() => MicrogamePackage.Read(bomb));
    }

    [Fact]
    public void Refuses_garbage() => Assert.Throws<InvalidPackageException>(() => MicrogamePackage.Read([1, 2, 3]));

    [Fact]
    public void Refuses_a_newer_format_and_disguised_text()
    {
        Assert.Throws<InvalidPackageException>(() => (Packages.Manifest() with { Format = 99 }).Validate());
        Assert.Throws<InvalidPackageException>(() => (Packages.Manifest() with { Title = "a\u202Eb" }).Validate());
        Assert.Throws<InvalidPackageException>(() => (Packages.Manifest() with { Title = null! }).Validate());
    }

    [Fact]
    public void Library_imports_exports_and_survives_a_broken_file()
    {
        var library = new MicrogameLibrary(Path.Combine(_folder, "library"));
        Assert.Empty(library.List());
        var manifest = library.Import(Packages.Make());
        File.WriteAllText(Path.Combine(_folder, "library", "broken.microtok"), "nope");
        Assert.Equal([manifest], library.List());

        string exported = Path.Combine(_folder, "exported.microtok");
        library.ExportFile(manifest.Id, exported);
        library.Delete(manifest.Id);
        Assert.Empty(library.List());
        Assert.Equal(manifest, library.ImportFile(exported));
    }
}
