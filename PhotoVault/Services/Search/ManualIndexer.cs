using System.Collections.Concurrent;

namespace PhotoVault;

sealed class ManualIndexer(Lazy<Recognition> recognition, SemaphoreSlim inference)
{
    int done, failed, reused, skipped;
    public int Retained => done - failed - skipped;

    public async Task<string> Run(string indexPath, string scope, int n, Drive? drive, Cloud? github, Library? repo,
        Photo[] items, bool thumbnails, ConcurrentDictionary<Photo, Features> cache, Func<bool> paused,
        IProgress<int> progress, CancellationToken ct)
    {
        await Task.Run(async () =>
        {
            using var db = new SearchIndex(indexPath);
            // Only one thumbnail in flight while the CPU processes the previous image.
            async Task<byte[]?> Prefetch(Photo photo)
            {
                try { return await drive!.ThumbnailOnly(photo, ct); }
                catch (Exception) { return null; }
            }
            Task<byte[]?>? next = null;
            Features? cached = null;
            for (int i = 0; i < items.Length; i++)
            {
                while (paused()) await Task.Delay(150, ct);
                ct.ThrowIfCancellationRequested();
                var photo = items[i];
                var features = thumbnails && i > 0 ? cached : db.Find(scope, photo, thumbnails);
                byte[]? thumb = null;
                if (thumbnails)
                {
                    if (features == null) thumb = await (next ?? Prefetch(photo));
                    ct.ThrowIfCancellationRequested();
                    if (i + 1 < items.Length)
                    {
                        cached = db.Find(scope, items[i + 1]);
                        next = cached == null && !paused() ? Prefetch(items[i + 1]) : null;
                    }
                }
                if (features != null) reused++;
                else if (thumbnails && thumb == null) skipped++;
                else
                {
                    try
                    {
                        if (!thumbnails && !photo.IsVideo && photo.Size > 100 * 1024 * 1024) throw new InvalidDataException();
                        var bytes = thumb ?? (n switch
                        {
                            0 when photo.IsVideo => VideoCover.Read(photo.Path) ?? throw new IOException(),
                            0 => await File.ReadAllBytesAsync(photo.Path, ct),
                            1 when photo.IsVideo => await github!.Read(repo!, photo.Thumb ?? throw new IOException(), ct),
                            1 => await github!.Read(repo!, photo.Blob!, ct),
                            _ when photo.IsVideo => throw new IOException(),
                            _ => await drive!.Read(photo, false, ct)
                        });
                        await inference.WaitAsync(ct);
                        try { features = recognition.Value.Analyze(bytes, ct); }
                        finally { inference.Release(); }
                    }
                    catch (Exception) when (!ct.IsCancellationRequested)
                    {
                        failed++;
                        if (failed == done + 1 && failed >= 3 && !recognition.IsValueCreated) throw;
                    }
                    ct.ThrowIfCancellationRequested();
                    if (features != null)
                    {
                        if (drive?.Cache is DriveCache wallCache)
                        {
                            if (!wallCache.Current(photo, false, () => db.Put(scope, photo, features, thumbnails))) features = null;
                        }
                        else db.Put(scope, photo, features, thumbnails);
                    }
                }
                if (features != null && (cache.Count < 12000 || cache.ContainsKey(photo))) cache[photo] = features;
                done++;
                if (done <= 2 || done % 5 == 0) progress.Report(done);
            }
        }, ct);
        return thumbnails ?
            $"新建 {Retained - reused} · 复用 {reused}\n跳过 {skipped} · 失败 {failed}" :
            $"完成 {Retained} · 复用 {reused} · 失败 {failed}";
    }
}
