using Microsoft.Data.Sqlite;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace PhotoVault;

// One database per provider and saved login. Never write full-size images here.
sealed class DriveCache(string path) : IDisposable
{
    readonly object gate = new();
    SqliteConnection? connection;
    bool disposed;
    public DateTime LastWrite => File.GetLastWriteTimeUtc(path);
    public bool Exists => File.Exists(path);
    public bool Faulted { get; private set; }
    public event Action? IndexReady;

    SqliteConnection Db
    {
        get
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            if (connection != null) return connection;
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            var db = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = path, Pooling = false }.ToString());
            try
            {
                db.Open();
                using var init = db.CreateCommand();
                init.CommandText = """
                    CREATE TABLE IF NOT EXISTS photos (id BLOB UNIQUE, version BLOB, info BLOB, thumb BLOB);
                    CREATE TABLE IF NOT EXISTS ranges (id INTEGER PRIMARY KEY, info BLOB);
                    """;
                init.ExecuteNonQuery();
                init.CommandText = "SELECT COUNT(*) FROM pragma_table_info('photos') WHERE name='pending'";
                if ((long)init.ExecuteScalar()! == 0)
                {
                    init.CommandText = "ALTER TABLE photos ADD COLUMN pending INTEGER NOT NULL DEFAULT 1";
                    init.ExecuteNonQuery();
                }
                init.CommandText = "CREATE INDEX IF NOT EXISTS ready ON photos(pending) WHERE pending=1 AND thumb IS NOT NULL";
                init.ExecuteNonQuery();
                return connection = db;
            }
            catch { db.Dispose(); throw; }
        }
    }

    static byte[] Hash(string value) => SHA256.HashData(Encoding.UTF8.GetBytes(value));
    static byte[] Version(Photo p) => Hash($"{p.Blob}\0{p.Size}\0{p.Date.Ticks}");
    static byte[] Protect(byte[] data, byte[]? key) => ProtectedData.Protect(data, key, DataProtectionScope.CurrentUser);
    static byte[] Open(byte[] data, byte[]? key) => ProtectedData.Unprotect(data, key, DataProtectionScope.CurrentUser);

    public ScanRange[] Ranges()
    {
        lock (gate)
        {
            using var cmd = Db.CreateCommand();
            cmd.CommandText = "SELECT info FROM ranges WHERE id=1";
            return cmd.ExecuteScalar() is byte[] data ? JsonSerializer.Deserialize<ScanRange[]>(Open(data, null))! : [];
        }
    }

    public (long Cursor, List<Photo> Items) Page(long cursor)
    {
        lock (gate)
        {
            using var cmd = Db.CreateCommand();
            cmd.CommandText = "SELECT rowid,id,info FROM photos WHERE rowid>$cursor ORDER BY rowid LIMIT 256";
            cmd.Parameters.AddWithValue("$cursor", cursor);
            using var reader = cmd.ExecuteReader();
            var items = new List<Photo>();
            while (reader.Read())
            {
                cursor = reader.GetInt64(0);
                items.Add(JsonSerializer.Deserialize<Photo>(Open((byte[])reader[2], (byte[])reader[1]))!);
            }
            return (cursor, items);
        }
    }

    public void Update(List<Photo> changes, List<Photo> removed, ScanRange[]? ranges = null)
    {
        if (changes.Count == 0 && removed.Count == 0 && ranges == null) return;
        lock (gate)
        {
            using var tx = Db.BeginTransaction();
            using var cmd = Db.CreateCommand();
            cmd.Transaction = tx;
            if (ranges != null)
            {
                cmd.CommandText = "INSERT OR REPLACE INTO ranges VALUES (1,$ranges)";
                cmd.Parameters.AddWithValue("$ranges", Protect(JsonSerializer.SerializeToUtf8Bytes(ranges), null));
                cmd.ExecuteNonQuery();
                cmd.Parameters.Clear();
            }
            var id = cmd.Parameters.Add("$id", SqliteType.Blob);
            cmd.CommandText = "DELETE FROM photos WHERE id=$id";
            foreach (var p in removed) { id.Value = Hash(p.Blob!); cmd.ExecuteNonQuery(); }
            cmd.CommandText = """
                INSERT INTO photos(id,version,info) VALUES($id,$v,$info)
                ON CONFLICT(id) DO UPDATE SET info=excluded.info, version=excluded.version, pending=1,
                thumb=CASE WHEN version=excluded.version THEN thumb ELSE NULL END
                """;
            var version = cmd.Parameters.Add("$v", SqliteType.Blob);
            var info = cmd.Parameters.Add("$info", SqliteType.Blob);
            foreach (var p in changes)
            {
                var key = Hash(p.Blob!);
                id.Value = key;
                version.Value = Version(p);
                info.Value = Protect(JsonSerializer.SerializeToUtf8Bytes(p), key);
                cmd.ExecuteNonQuery();
            }
            tx.Commit();
            if (changes.Count > 0) IndexReady?.Invoke();
        }
    }

    public IEnumerable<Photo> Missing(Photo[] photos)
    {
        var ids = new HashSet<string>();
        lock (gate)
        {
            if (disposed || !Exists) yield break;
            using var cmd = Db.CreateCommand();
            cmd.CommandText = "SELECT hex(id) FROM photos WHERE thumb IS NULL";
            using var reader = cmd.ExecuteReader();
            while (reader.Read()) ids.Add(reader.GetString(0));
        }
        if (ids.Count == 0) yield break;
        foreach (var p in photos)
            if (ids.Contains(Convert.ToHexString(Hash(p.Blob!)))) yield return p;
    }

    public byte[]? Thumbnail(Photo p, byte[]? write = null)
    {
        lock (gate)
        {
            if (disposed || !Exists) return null;
            try
            {
                var version = Version(p);
                using var cmd = Db.CreateCommand();
                cmd.Parameters.AddWithValue("$id", Hash(p.Blob!));
                cmd.Parameters.AddWithValue("$v", version);
                if (write != null)
                {
                    cmd.CommandText = "UPDATE photos SET thumb=$thumb WHERE id=$id AND version=$v";
                    cmd.Parameters.AddWithValue("$thumb", Protect(write, version));
                    if (cmd.ExecuteNonQuery() > 0) IndexReady?.Invoke();
                    return null;
                }
                cmd.CommandText = "SELECT thumb FROM photos WHERE id=$id AND version=$v";
                return cmd.ExecuteScalar() is byte[] data ? Open(data, version) : null;
            }
            catch (Exception ex) when (ex is SqliteException or CryptographicException or IOException)
            { Faulted = true; return null; }
        }
    }

    // Queue entries reference encrypted wall records. No image buffers are queued in memory.
    public List<Photo> ReadyPhotos()
    {
        lock (gate)
        {
            if (disposed || !Exists) return [];
            using var cmd = Db.CreateCommand();
            cmd.CommandText = "SELECT id,info FROM photos WHERE pending=1 AND thumb IS NOT NULL LIMIT 16";
            using var reader = cmd.ExecuteReader();
            List<Photo> result = [];
            while (reader.Read())
                result.Add(JsonSerializer.Deserialize<Photo>(Open((byte[])reader[1], (byte[])reader[0]))!);
            return result;
        }
    }

    // Check the revision again after CPU inference, inside the same lock as refresh/delete.
    public bool Current(Photo p, bool pendingOnly, Action? commit = null)
    {
        lock (gate)
        {
            if (disposed || !Exists) return false;
            using var cmd = Db.CreateCommand();
            var id = Hash(p.Blob!);
            cmd.Parameters.AddWithValue("$id", id);
            cmd.CommandText = "SELECT info FROM photos WHERE id=$id" + (pendingOnly ? " AND pending=1" : "");
            if (cmd.ExecuteScalar() is not byte[] raw) return false;
            var saved = JsonSerializer.Deserialize<Photo>(Open(raw, id))!;
            if (saved.Path != p.Path || saved.Date != p.Date || saved.Size != p.Size) return false;
            if (commit != null)
            {
                commit();
                cmd.CommandText = "UPDATE photos SET pending=0 WHERE id=$id";
                cmd.ExecuteNonQuery();
            }
            return true;
        }
    }

    public void ClearPending()
    {
        lock (gate)
        {
            if (disposed || !Exists) return;
            using var cmd = Db.CreateCommand();
            cmd.CommandText = "UPDATE photos SET pending=0 WHERE pending=1";
            cmd.ExecuteNonQuery();
        }
    }

    public void Clear()
    {
        lock (gate)
        {
            connection?.Dispose();
            connection = null;
            File.Delete(path);
            Faulted = false;
        }
    }

    public void Dispose()
    {
        lock (gate) { disposed = true; connection?.Dispose(); connection = null; }
    }
}
