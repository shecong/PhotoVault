namespace PhotoVault;

sealed class DeletionViewModel(GalleryViewModel gallery, Drive?[] drives, string indexPath)
{
    public int Days { get; private set; } = LoadDays(indexPath);

    static int LoadDays(string path)
    {
        try
        {
            if (File.Exists(path + ".days") && int.TryParse(File.ReadAllText(path + ".days"), out int days)
                && days is >= 1 and <= 365) return days;
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
        return 3;
    }

    public void SaveDays(int days)
    {
        if (days is < 1 or > 365) throw new ArgumentOutOfRangeException(nameof(days));
        Directory.CreateDirectory(Path.GetDirectoryName(indexPath)!);
        var temp = indexPath + Guid.NewGuid().ToString("N") + ".tmp";
        try { File.WriteAllText(temp, days.ToString()); File.Move(temp, indexPath + ".days", true); }
        finally { File.Delete(temp); }
        Days = days;
    }

    public PanDrive Provider(Photo p) => drives[p.Origin] as PanDrive ?? throw new InvalidOperationException("请重新登录网盘。");

    public RecycleStore Store(int n) => new(indexPath, n, drives[n]!.IndexScope);

    public async Task<int> Purge(int n, DateTimeOffset now, CancellationToken ct)
    {
        if (drives[n] is not PanDrive drive) return 0;
        var store = Store(n);
        var pending = await Task.Run(() => store.ClaimExpired(now), ct);
        return await Commit(n, drive, store, pending, ct);
    }

    public async Task<int> DeleteNow(int n, HashSet<Guid> ids, bool includeLocal, CancellationToken ct)
    {
        if (drives[n] is not PanDrive drive) return 0;
        var store = Store(n);
        var (cleared, pending) = await Task.Run(() => store.ClaimSelection(ids, includeLocal), ct);
        return cleared + pending.Count - await Commit(n, drive, store, pending, ct);
    }

    async Task<int> Commit(int n, PanDrive drive, RecycleStore store, List<Recycled> pending, CancellationToken ct)
    {
        if (pending.Count == 0) return 0;
        if (drives[n] != drive) return pending.Count;
        var deleted = await Task.Run(() => drive.DeleteVerified(pending.Select(r => r.File).ToArray(), ct), ct);
        var done = deleted.ToHashSet();
        var ids = pending.Where(r => done.Contains(r.File)).Select(r => r.Id).ToHashSet();
        if (ids.Count > 0) await Task.Run(() => store.Take(ids, true));
        return pending.Count - ids.Count;
    }

    public async Task<int> Restore(int n, HashSet<Guid> ids)
    {
        if (drives[n] is not PanDrive drive) return 0;
        var store = Store(n);
        var prior = gallery.Catalogs[n].ToArray();
        var existing = await Task.Run(() => prior.Select(p => p.Blob).ToHashSet());
        var restored = await Task.Run(() => store.Take(ids, beforeTake: rows =>
        {
            var files = rows.Where(r => !existing.Contains(r.File.Blob)).Select(r => r.File).DistinctBy(p => p.Blob).ToList();
            drive.Cache?.Update(files, []);
        }));
        if (drives[n] != drive) return 0;
        foreach (var row in restored)
        {
            if (!existing.Add(row.File.Blob)) continue;
            if (drives[n] != drive) return 0;
            drive.Restore(row.File);
            gallery.Catalogs[n].Add(row.File);
        }
        return restored.Count;
    }

    public async Task<(int Removed, bool CacheError)> Execute(Photo[] selected, bool sync, CancellationToken ct, DateTimeOffset? now = null, Action<string>? progress = null)
    {
        int count = 0;
        bool cacheError = false;
        foreach (var group in await Task.Run(() => selected.Distinct().GroupBy(p => p.Origin).ToArray(), ct))
        {
            int n = group.Key;
            if (n is not (2 or 3) || drives[n] is not PanDrive drive) continue;
            // Only currently displayed records from the same session are eligible.
            progress?.Invoke($"{count} / {selected.Length}");
            var snapshot = gallery.Catalogs[n].ToArray();
            var removed = await Task.Run(() =>
            {
                var current = snapshot.ToHashSet(ReferenceEqualityComparer.Instance);
                return group.Where(p => current.Contains(p)).ToList();
            }, ct);
            if (removed.Count == 0 || drives[n] != drive) continue;
            var store = Store(n);
            try { await Task.Run(() => store.Add(removed, sync, now ?? DateTimeOffset.UtcNow, Days), ct); }
            catch (Exception) when (!ct.IsCancellationRequested) { cacheError = true; continue; }
            try
            {
                await Task.Run(() =>
                {
                    drive.Cache?.Update([], removed);
                    if (!File.Exists(indexPath)) return;
                    using var index = new SearchIndex(indexPath);
                    index.Remove($"{n}/{drive.IndexScope}", removed);
                }, ct);
            }
            catch (Exception) when (!ct.IsCancellationRequested) { cacheError = true; }
            var set = removed.ToHashSet(ReferenceEqualityComparer.Instance);
            drive.Forget(removed);
            count += gallery.Catalogs[n].RemoveAll(p => set.Contains(p));
            gallery.Catalogs[GalleryViewModel.AllDrives].RemoveAll(p => set.Contains(p));
        }
        return (count, cacheError);
    }
}
