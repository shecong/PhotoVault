using Microsoft.Data.Sqlite;
using System.Drawing.Imaging;
using System.Security.Cryptography;
using System.Text;

namespace PhotoVault;

// Only scaled previews live here, never original files, access tokens or plain text file names.
sealed class GitHubPreviews(string directory) : IDisposable
{
    readonly string path = Path.Combine(directory, "github-previews.sqlite");
    readonly object gate = new();
    SqliteConnection? db;
    bool closed;
    int generation;
    internal int Generation => Volatile.Read(ref generation);
    internal static byte[] Key(string scope, Photo file) => SHA256.HashData(Encoding.UTF8.GetBytes(
        $"preview-v1\0{scope}\0{file.Blob}\0{file.Thumb}\0{file.Size}\0{file.IsVideo}"));

    SqliteConnection Open()
    {
        if (db != null) return db;
        Directory.CreateDirectory(directory);
        var connection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = path, Pooling = false }.ToString());
        try
        {
            connection.Open();
            using var cmd = connection.CreateCommand();
            cmd.CommandText = """
                PRAGMA journal_mode=TRUNCATE;
                PRAGMA synchronous=NORMAL;
                CREATE TABLE IF NOT EXISTS previews (key BLOB UNIQUE NOT NULL, image BLOB NOT NULL);
                """;
            cmd.ExecuteNonQuery();
            return db = connection;
        }
        catch { connection.Dispose(); throw; }
    }

    public byte[]? Read(byte[] key)
    {
        try
        {
            byte[]? data;
            lock (gate)
            {
                if (closed || db == null && !File.Exists(path)) return null;
                using var cmd = Open().CreateCommand();
                cmd.CommandText = "SELECT image FROM previews WHERE key=$key";
                cmd.Parameters.AddWithValue("$key", key);
                data = cmd.ExecuteScalar() as byte[];
            }
            return data == null ? null : ProtectedData.Unprotect(data, key, DataProtectionScope.CurrentUser);
        }
        catch (Exception) { return null; }
    }

    public void Write(byte[] key, Bitmap image, bool jpeg, int epoch, CancellationToken ct)
    {
        try
        {
            if (Generation != epoch || ct.IsCancellationRequested) return;
            using var buffer = new MemoryStream();
            image.Save(buffer, jpeg ? ImageFormat.Jpeg : ImageFormat.Png);
            if (buffer.Length > 256 * 1024) return;
            var data = ProtectedData.Protect(buffer.ToArray(), key, DataProtectionScope.CurrentUser);
            lock (gate)
            {
                if (closed || generation != epoch || ct.IsCancellationRequested) return;
                using var cmd = Open().CreateCommand();
                cmd.CommandText = """
                    INSERT OR REPLACE INTO previews(key,image) VALUES ($key,$image);
                    DELETE FROM previews WHERE rowid <= last_insert_rowid() - 4096;
                    """;
                cmd.Parameters.AddWithValue("$key", key);
                cmd.Parameters.AddWithValue("$image", data);
                cmd.ExecuteNonQuery();
            }
        }
        catch (Exception) { /* Cache writes must not interfere with the photo wall. */ }
    }

    public void Clear()
    {
        lock (gate)
        {
            generation++;
            db?.Dispose();
            db = null;
            File.Delete(path);
            File.Delete(path + "-journal");
        }
    }

    public void Dispose()
    {
        lock (gate)
        {
            closed = true;
            db?.Dispose();
            db = null;
        }
    }
}
