using System.Threading.Channels;

namespace PhotoVault;

sealed class IndexViewModel(string indexPath, Lazy<Recognition> recognition, SemaphoreSlim inference, CancellationToken lifetime, Func<bool> manualActive)
{
    readonly CancellationTokenSource?[] automatic = new CancellationTokenSource?[4];
    readonly bool[] autoPaused = new bool[4];
    readonly string[] autoNotes = ["", "", "扫描后自动识别", "扫描后自动识别"];
    internal int AutomaticWrites;
    internal bool[] Active { get; } = new bool[4];

    public event Action<int, bool>? Updated;
    public bool IsPaused(int n) => autoPaused[n];
    public string Note(int n) => autoPaused[n] ? "已暂停自动识别" : autoNotes[n];
    public string Button(int n) => autoPaused[n] ? "继续自动识别" : "暂停自动识别";
    public void Toggle(int n)
    {
        autoPaused[n] = !autoPaused[n];
        Updated?.Invoke(n, false);
    }

    public void StopAuto(int n)
    {
        automatic[n]?.Cancel();
        automatic[n] = null;
        autoPaused[n] = false;
        autoNotes[n] = "扫描后自动识别";
        Active[n] = false;
        Updated?.Invoke(n, false);
    }

    public void StartAuto(int n, Drive drive)
    {
        if (drive.Cache is not DriveCache cache || automatic[n] != null) return;
        var job = CancellationTokenSource.CreateLinkedTokenSource(lifetime);
        automatic[n] = job;
        var ct = job.Token;
        var scope = $"{n}/{drive.IndexScope}";
        var signals = Channel.CreateBounded<bool>(1);
        void Signal() => signals.Writer.TryWrite(true);
        cache.IndexReady += Signal;
        var progress = new Progress<(string Note, bool Search, bool Active)>(state =>
        {
            if (lifetime.IsCancellationRequested || automatic[n] != job) return;
            Active[n] = state.Active;
            autoNotes[n] = state.Note;
            Updated?.Invoke(n, state.Search);
        });
        void Report(string text, bool refresh = false, bool active = false) =>
            ((IProgress<(string,bool,bool)>)progress).Report((text, refresh, active));

        // The database is the durable queue. One wakeup covers any number of arriving thumbnails.
        _ = Task.Run(async () =>
        {
            int count = 0;
            try
            {
                await foreach (var signal in signals.Reader.ReadAllAsync(ct))
                {
                    await Task.Delay(100, ct);
                    try
                    {
                        var batch = cache.ReadyPhotos();
                        if (batch.Count == 0) continue;
                        using var db = new SearchIndex(indexPath);
                        int failed = 0;
                        Report("正在识别缓存缩略图…", active: true);
                        while (batch.Count != 0)
                        {
                            foreach (var p in batch)
                            {
                                while (Volatile.Read(ref autoPaused[n]) || manualActive())
                                    await Task.Delay(200, ct);
                                await inference.WaitAsync(ct);
                                try
                                {
                                    ct.ThrowIfCancellationRequested();
                                    if (!cache.Current(p, true)) continue;
                                    if (db.Find(scope, p) != null)
                                    {
                                        cache.Current(p, true, () => { });
                                        continue;
                                    }
                                    var bytes = cache.Thumbnail(p);
                                    Features? result = null;
                                    if (bytes != null)
                                    {
                                        try { result = recognition.Value.Analyze(bytes, ct); }
                                        catch (Exception) when (!ct.IsCancellationRequested && recognition.IsValueCreated) { }
                                    }
                                    ct.ThrowIfCancellationRequested();
                                    if (result == null)
                                    {
                                        failed++;
                                        cache.Current(p, true, () => { });
                                        continue;
                                    }
                                    if (cache.Current(p, true, () => db.Put(scope, p, result, thumbnail: true)))
                                    {
                                        Interlocked.Increment(ref AutomaticWrites);
                                        count++;
                                        if (count == 1 || count % 5 == 0) Report($"自动识别 {count:N0} 项", true, true);
                                    }
                                }
                                finally { inference.Release(); }
                            }
                            batch = cache.ReadyPhotos();
                        }
                        Report(failed > 0 ? $"识别失败 {failed} 项，可补识别" : $"已同步索引 · 本次 {count:N0} 项", true);
                    }
                    catch (Exception) when (!ct.IsCancellationRequested)
                    {
                        Report("自动识别中断，请检查缓存或模型");
                    }
                }
            }
            catch (Exception) when (ct.IsCancellationRequested) { }
            finally { cache.IndexReady -= Signal; job.Dispose(); }
        });
        Signal();
        Updated?.Invoke(n, false);
    }
}
