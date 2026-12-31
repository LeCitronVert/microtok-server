namespace Microtok.Tests;

using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microtok.Core;
using Microtok.Core.Sharing;
using Microtok.Server;

/// <summary>The game's own client against the real server.</summary>
public sealed class ServerTests : IDisposable
{
    readonly string _folder = Directory.CreateTempSubdirectory("microtok-tests").FullName;
    readonly WebApplicationFactory<Program> _server;

    public ServerTests() => _server = new WebApplicationFactory<Program>().WithWebHostBuilder(b => Configure(b, ""));

    void Configure(IWebHostBuilder builder, string approval) => builder.UseSetting("MICROTOK_DATA", _folder).UseSetting("MICROTOK_APPROVAL", approval);

    public void Dispose()
    {
        _server.Dispose();
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        Directory.Delete(_folder, recursive: true);
    }

    ServerSharing Player() => new("Test", "http://localhost", ServerSharing.NewPlayerSecret(), _server.Server.CreateHandler());
    Store Store => _server.Services.GetRequiredService<Store>();

    [Fact]
    public async Task Shares_a_microgame()
    {
        var manifest = Packages.Manifest();
        byte[] package = Packages.Make(manifest);
        using var author = Player();
        using var other = Player();
        Assert.True((await other.Info()).Publishing);

        // Public at once unless approval is turned on.
        Assert.Equal(PublishOutcome.Public, await author.Publish(package));
        var item = Assert.Single((await other.Browse("PIE")).Items);
        Assert.Equal((manifest.Id.ToString(), manifest.Title), (item.Id, item.Title));
        Assert.Empty((await other.Browse("100%")).Items);
        Assert.Equal(package, await other.Download(item.Id));
    }

    [Fact]
    public async Task Only_the_author_can_update_or_delete()
    {
        var manifest = Packages.Manifest();
        using var author = Player();
        using var other = Player();
        await author.Publish(Packages.Make(manifest));
        await author.Publish(Packages.Make(manifest with { Title = "Better" }));
        await Assert.ThrowsAsync<SharingException>(() => other.Publish(Packages.Make(manifest with { Title = "Stolen" })));
        await Assert.ThrowsAsync<SharingException>(() => other.Delete(manifest.Id.ToString()));
        Assert.Equal("Better", Assert.Single((await other.Browse()).Items).Title);

        await author.Delete(manifest.Id.ToString());
        Assert.Empty((await other.Browse()).Items);
        await Assert.ThrowsAsync<SharingException>(() => other.Download(manifest.Id.ToString()));
    }

    [Fact]
    public async Task Refuses_invalid_packages_and_says_why()
    {
        using var player = Player();
        var error = await Assert.ThrowsAsync<SharingException>(() => player.Publish(Packages.MakeRaw(("mod.dll", [1]))));
        Assert.Contains("mod.dll", error.Message);
        error = await Assert.ThrowsAsync<SharingException>(() => player.Publish(Packages.Make(Packages.Manifest("Hitl3r"))));
        Assert.Contains("title", error.Message);
        Assert.Empty((await player.Browse()).Items);
    }

    [Fact]
    public async Task Reports_and_bans()
    {
        var manifest = Packages.Manifest();
        string id = manifest.Id.ToString();
        using var author = Player();
        using var other = Player();
        await author.Publish(Packages.Make(manifest));
        await other.Report(id, "rude\u001b[2J");
        await other.Report(id, "again");
        var reported = Assert.Single(Store.Reported());
        Assert.Equal((1, "rude[2J"), (reported.Reports, reported.Reasons));

        Assert.True(Store.BanOwnerOf(manifest.Id));
        Assert.Empty((await other.Browse()).Items);
        await Assert.ThrowsAsync<SharingException>(() => author.Publish(Packages.Make()));
    }

    [Fact]
    public async Task Waits_for_approval_when_turned_on()
    {
        using var server = new WebApplicationFactory<Program>().WithWebHostBuilder(b => Configure(b, "on"));
        var store = server.Services.GetRequiredService<Store>();
        using var author = new ServerSharing("Test", "http://localhost", ServerSharing.NewPlayerSecret(), server.Server.CreateHandler());
        using var other = new ServerSharing("Test", "http://localhost", ServerSharing.NewPlayerSecret(), server.Server.CreateHandler());
        var manifest = Packages.Manifest("First");
        string id = manifest.Id.ToString();
        byte[] first = Packages.Make(manifest);

        Assert.Equal(PublishOutcome.WaitingForApproval, await author.Publish(first));
        Assert.Empty((await other.Browse()).Items);
        await Assert.ThrowsAsync<SharingException>(() => other.Download(id));
        // The id is already the author's.
        await Assert.ThrowsAsync<SharingException>(() => other.Publish(first));

        // Changed after the moderator looked: that approval is worth nothing.
        string seen = Assert.Single(store.Pending()).Version;
        first = Packages.Make(manifest with { Title = "Changed" });
        await author.Publish(first);
        Assert.False(store.Approve(manifest.Id, seen));
        Assert.True(store.Approve(manifest.Id, store.Pending()[0].Version));
        Assert.Equal(first, await other.Download(id));

        // An update waits too, and the public version stays, even if the update is refused.
        await author.Publish(Packages.Make(manifest with { Title = "Update" }));
        Assert.True(Assert.Single(store.Pending()).IsUpdate);
        Assert.Equal("Changed", Assert.Single((await other.Browse()).Items).Title);
        Assert.True(store.Reject(manifest.Id));
        Assert.Equal(first, await other.Download(id));
        Assert.Empty(store.Pending());

        // Nothing of a banned player stays in the list.
        await author.Publish(Packages.Make());
        Assert.True(store.BanOwnerOf(manifest.Id));
        Assert.Empty(store.Pending());
        Assert.Single(Directory.GetFiles(Path.Combine(_folder, "packages")));
    }

    [Fact]
    public void Three_reports_hide_a_microgame_until_a_moderator_decides()
    {
        var manifest = Packages.Manifest();
        void Publish() => Store.Publish("owner", manifest, Packages.Make(manifest), approval: false);
        bool Visible() => Store.FindPackage(manifest.Id) != null;
        void Report(int player, int address) => Store.Report($"player {player}", $"address {address}", manifest.Id, "rude");

        Publish();
        // One troll with many identities, then one with many addresses but a single identity.
        for (int i = 0; i < 5; i++) Report(i, 0);
        for (int i = 0; i < 5; i++) Report(0, i);
        Assert.True(Visible());
        Report(10, 1);
        Assert.True(Visible());
        Report(11, 2);
        Assert.False(Visible());

        // Its author can't bring it back.
        Publish();
        Assert.False(Visible());

        Assert.True(Store.Clear(manifest.Id));
        Assert.Empty(Store.Reported());
        for (int i = 0; i < 5; i++) Report(i, i);
        Assert.True(Visible());
        // Still listed.
        Assert.Equal(5, Assert.Single(Store.Reported()).Reports);

        // A new version isn't the one that was looked at.
        Publish();
        Report(20, 20);
        Assert.False(Visible());
    }

    [Fact]
    public async Task Pages()
    {
        using var player = Player();
        // Straight to the store: the server only takes 20 uploads an hour.
        for (int i = 0; i < 31; i++)
        {
            var manifest = Packages.Manifest($"Game {i}");
            Store.Publish("owner", manifest, Packages.Make(manifest), approval: false);
        }
        var first = await player.Browse();
        var second = await player.Browse(page: 2);
        Assert.Equal((30, true), (first.Items.Count, first.HasMore));
        Assert.Equal((1, false), (second.Items.Count, second.HasMore));
    }

    [Theory]
    [InlineData("https://example.com", true)]
    [InlineData("http://localhost:8090", true)]
    [InlineData("http://example.com", false)]
    [InlineData("file:///etc", false)]
    [InlineData("example", false)]
    public void Only_accepts_safe_addresses(string address, bool valid) => Assert.Equal(valid, ServerSharing.TryParseAddress(address, out _));
}
