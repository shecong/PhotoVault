using Microsoft.Data.Sqlite;
using System.Security.Cryptography;
using System.Text;

namespace PhotoVault;

// The database contains only hashed keys and per-user DPAPI ciphertext.
sealed class SearchIndex : IDisposable
{
    readonly SqliteConnection db;
    readonly SqliteCommand lookup, save;
    public SearchIndex(string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        db = new(new SqliteConnectionStringBuilder { DataSource = path, Pooling = false }.ToString());
        db.Open();
        using var init = db.CreateCommand();
        init.CommandText = "CREATE TABLE IF NOT EXISTS features (id BLOB PRIMARY KEY, payload BLOB NOT NULL) WITHOUT ROWID";
        init.ExecuteNonQuery();
        lookup = db.CreateCommand();
        lookup.CommandText = "SELECT payload FROM features WHERE id=$id";
        lookup.Parameters.Add("$id", SqliteType.Blob);
        save = db.CreateCommand();
        save.CommandText = "INSERT OR REPLACE INTO features VALUES ($id,$data)";
        save.Parameters.Add("$id", SqliteType.Blob);
        save.Parameters.Add("$data", SqliteType.Blob);
    }

    static byte[] Key(string scope, Photo p, bool ocrOnly = false) => SHA256.HashData(Encoding.UTF8.GetBytes(
        $"{(ocrOnly ? "ocr-v6small-1" : "clip-f269048-v6small-1")}\0{scope}\0{p.Path}\0{p.Blob}\0{p.Size}\0{p.Date.Ticks}"));

    public Features? Find(string scope, Photo photo, bool allowThumbnail = true) =>
        Lookup(scope, photo) ?? (allowThumbnail ? Lookup("thumb:" + scope, photo) : null);

    // Lite can reuse a full index. A text-only result cannot satisfy a later semantic scan.
    Features? Lookup(string scope, Photo photo) =>
        Lookup(Key(scope, photo), false) ?? (RuntimeAssets.ClipAvailable ? null : Lookup(Key(scope, photo, true), true));

    Features? Lookup(byte[] id, bool ocrOnly)
    {
        lookup.Parameters[0].Value = id;
        if (lookup.ExecuteScalar() is not byte[] data) return null;
        try
        {
            var raw = ProtectedData.Unprotect(data, id, DataProtectionScope.CurrentUser);
            if (ocrOnly) return new(Encoding.UTF8.GetString(raw), []);
            if (raw.Length < 2048) return null;
            var vector = new float[512];
            Buffer.BlockCopy(raw, 0, vector, 0, 2048);
            return new(Encoding.UTF8.GetString(raw.AsSpan(2048)), vector);
        }
        catch (CryptographicException) { return null; }
    }

    public void Put(string scope, Photo photo, Features features, bool thumbnail = false)
    {
        int bytes = features.Vector.Length * sizeof(float);
        var id = Key(thumbnail ? "thumb:" + scope : scope, photo, bytes == 0);
        byte[] raw = new byte[bytes + Encoding.UTF8.GetByteCount(features.Text)];
        Buffer.BlockCopy(features.Vector, 0, raw, 0, bytes);
        Encoding.UTF8.GetBytes(features.Text, raw.AsSpan(bytes));
        save.Parameters[0].Value = id;
        save.Parameters[1].Value = ProtectedData.Protect(raw, id, DataProtectionScope.CurrentUser);
        save.ExecuteNonQuery();
    }
    public void Remove(string scope, List<Photo> photos)
    {
        using var tx = db.BeginTransaction();
        using var command = db.CreateCommand();
        command.Transaction = tx;
        command.CommandText = "DELETE FROM features WHERE id IN ($original,$thumb,$ocr,$ocrThumb)";
        var original = command.Parameters.Add("$original", SqliteType.Blob);
        var thumb = command.Parameters.Add("$thumb", SqliteType.Blob);
        var ocr = command.Parameters.Add("$ocr", SqliteType.Blob);
        var ocrThumb = command.Parameters.Add("$ocrThumb", SqliteType.Blob);
        foreach (var p in photos)
        {
            original.Value = Key(scope, p);
            thumb.Value = Key("thumb:" + scope, p);
            ocr.Value = Key(scope, p, true);
            ocrThumb.Value = Key("thumb:" + scope, p, true);
            command.ExecuteNonQuery();
        }
        tx.Commit();
    }
    public void Clear()
    {
        using var command = db.CreateCommand();
        command.CommandText = "DELETE FROM features";
        command.ExecuteNonQuery();
    }
    public void Dispose() { lookup.Dispose(); save.Dispose(); db.Dispose(); }
}
