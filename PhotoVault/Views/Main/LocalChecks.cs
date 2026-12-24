namespace PhotoVault;

sealed partial class MainWindow
{
    bool checkRequested;
    CancellationTokenSource? activeChecks;
    volatile bool pauseChecks;
    internal Task Checks { get; private set; } = Task.CompletedTask;
    internal int UnreadableCount { get; private set; }

    void RequestChecks()
    {
        if (IsDisposed || lifetime.IsCancellationRequested) return;
        activeChecks?.Cancel();
        checkRequested = true;
        if (Checks.IsCompleted) Checks = RunChecks();
    }

    async Task RunChecks()
    {
        var ct = lifetime.Token;
        try
        {
            while (checkRequested)
            {
                await Task.Delay(700, ct);
                pauseChecks = !Enabled || diskJob != null || updating[0] || indexing != null;
                checkRequested = false;
                var work = CheckLocalFiles();
                while (!work.IsCompleted)
                {
                    pauseChecks = !Enabled || diskJob != null || updating[0] || indexing != null;
                    await Task.WhenAny(work, Task.Delay(300, ct));
                    ct.ThrowIfCancellationRequested();
                }
                await work;
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
    }

    async Task CheckLocalFiles()
    {
        using var session = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
        activeChecks = session;
        var ct = session.Token;
        var snapshot = catalogs[0].ToArray();
        using var task = Work.Start("检测本地媒体");
        try
        {
            var last = await Task.Factory.StartNew(() =>
            {
                Thread.CurrentThread.Priority = ThreadPriority.BelowNormal;
                using var probe = new LocalMediaProbe();
                int failed = 0;
                var batch = new List<Photo>();
                long next = Environment.TickCount64 + 1500;
                for (int i = 0; i < snapshot.Length; i++)
                {
                    ct.ThrowIfCancellationRequested();
                    var file = snapshot[i];
                    var result = LocalMediaProbe.Get(file);
                    if (result == ProbeResult.Unknown)
                    {
                        while (pauseChecks || wall.LoadingTiles)
                            if (ct.WaitHandle.WaitOne(150)) ct.ThrowIfCancellationRequested();
                        result = probe.Check(file, ct);
                        if (result == ProbeResult.Readable) LocalMediaProbe.Mark(file, result);
                        else if (result == ProbeResult.Unreadable) batch.Add(file);
                        if (ct.WaitHandle.WaitOne(10)) ct.ThrowIfCancellationRequested();
                    }
                    if (result == ProbeResult.Unreadable) failed++;
                    if (i % 32 == 0 || i == snapshot.Length - 1 || result != ProbeResult.Readable) task.Report($"{i + 1:N0} / {snapshot.Length:N0} · 异常 {failed:N0}");
                    if (batch.Count > 0 && Environment.TickCount64 >= next)
                    {
                        var ready = batch.ToArray();
                        batch.Clear();
                        InvokeAsync(() => ApplyFailures(ready, failed), ct).GetAwaiter().GetResult();
                        next = Environment.TickCount64 + 1500;
                    }
                }
                return (files: batch.ToArray(), failed);
            }, ct, TaskCreationOptions.LongRunning, TaskScheduler.Default);
            if (!ct.IsCancellationRequested) ApplyFailures(last.files, last.failed);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
        catch (Exception) { if (!IsDisposed && source == 0) status.Text = "部分本地媒体暂时无法检测，刷新后重试"; }
        finally { activeChecks = null; }
    }

    void ApplyFailures(Photo[] files, int count)
    {
        if (IsDisposed) return;
        foreach (var file in files)
            if (LocalMediaProbe.Get(file) != ProbeResult.Readable) LocalMediaProbe.Mark(file, ProbeResult.Unreadable);
        UnreadableCount = count;
        if (source != 0 || files.Length == 0) return;
        if (Options.HideUnreadable)
        {
            if (wall.HideFailures(new HashSet<Photo>(files, ReferenceEqualityComparer.Instance)))
                sub.Text = $"{visible.Count:N0} 项   ·   异常 {UnreadableCount:N0} 项";
        }
        else wall.Invalidate();
    }
}
