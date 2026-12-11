using System.Security.Cryptography;
using System.Text;
using Microsoft.Data.Sqlite;
using Weft.Core.Protocol;

namespace Weft.Server;

public sealed record Machine(
    string Id, string Name, string Platform,
    DateTimeOffset EnrolledUtc, DateTimeOffset LastSeenUtc,
    string? Head, DateTimeOffset? HeadUpdatedUtc,
    DateTimeOffset? RevokedUtc = null,
    bool Pinned = false);

/// <remarks>
/// SQLite and the filesystem: a self-hosted server for a handful of machines should not
/// need Postgres. The server never holds the workspace key, so it cannot check a blob
/// against its name: objects are immutable, first writer wins, and a client detects a
/// wrong object on decryption.
/// </remarks>
public sealed partial class ServerStore
{
    private readonly string _connectionString;
    private readonly string _objectsDir;
    private readonly string _tempDir;
    private readonly string _trashDir;

    /// <summary>
    /// Serialises everything that decides whether an object is still wanted against the sweep.
    /// Without it a push can be told "already there" about an object the sweep is about to
    /// move, then publish a head that names it.
    /// </summary>
    private readonly SemaphoreSlim _gate = new(1, 1);

    public ServerStore(string dataDir)
    {
        Directory.CreateDirectory(dataDir);
        _objectsDir = Path.Combine(dataDir, "objects");
        _tempDir = Path.Combine(dataDir, "tmp");
        _trashDir = Path.Combine(dataDir, "trash");
        Directory.CreateDirectory(_objectsDir);
        Directory.CreateDirectory(_tempDir);

        _connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = Path.Combine(dataDir, "weft.db"),
            Mode = SqliteOpenMode.ReadWriteCreate,
            Pooling = true,
        }.ToString();

        Migrate();
    }

    private SqliteConnection Open()
    {
        var cx = new SqliteConnection(_connectionString);
        cx.Open();

        using var pragma = cx.CreateCommand();
        // WAL lets reads proceed during a write; busy_timeout turns lock contention into a wait.
        pragma.CommandText = "PRAGMA journal_mode=WAL; PRAGMA busy_timeout=5000; PRAGMA synchronous=NORMAL;";
        pragma.ExecuteNonQuery();

        return cx;
    }

    private void Migrate()
    {
        using var cx = Open();
        using var cmd = cx.CreateCommand();
        cmd.CommandText = """
            CREATE TABLE IF NOT EXISTS machines (
              id               TEXT PRIMARY KEY,
              name             TEXT NOT NULL,
              platform         TEXT NOT NULL,
              token_hash       BLOB NOT NULL,
              enrolled_utc     INTEGER NOT NULL,
              last_seen_utc    INTEGER NOT NULL,
              head             TEXT,
              head_updated_utc INTEGER,
              revoked_utc      INTEGER
            );
            CREATE UNIQUE INDEX IF NOT EXISTS ix_machines_token ON machines(token_hash);

            CREATE TABLE IF NOT EXISTS workspace (
              key         TEXT PRIMARY KEY,
              value       TEXT NOT NULL
            );

            -- What each head needs, as declared by the machine that pushed it.
            -- Keyed by head rather than by machine: the set is a function of the
            -- snapshot, so re-pushing an unchanged head changes nothing.
            CREATE TABLE IF NOT EXISTS pins (
              head    TEXT NOT NULL,
              object  TEXT NOT NULL,
              PRIMARY KEY (head, object)
            ) WITHOUT ROWID;

            -- Every head a machine has published, so a superseded one can be
            -- kept for the retention window instead of vanishing on the next push.
            CREATE TABLE IF NOT EXISTS head_history (
              machine_id      TEXT NOT NULL,
              head            TEXT NOT NULL,
              set_utc         INTEGER NOT NULL,
              superseded_utc  INTEGER,
              PRIMARY KEY (machine_id, head, set_utc)
            );

            CREATE TABLE IF NOT EXISTS push_sessions (
              id           TEXT PRIMARY KEY,
              machine_id   TEXT NOT NULL,
              created_utc  INTEGER NOT NULL
            );

            CREATE TABLE IF NOT EXISTS session_ids (
              session  TEXT NOT NULL,
              object   TEXT NOT NULL,
              PRIMARY KEY (session, object)
            ) WITHOUT ROWID;
            """;
        cmd.ExecuteNonQuery();

        AddColumnIfMissing(cx, "machines", "revoked_utc", "INTEGER");
    }

    /// <summary>SQLite has no ADD COLUMN IF NOT EXISTS: ask the schema first, so restarts stay idempotent.</summary>
    private static void AddColumnIfMissing(SqliteConnection cx, string table, string column, string type)
    {
        using var probe = cx.CreateCommand();
        probe.CommandText = $"SELECT COUNT(*) FROM pragma_table_info('{table}') WHERE name = $c";
        probe.Parameters.AddWithValue("$c", column);
        if (Convert.ToInt64(probe.ExecuteScalar()) > 0) return;

        using var alter = cx.CreateCommand();
        alter.CommandText = $"ALTER TABLE {table} ADD COLUMN {column} {type}";
        alter.ExecuteNonQuery();
    }

    /// <summary>
    /// Re-enrolling replaces the token instead of creating a duplicate, so a lost token is
    /// recoverable without orphaning what the machine already pushed.
    /// </summary>
    public (Machine Machine, string Token) Enrol(string id, string name, string platform)
    {
        var token = "wsk_" + Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(24));
        var now = DateTimeOffset.UtcNow;

        using var cx = Open();
        using var cmd = cx.CreateCommand();
        cmd.CommandText = """
            INSERT INTO machines (id, name, platform, token_hash, enrolled_utc, last_seen_utc)
            VALUES ($id, $name, $platform, $hash, $now, $now)
            ON CONFLICT(id) DO UPDATE SET
              name = $name, platform = $platform, token_hash = $hash, last_seen_utc = $now,
              -- Re-enrolling lifts a revocation, because it took the join secret
              -- to get here and that is the operator's own credential. It is also
              -- the only way back for a machine revoked by mistake.
              revoked_utc = NULL;
            """;
        cmd.Parameters.AddWithValue("$id", id);
        cmd.Parameters.AddWithValue("$name", name);
        cmd.Parameters.AddWithValue("$platform", platform);
        cmd.Parameters.AddWithValue("$hash", HashToken(token));
        cmd.Parameters.AddWithValue("$now", now.ToUnixTimeMilliseconds());
        cmd.ExecuteNonQuery();

        return (Find(id)!, token);
    }

    /// <summary>Also records that the machine was seen.</summary>
    public Machine? Authenticate(string token)
    {
        using var cx = Open();

        using var find = cx.CreateCommand();
        // Belt and braces: revocation already replaces the hash, but stating it here keeps a
        // future change to revocation storage from turning revoked machines back on.
        find.CommandText = "SELECT id FROM machines WHERE token_hash = $hash AND revoked_utc IS NULL";
        find.Parameters.AddWithValue("$hash", HashToken(token));

        // Looked up by hash: no loop whose duration depends on the secret.
        if (find.ExecuteScalar() is not string id) return null;

        using var touch = cx.CreateCommand();
        touch.CommandText = "UPDATE machines SET last_seen_utc = $now WHERE id = $id";
        touch.Parameters.AddWithValue("$now", DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
        touch.Parameters.AddWithValue("$id", id);
        touch.ExecuteNonQuery();

        return Find(id);
    }

    public Machine? Find(string id)
    {
        using var cx = Open();
        using var cmd = cx.CreateCommand();
        cmd.CommandText = """
            SELECT id, name, platform, enrolled_utc, last_seen_utc, head, head_updated_utc, revoked_utc,
                   EXISTS (SELECT 1 FROM pins p WHERE p.head = machines.head)
            FROM machines WHERE id = $id
            """;
        cmd.Parameters.AddWithValue("$id", id);

        using var r = cmd.ExecuteReader();
        return r.Read() ? Read(r) : null;
    }

    public IReadOnlyList<Machine> AllMachines()
    {
        using var cx = Open();
        using var cmd = cx.CreateCommand();
        cmd.CommandText = """
            SELECT id, name, platform, enrolled_utc, last_seen_utc, head, head_updated_utc, revoked_utc,
                   EXISTS (SELECT 1 FROM pins p WHERE p.head = machines.head)
            FROM machines ORDER BY name
            """;

        var list = new List<Machine>();
        using var r = cmd.ExecuteReader();
        while (r.Read()) list.Add(Read(r));
        return list;
    }

    /// <returns>False when no such machine, or it was already revoked.</returns>
    /// <remarks>
    /// The row and its pointer survive: a lost machine is when its last push matters most.
    /// The hash is replaced with random bytes, which no token can match without a SHA-256
    /// preimage.
    /// </remarks>
    public bool Revoke(string machineId)
    {
        using var cx = Open();
        using var cmd = cx.CreateCommand();
        cmd.CommandText = """
            UPDATE machines SET token_hash = $dead, revoked_utc = $now
            WHERE id = $id AND revoked_utc IS NULL
            """;
        cmd.Parameters.AddWithValue("$dead", RandomNumberGenerator.GetBytes(32));
        cmd.Parameters.AddWithValue("$now", DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
        cmd.Parameters.AddWithValue("$id", machineId);
        return cmd.ExecuteNonQuery() > 0;
    }

    /// <summary>Callers must already have checked the machine is their own.</summary>
    /// <remarks>
    /// Without a push session nothing declares what the head needs, so the machine reads as
    /// unpinned and garbage collection refuses to run until it pushes with one.
    /// </remarks>
    public void SetHead(string machineId, string snapshot)
    {
        _gate.Wait();
        try
        {
            using var cx = Open();
            using var tx = cx.BeginTransaction();
            MoveHead(cx, tx, machineId, snapshot, DateTimeOffset.UtcNow);
            tx.Commit();
        }
        finally { _gate.Release(); }
    }

    /// <summary>Keeps the history the retention window reads.</summary>
    private static void MoveHead(
        SqliteConnection cx, SqliteTransaction tx, string machineId, string snapshot, DateTimeOffset now)
    {
        string? oldHead = null;
        long? oldSet = null;
        using (var read = cx.CreateCommand())
        {
            read.Transaction = tx;
            read.CommandText = "SELECT head, head_updated_utc FROM machines WHERE id = $id";
            read.Parameters.AddWithValue("$id", machineId);
            using var r = read.ExecuteReader();
            if (r.Read())
            {
                oldHead = r.IsDBNull(0) ? null : r.GetString(0);
                oldSet = r.IsDBNull(1) ? null : r.GetInt64(1);
            }
        }

        if (oldHead is not null && oldHead != snapshot)
        {
            using var close = cx.CreateCommand();
            close.Transaction = tx;
            close.CommandText = """
                UPDATE head_history SET superseded_utc = $now
                WHERE machine_id = $id AND head = $old AND superseded_utc IS NULL
                """;
            close.Parameters.AddWithValue("$now", now.ToUnixTimeMilliseconds());
            close.Parameters.AddWithValue("$id", machineId);
            close.Parameters.AddWithValue("$old", oldHead);

            // A head set before history was recorded has no open row: write one, already superseded,
            // so the first push after an upgrade does not erase it.
            if (close.ExecuteNonQuery() == 0)
            {
                using var backfill = cx.CreateCommand();
                backfill.Transaction = tx;
                backfill.CommandText = """
                    INSERT OR IGNORE INTO head_history (machine_id, head, set_utc, superseded_utc)
                    VALUES ($id, $old, $set, $now)
                    """;
                backfill.Parameters.AddWithValue("$id", machineId);
                backfill.Parameters.AddWithValue("$old", oldHead);
                backfill.Parameters.AddWithValue("$set", oldSet ?? now.ToUnixTimeMilliseconds());
                backfill.Parameters.AddWithValue("$now", now.ToUnixTimeMilliseconds());
                backfill.ExecuteNonQuery();
            }
        }

        if (oldHead != snapshot)
        {
            using var open = cx.CreateCommand();
            open.Transaction = tx;
            open.CommandText = """
                INSERT OR IGNORE INTO head_history (machine_id, head, set_utc) VALUES ($id, $head, $now)
                """;
            open.Parameters.AddWithValue("$id", machineId);
            open.Parameters.AddWithValue("$head", snapshot);
            open.Parameters.AddWithValue("$now", now.ToUnixTimeMilliseconds());
            open.ExecuteNonQuery();
        }

        using var cmd = cx.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = "UPDATE machines SET head = $head, head_updated_utc = $now WHERE id = $id";
        cmd.Parameters.AddWithValue("$head", snapshot);
        cmd.Parameters.AddWithValue("$now", now.ToUnixTimeMilliseconds());
        cmd.Parameters.AddWithValue("$id", machineId);
        cmd.ExecuteNonQuery();
    }

    /// <summary>
    /// Records the first fingerprint, then refuses one that disagrees: otherwise a machine with
    /// another key uploads objects nobody can decrypt, and it surfaces much later elsewhere.
    /// </summary>
    public bool ClaimOrMatchFingerprint(string fingerprint)
    {
        using var cx = Open();

        using var read = cx.CreateCommand();
        read.CommandText = "SELECT value FROM workspace WHERE key = 'fingerprint'";
        if (read.ExecuteScalar() is string existing)
            return string.Equals(existing, fingerprint, StringComparison.Ordinal);

        using var write = cx.CreateCommand();
        write.CommandText = "INSERT OR IGNORE INTO workspace (key, value) VALUES ('fingerprint', $v)";
        write.Parameters.AddWithValue("$v", fingerprint);
        write.ExecuteNonQuery();
        return true;
    }

    public string? Fingerprint()
    {
        using var cx = Open();
        using var cmd = cx.CreateCommand();
        cmd.CommandText = "SELECT value FROM workspace WHERE key = 'fingerprint'";
        return cmd.ExecuteScalar() as string;
    }

    private string PathOf(string id) => Path.Combine(_objectsDir, id[..2], id[2..]);

    public bool HasObject(string id) => File.Exists(PathOf(id));

    /// <summary>Which of these the server lacks, for a client that pushes without a session.</summary>
    /// <remarks>
    /// Present objects get their modification time refreshed: the client is about to publish a
    /// head naming them, and the sweep's grace window reads that time.
    /// </remarks>
    public IReadOnlyList<string> MissingTouchingPresent(IEnumerable<string> ids)
    {
        _gate.Wait();
        try
        {
            var missing = new List<string>();
            var now = DateTime.UtcNow;
            foreach (var id in ids)
            {
                var p = PathOf(id);
                if (!File.Exists(p)) { missing.Add(id); continue; }

                try { File.SetLastWriteTimeUtc(p, now); }
                catch (IOException) { missing.Add(id); }
            }
            return missing;
        }
        finally { _gate.Release(); }
    }

    /// <returns>True when written, false when the name was already taken.</returns>
    /// <remarks>
    /// Immutable: a rewrite would let any enrolled machine replace content others depend on.
    /// </remarks>
    public async Task<bool> PutObjectAsync(string id, Stream body, long maxBytes, CancellationToken ct)
    {
        var final = PathOf(id);
        if (File.Exists(final)) return false;   // cheap early out; the real check is below

        Directory.CreateDirectory(Path.GetDirectoryName(final)!);
        var temp = Path.Combine(_tempDir, Guid.NewGuid().ToString("n"));

        try
        {
            // Receive the body first, so the transfer happens before the name is claimed.
            await using (var file = File.Create(temp))
            {
                var buffer = new byte[81920];
                long total = 0;
                int read;

                while ((read = await body.ReadAsync(buffer, ct).ConfigureAwait(false)) > 0)
                {
                    total += read;
                    if (total > maxBytes)
                        throw new InvalidOperationException($"object exceeds the {maxBytes} byte limit");

                    await file.WriteAsync(buffer.AsMemory(0, read), ct).ConfigureAwait(false);
                }
            }

            // Claim with an exclusive create, NOT File.Move: on Unix File.Move(overwrite: false)
            // tests then rename(2)s, so racing writers both succeed (measured: 5 of 12). CreateNew is
            // O_CREAT|O_EXCL, resolved atomically by the kernel.
            FileStream claimed;
            try
            {
                claimed = new FileStream(final, FileMode.CreateNew, FileAccess.Write, FileShare.None);
            }
            catch (IOException)
            {
                // Another machine pushed the same content first: not an error.
                return false;
            }

            try
            {
                await using (claimed)
                await using (var source = File.OpenRead(temp))
                    await source.CopyToAsync(claimed, ct).ConfigureAwait(false);

                return true;
            }
            catch
            {
                // A partial object under a real name would be indistinguishable from corruption.
                try { File.Delete(final); } catch (IOException) { }
                throw;
            }
        }
        finally
        {
            if (File.Exists(temp)) { try { File.Delete(temp); } catch (IOException) { } }
        }
    }

    public Stream? OpenObject(string id)
    {
        var p = PathOf(id);
        return File.Exists(p) ? File.OpenRead(p) : null;
    }

    public (int Objects, long Bytes) MeasureObjects()
    {
        var n = 0;
        long bytes = 0;
        foreach (var f in Directory.EnumerateFiles(_objectsDir, "*", SearchOption.AllDirectories))
        {
            n++;
            bytes += new FileInfo(f).Length;
        }
        return (n, bytes);
    }

    private static byte[] HashToken(string token)
        => SHA256.HashData(Encoding.UTF8.GetBytes("weft/token/v1/" + token));

    private static Machine Read(SqliteDataReader r) => new(
        r.GetString(0), r.GetString(1), r.GetString(2),
        DateTimeOffset.FromUnixTimeMilliseconds(r.GetInt64(3)),
        DateTimeOffset.FromUnixTimeMilliseconds(r.GetInt64(4)),
        r.IsDBNull(5) ? null : r.GetString(5),
        r.IsDBNull(6) ? null : DateTimeOffset.FromUnixTimeMilliseconds(r.GetInt64(6)),
        r.IsDBNull(7) ? null : DateTimeOffset.FromUnixTimeMilliseconds(r.GetInt64(7)),
        r.GetInt64(8) != 0);

    public HeadEntry ToHead(Machine m) => new(
        m.Id, m.Name, m.Platform, m.Head, m.HeadUpdatedUtc, m.LastSeenUtc, m.RevokedUtc,
        m.Head is null ? null : m.Pinned);
}
