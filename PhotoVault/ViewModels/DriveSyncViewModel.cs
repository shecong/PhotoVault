using System.Threading.Channels;

namespace PhotoVault;

sealed class DriveSyncViewModel(GalleryViewModel gallery, int n, Drive drive, List<ScanRange> ranges, string indexPath)
{
    public event Action<string, int?>? Progress;
    public event Action? Invalidated;
    public bool Expired { get; private set; }
    public bool HasChanges { get; private set; }
    public string Summary { get; private set; } = "";
    public Photo[] ToCache { get; private set; } = [];

    public async Task Sync(ScanRange[] requested, bool remember, CancellationToken token, CancellationToken lifetime)
    {
        string syncScope = $"{n}/{drive.IndexScope}";
        int dirs = 0, added = 0, changed = 0, removed = 0;
        bool cacheError = false, complete = false, expired = false;
        var hidden = await Task.Run(() => new RecycleStore(indexPath, n, drive.IndexScope).Read().ToLookup(r => r.File.Blob));
        var prior = gallery.Catalogs[n].ToArray();
        var lookup = await Task.Run(() => prior.Select((p,i) => (p,i)).ToDictionary(x => x.p.Blob!, x => x.i));
        lifetime.ThrowIfCancellationRequested();
        var seen = new HashSet<string>();
        ScanRange[]? saveRanges = null;
        if (remember)
        {
            var range = requested[0];
            if (!ranges.Any(x => x == range || (x.Recursive && range.Folder.Path.StartsWith(x.Folder.Path, StringComparison.Ordinal))))
            {
                if (range.Recursive) ranges.RemoveAll(x => x.Folder.Path.StartsWith(range.Folder.Path, StringComparison.Ordinal));
                ranges.Add(range);
                saveRanges = ranges.ToArray();
            }
        }
        async Task Persist(List<Photo> updates, List<Photo> deleted, List<Photo>? replaced = null)
        {
            if (updates.Count + deleted.Count == 0 && saveRanges == null) return;
            var obsolete = replaced ?? deleted;
            if (obsolete.Count != 0) Invalidated?.Invoke();
            try
            {
                var current = saveRanges;
                await Task.Run(() =>
                {
                    drive.Cache?.Update(updates, deleted, current);
                    if (obsolete.Count > 0 && File.Exists(indexPath))
                    {
                        using var index = new SearchIndex(indexPath);
                        index.Remove(syncScope, obsolete);
                    }
                });
                saveRanges = null;
            }
            catch { cacheError = true; }
        }
        var queue = Channel.CreateBounded<Photo>(new BoundedChannelOptions(256) { SingleReader = true, SingleWriter = true });
        var worker = Task.Run(async () =>
        {
            try
            {
                foreach (var range in requested)
                {
                    await foreach (var photo in drive.Scan(range.Folder, range.Recursive, _ => Interlocked.Increment(ref dirs), token))
                        await queue.Writer.WriteAsync(photo, lifetime);
                }
            }
            finally { queue.Writer.TryComplete(); }
        });
        string outcome = remember ? "扫描完成" : "刷新完成";
        try
        {
            while (await queue.Reader.WaitToReadAsync())
            {
                if (lifetime.IsCancellationRequested) break;
                var updates = new List<Photo>();
                var replaced = new List<Photo>();
                int processed = 0;
                int previousCount = gallery.Results.Count;
                var currentView = gallery.Results;
                while (processed++ < 96 && queue.Reader.TryRead(out var entry))
                {
                    var photo = entry with { Origin = n };
                    string id = photo.Blob!;
                    if (!seen.Add(id) || hidden[id].Any(r => !r.Unconfirmed && r.Matches(photo))) continue;
                    if (lookup.TryGetValue(id, out int i))
                    {
                        var old = gallery.Catalogs[n][i];
                        // A renewed signed URL alone does not invalidate a photograph.
                        if (old.Date == photo.Date && old.Size == photo.Size && old.Path == photo.Path) continue;
                        replaced.Add(old);
                        gallery.Catalogs[n][i] = photo;
                        changed++;
                    }
                    else
                    {
                        gallery.Append(n, photo); added++;
                    }
                    updates.Add(photo);
                }
                await Persist(updates, [], replaced);
                if (lifetime.IsCancellationRequested) break;
                Progress?.Invoke($"新增 {added:N0} 项 · {Volatile.Read(ref dirs):N0} 个目录", gallery.Results == currentView && gallery.Results.Count != previousCount ? previousCount : null);
                if (!token.IsCancellationRequested && updates.Count != 0) await Task.Delay(25);
                else await Task.Yield();
            }
            await worker;
            token.ThrowIfCancellationRequested();
            // Only a complete listing can establish deletion. Unrelated directories stay intact.
            var snapshot = gallery.Catalogs[n].ToArray();
            var deleted = await Task.Run(() => snapshot.Where(p => !seen.Contains(p.Blob!) && requested.Any(r => r.Contains(p))).ToList(), token);
            token.ThrowIfCancellationRequested();
            await Persist([], deleted);
            lifetime.ThrowIfCancellationRequested();
            if (deleted.Count > 0)
            {
                var ids = deleted.Select(p => p.Blob!).ToHashSet();
                removed = gallery.Catalogs[n].RemoveAll(p => ids.Contains(p.Blob!));
            }
            complete = true;
        }
        catch (OperationCanceledException) { outcome = token.IsCancellationRequested ? "扫描已取消" : "读取超时"; }
        catch (Pandre.Core.PanException e) when (e.IsAuthExpired) { expired = true; }
        catch (Exception) { outcome = "扫描中断"; }
        Expired = expired;
        HasChanges = changed + removed > 0;
        Summary = $"{outcome} · 新增 {added} · 更新 {changed} · 移除 {removed}" +
            (cacheError || drive.Cache?.Faulted == true ? " · 缓存写入异常" : "");
        if (complete && drive.Cache != null)
            ToCache = await Task.Run(() => gallery.Catalogs[n].Where(p => seen.Contains(p.Blob!)).ToArray());
    }
}
