using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace PhotoVault;

record Recycled(Guid Id, Photo File, DateTimeOffset Due, bool Sync, bool Unconfirmed = false)
{
    public bool Matches(Photo p) => File.Origin == p.Origin && File.Blob == p.Blob &&
        File.Path == p.Path && File.Date == p.Date && File.Size == p.Size;
}

// Separate from the wall cache so clearing thumbnails never authorizes or cancels a deletion.
sealed class RecycleStore(string indexPath, int provider, string scope)
{
    readonly string path = $"{indexPath}.{provider}.{scope}.trash";
    readonly byte[] entropy = Encoding.UTF8.GetBytes($"PhotoVault/trash/{provider}/{scope}");

    public bool Exists => File.Exists(path);

    public List<Recycled> Read()
    {
        if (!File.Exists(path)) return [];
        var data = ProtectedData.Unprotect(File.ReadAllBytes(path), entropy, DataProtectionScope.CurrentUser);
        return JsonSerializer.Deserialize<List<Recycled>>(data)!;
    }

    // A second instance cannot undo an item after the first one claimed it for cloud deletion.
    void Change(Func<List<Recycled>, bool> change)
    {
        using var mutex = new Mutex(false, "PhotoVaultBin" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(path))));
        try { if (!mutex.WaitOne(TimeSpan.FromSeconds(5))) throw new IOException(); }
        catch (AbandonedMutexException) { }
        try
        {
            var rows = Read();
            if (!change(rows)) return;
            if (rows.Count == 0) { File.Delete(path); return; }
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            var bytes = ProtectedData.Protect(JsonSerializer.SerializeToUtf8Bytes(rows), entropy, DataProtectionScope.CurrentUser);
            string temp = path + ".tmp";
            try { File.WriteAllBytes(temp, bytes); File.Move(temp, path, true); }
            finally { File.Delete(temp); }
        }
        finally { mutex.ReleaseMutex(); }
    }

    public void Add(List<Photo> files, bool sync, DateTimeOffset now, int days) => Change(rows =>
    {
        var existing = rows.ToLookup(r => r.File.Blob);
        if (files.Any(p => existing[p.Blob].Any(r => r.Matches(p)))) throw new IOException();
        rows.AddRange(files.Select(p => new Recycled(Guid.NewGuid(), p, now.AddDays(days), sync)));
        return files.Count > 0;
    });

    public List<Recycled> Take(HashSet<Guid> ids, bool unconfirmed = false, Action<List<Recycled>>? beforeTake = null)
    {
        List<Recycled> removed = [];
        Change(rows =>
        {
            removed = rows.Where(r => ids.Contains(r.Id) && r.Unconfirmed == unconfirmed).ToList();
            beforeTake?.Invoke(removed);
            return rows.RemoveAll(r => ids.Contains(r.Id) && r.Unconfirmed == unconfirmed) > 0;
        });
        return removed;
    }

    public (int Cleared, List<Recycled> Pending) ClaimSelection(HashSet<Guid> ids, bool includeLocal)
    {
        int cleared = 0;
        List<Recycled> pending = [];
        Change(rows =>
        {
            // Unconfirmed requests are never sent a second time.
            cleared = rows.RemoveAll(r => ids.Contains(r.Id) && (r.Unconfirmed || (!r.Sync && !includeLocal)));
            for (int i = 0; i < rows.Count; i++)
            {
                if (!ids.Contains(rows[i].Id)) continue;
                pending.Add(rows[i]);
                rows[i] = rows[i] with { Unconfirmed = true };
            }
            return cleared + pending.Count > 0;
        });
        return (cleared, pending);
    }

    public List<Recycled> ClaimExpired(DateTimeOffset now)
    {
        List<Recycled> pending = [];
        if (!File.Exists(path)) return pending;
        Change(rows =>
        {
            pending = rows.Where(r => r.Sync && !r.Unconfirmed && r.Due <= now).ToList();
            bool changed = rows.RemoveAll(r => !r.Sync && r.Due <= now) > 0;
            if (pending.Count == 0) return changed;
            // Mark before any network I/O. A crash or ambiguous response must never trigger a retry.
            for (int i = 0; i < rows.Count; i++)
                if (rows[i].Due <= now) rows[i] = rows[i] with { Unconfirmed = true };
            return true;
        });
        return pending;
    }

    public void Disconnect() => Change(rows => { rows.Clear(); return true; });
}
