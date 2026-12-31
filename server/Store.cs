namespace Microtok.Server;

using System.Security.Cryptography;
using Microsoft.Data.Sqlite;
using Microtok.Core;
using Microtok.Core.Sharing;

public enum PublishResult { Published, Pending, NotOwner, Banned }

/// <param name="Version">Of the file. Approving takes it too: what gets public is what was looked at, even if a new version came since.</param>
/// <param name="IsUpdate">An earlier version is public, and stays so meanwhile.</param>
public sealed record PendingMicrogame(string Id, string Version, string Title, string Author, string Description, bool IsUpdate);

public sealed record ReportedMicrogame(string Id, string Title, string Author, bool Hidden, int Reports, string Reasons);

/// <summary>Everything the server keeps, in one folder: microtok.db and packages/. Back that up and you have it all.</summary>
public sealed class Store
{
    const int PageSize = 30;
    public const int ReportsToHide = 3;

    readonly string _packages;
    readonly string _connection;

    public Store(string folder)
    {
        _packages = Path.Combine(folder, "packages");
        Directory.CreateDirectory(_packages);
        _connection = new SqliteConnectionStringBuilder { DataSource = Path.Combine(folder, "microtok.db"), ForeignKeys = true }.ToString();
        Execute("""
            PRAGMA journal_mode = WAL;
            CREATE TABLE IF NOT EXISTS microgames (
                id TEXT PRIMARY KEY, owner TEXT NOT NULL, title TEXT NOT NULL, author TEXT NOT NULL, description TEXT NOT NULL,
                updated INTEGER NOT NULL, hidden INTEGER NOT NULL DEFAULT 0, reviewed INTEGER NOT NULL DEFAULT 0);
            CREATE INDEX IF NOT EXISTS microgames_updated ON microgames (updated);
            CREATE TABLE IF NOT EXISTS reports (
                microgame TEXT NOT NULL REFERENCES microgames ON DELETE CASCADE, reporter TEXT NOT NULL, address TEXT NOT NULL, reason TEXT NOT NULL,
                PRIMARY KEY (microgame, reporter));
            CREATE TABLE IF NOT EXISTS pending (
                id TEXT PRIMARY KEY, owner TEXT NOT NULL, version TEXT NOT NULL, title TEXT NOT NULL, author TEXT NOT NULL,
                description TEXT NOT NULL, sent INTEGER NOT NULL);
            CREATE TABLE IF NOT EXISTS bans (owner TEXT PRIMARY KEY);
            """);
    }

    string PackagePath(Guid id) => Path.Combine(_packages, id + MicrogamePackage.Extension);
    /// <summary>Waiting for approval. Never served to players.</summary>
    string PendingPath(Guid id) => Path.Combine(_packages, id + ".pending" + MicrogamePackage.Extension);

    public SharedPage Browse(string search, int page)
    {
        var items = Query("""
            SELECT id, title, author, description, updated FROM microgames
            WHERE hidden = 0 AND ($search = '' OR instr(lower(title), lower($search)) OR instr(lower(author), lower($search)))
            ORDER BY updated DESC, id LIMIT $limit OFFSET $offset
            """,
            r => new SharedMicrogame(r.GetString(0), r.GetString(1), r.GetString(2), r.GetString(3), DateTimeOffset.FromUnixTimeSeconds(r.GetInt64(4))),
            ("$search", search), ("$limit", PageSize + 1), ("$offset", (long)(page - 1) * PageSize));
        return new SharedPage([.. items.Take(PageSize)], items.Count > PageSize);
    }

    /// <summary>Null when it doesn't exist or is hidden.</summary>
    public string? FindPackage(Guid id) => IsVisible(id) ? PackagePath(id) : null;

    bool IsVisible(Guid id) => Query("SELECT 1 FROM microgames WHERE id = $id AND hidden = 0", _ => true, ("$id", id.ToString())).Count > 0;

    /// <param name="approval">Keeps it waiting for a moderator, updates included: an approved microgame could become anything otherwise.</param>
    public PublishResult Publish(string owner, MicrogameManifest manifest, byte[] package, bool approval) => Exclusive(connection =>
    {
        if (Query(connection, "SELECT 1 FROM bans WHERE owner = $owner", _ => true, ("$owner", owner)).Count > 0) return PublishResult.Banned;
        if (OwnerOf(connection, manifest.Id) is { } current && current != owner) return PublishResult.NotOwner;

        string path = PendingPath(manifest.Id), temporary = path + ".tmp";
        File.WriteAllBytes(temporary, package);
        File.Move(temporary, path, overwrite: true);
        Execute(connection, """
            INSERT OR REPLACE INTO pending (id, owner, version, title, author, description, sent)
            VALUES ($id, $owner, $version, $title, $author, $description, $sent)
            """,
            ("$id", manifest.Id.ToString()), ("$owner", owner), ("$version", Convert.ToHexStringLower(SHA256.HashData(package))[..12]),
            ("$title", manifest.Title), ("$author", manifest.Author), ("$description", manifest.Description), ("$sent", Now()));
        if (approval) return PublishResult.Pending;
        MakePublic(connection, manifest.Id, reviewed: false);
        return PublishResult.Published;
    });

    /// <param name="reviewed">A moderator looked at this version. Never carried over from the one before.</param>
    void MakePublic(SqliteConnection connection, Guid id, bool reviewed)
    {
        File.Move(PendingPath(id), PackagePath(id), overwrite: true);
        // An update keeps a hidden microgame hidden.
        Execute(connection, """
            INSERT INTO microgames (id, owner, title, author, description, updated, reviewed)
            SELECT id, owner, title, author, description, $now, $reviewed FROM pending WHERE id = $id
            ON CONFLICT (id) DO UPDATE SET title = excluded.title, author = excluded.author, description = excluded.description, updated = excluded.updated,
                reviewed = excluded.reviewed;
            DELETE FROM pending WHERE id = $id
            """, ("$id", id.ToString()), ("$now", Now()), ("$reviewed", reviewed));
    }

    /// <summary>Returns false when this player didn't publish it.</summary>
    public bool Delete(string owner, Guid id) => Exclusive(connection =>
    {
        if (OwnerOf(connection, id) != owner) return false;
        Execute(connection, "DELETE FROM microgames WHERE id = $id; DELETE FROM pending WHERE id = $id", ("$id", id.ToString()));
        File.Delete(PackagePath(id));
        File.Delete(PendingPath(id));
        return true;
    });

    /// <summary>
    /// Once per player and microgame. Hides it after <see cref="ReportsToHide"/> reports from different addresses, unless a moderator
    /// already found nothing wrong with this version. Returns false when there's no such microgame.
    /// </summary>
    /// <param name="address">Tells addresses apart, without being one: see AddressMark in Program.cs.</param>
    public bool Report(string reporter, string address, Guid id, string reason) => Exclusive(connection =>
    {
        if (Query(connection, "SELECT 1 FROM microgames WHERE id = $id AND hidden = 0", _ => true, ("$id", id.ToString())).Count == 0) return false;
        Execute(connection, """
            INSERT OR IGNORE INTO reports (microgame, reporter, address, reason) VALUES ($id, $reporter, $address, $reason);
            UPDATE microgames SET hidden = 1 WHERE id = $id AND reviewed = 0
                AND (SELECT count(DISTINCT address) FROM reports WHERE microgame = $id) >= $limit
            """,
            ("$id", id.ToString()), ("$reporter", reporter), ("$address", address), ("$reason", reason), ("$limit", ReportsToHide));
        return true;
    });

    // ---------------- Moderation (see Moderation.cs) ----------------

    /// <summary>Oldest first.</summary>
    public IReadOnlyList<PendingMicrogame> Pending() => Query("""
        SELECT p.id, p.version, p.title, p.author, p.description, m.id IS NOT NULL FROM pending p LEFT JOIN microgames m ON m.id = p.id ORDER BY p.sent
        """,
        r => new PendingMicrogame(r.GetString(0), r.GetString(1), r.GetString(2), r.GetString(3), r.GetString(4), r.GetBoolean(5)));

    /// <summary>Returns false when this version isn't the one waiting, or not anymore.</summary>
    public bool Approve(Guid id, string version) => Exclusive(connection =>
    {
        if (Query(connection, "SELECT 1 FROM pending WHERE id = $id AND version = $version", _ => true, ("$id", id.ToString()), ("$version", version)).Count == 0) return false;
        MakePublic(connection, id, reviewed: true);
        return true;
    });

    /// <summary>Refuses what's waiting. An earlier version that is public stays.</summary>
    public bool Reject(Guid id) => Exclusive(connection =>
    {
        if (Execute(connection, "DELETE FROM pending WHERE id = $id", ("$id", id.ToString())) == 0) return false;
        File.Delete(PendingPath(id));
        return true;
    });

    public IReadOnlyList<ReportedMicrogame> Reported() => Query("""
        SELECT id, title, author, hidden, count(*), group_concat(reason, ' | ') FROM microgames JOIN reports ON microgame = id
        GROUP BY id ORDER BY count(*) DESC
        """,
        r => new ReportedMicrogame(r.GetString(0), r.GetString(1), r.GetString(2), r.GetBoolean(3), r.GetInt32(4), r.GetString(5)));

    public bool Hide(Guid id) => Execute("UPDATE microgames SET hidden = 1 WHERE id = $id", ("$id", id.ToString())) > 0;

    /// <summary>Nothing wrong with it: shows it, forgets its reports, and new ones can't hide it until its author changes it.</summary>
    public bool Clear(Guid id) => Exclusive(connection =>
    {
        Execute(connection, "DELETE FROM reports WHERE microgame = $id", ("$id", id.ToString()));
        return Execute(connection, "UPDATE microgames SET hidden = 0, reviewed = 1 WHERE id = $id", ("$id", id.ToString())) > 0;
    });

    /// <summary>Bans whoever published this microgame, hides everything they published and refuses what they have waiting.</summary>
    public bool BanOwnerOf(Guid id) => Exclusive(connection =>
    {
        if (OwnerOf(connection, id) is not { } owner) return false;
        foreach (string pending in Query(connection, "SELECT id FROM pending WHERE owner = $owner", r => r.GetString(0), ("$owner", owner)))
            File.Delete(PendingPath(Guid.Parse(pending)));
        Execute(connection, """
            INSERT OR IGNORE INTO bans (owner) VALUES ($owner);
            UPDATE microgames SET hidden = 1 WHERE owner = $owner;
            DELETE FROM pending WHERE owner = $owner
            """, ("$owner", owner));
        return true;
    });

    static string? OwnerOf(SqliteConnection connection, Guid id) =>
        Query(connection, "SELECT owner FROM microgames WHERE id = $id UNION SELECT owner FROM pending WHERE id = $id", r => r.GetString(0), ("$id", id.ToString())).FirstOrDefault();

    static long Now() => DateTimeOffset.UtcNow.ToUnixTimeSeconds();

    // ---------------- SQLite ----------------

    /// <summary>
    /// For what touches the database and files: one at a time, so they always match. SQLite's own lock, because the moderation
    /// commands are another process than the server.
    /// </summary>
    T Exclusive<T>(Func<SqliteConnection, T> action)
    {
        using var connection = Open();
        using var transaction = connection.BeginTransaction();
        T result = action(connection);
        transaction.Commit();
        return result;
    }

    int Execute(string sql, params (string Name, object Value)[] parameters)
    {
        using var connection = Open();
        return Execute(connection, sql, parameters);
    }

    static int Execute(SqliteConnection connection, string sql, params (string Name, object Value)[] parameters)
    {
        using var command = Command(connection, sql, parameters);
        return command.ExecuteNonQuery();
    }

    List<T> Query<T>(string sql, Func<SqliteDataReader, T> read, params (string Name, object Value)[] parameters)
    {
        using var connection = Open();
        return Query(connection, sql, read, parameters);
    }

    static List<T> Query<T>(SqliteConnection connection, string sql, Func<SqliteDataReader, T> read, params (string Name, object Value)[] parameters)
    {
        using var command = Command(connection, sql, parameters);
        using var reader = command.ExecuteReader();
        var rows = new List<T>();
        while (reader.Read()) rows.Add(read(reader));
        return rows;
    }

    SqliteConnection Open()
    {
        var connection = new SqliteConnection(_connection);
        connection.Open();
        return connection;
    }

    static SqliteCommand Command(SqliteConnection connection, string sql, (string Name, object Value)[] parameters)
    {
        var command = connection.CreateCommand();
        command.CommandText = sql;
        foreach (var (name, value) in parameters) command.Parameters.AddWithValue(name, value);
        return command;
    }
}
