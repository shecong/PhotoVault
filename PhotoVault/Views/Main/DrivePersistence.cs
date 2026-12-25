namespace PhotoVault;

sealed partial class MainWindow
{
    readonly List<ScanRange>[] ranges = [[], [], [], []];
    readonly bool[] restoring = new bool[4];
    readonly CancellationTokenSource?[] warming = new CancellationTokenSource?[4];
    readonly AntdUI.Button clearDrive;
    string CachePath(int n, Drive drive) => Path.Combine(Path.GetDirectoryName(indexPath)!, $"wall-{n}-{drive.IndexScope}.sqlite");

    void SetupDriveCache(int n, Drive drive)
    {
        drive.Cache = new DriveCache(CachePath(n, drive));
        autoIndex.StartAuto(n, drive);
    }

    Task wallRestores = Task.CompletedTask;
    void ScheduleCachedWalls(bool open)
    {
        var available = new[] { 2, 3 }.Where(n => drives[n]?.Cache?.Exists == true)
            .OrderByDescending(n => drives[n]!.Cache!.LastWrite).ToArray();
        if (available.Length == 0) return;
        foreach (int n in available) restoring[n] = true;
        if (open && Options.RestoreWall) Switch(available.Length > 1 ? AllDrives : available[0]);
        wallRestores = Task.WhenAll(available.Select(RestoreWall));
    }

    internal async Task RestoreWall(int n)
    {
        if (drives[n] is not Drive drive || drive.Cache is not DriveCache db) return;
        using var task = Work.Start(sources[n] + "恢复缓存");
        restoring[n] = true;
        notes[n] = "正在加载本地照片墙…";
        if (source == n) DriveControls();
        try
        {
            var hidden = await Task.Run(() => recycle.Store(n).Read().ToLookup(r => r.File.Blob));
            var saved = await Task.Run(db.Ranges);
            if (IsDisposed || drives[n] != drive) return;
            ranges[n].AddRange(saved);
            foreach (var range in saved) drive.Restore(range.Folder);
            long cursor = 0;
            while (!cloudLife.IsCancellationRequested)
            {
                var page = await Task.Run(() => db.Page(cursor));
                if (IsDisposed || drives[n] != drive) return;
                cursor = page.Cursor;
                int previous = visible.Count;
                foreach (var entry in page.Items)
                {
                    var photo = entry with { Origin = n };
                    if (hidden[photo.Blob].Any(r => !r.Unconfirmed && r.Matches(photo))) continue;
                    drive.Restore(photo);
                    gallery.Append(n, photo);
                }
                if (Showing(n) && previous != visible.Count)
                {
                    wall.Appended(previous);
                    UpdateDriveCaption();
                }
                task.Report($"{catalogs[n].Count:N0} 项");
                if (page.Items.Count < 256) break;
            }
            notes[n] = $"本地缓存 {catalogs[n].Count:N0} 项   ·   点击刷新检查变化";
        }
        catch { notes[n] = "本地缓存读取失败，请清除缓存后重新扫描"; }
        finally
        {
            if (drives[n] == drive) restoring[n] = false;
            if (!IsDisposed && Showing(n) && drives[n] == drive)
            {
                DriveControls(); UpdateDriveCaption();
                if (source == AllDrives) Filter();
                if (search.Text.Trim().Length > 0) SearchContent();
            }
        }
    }

    void WarmThumbnails(int n, Drive drive, Photo[] photos)
    {
        if (drive.Cache == null || photos.Length == 0) return;
        var job = CancellationTokenSource.CreateLinkedTokenSource(cloudLife.Token);
        warming[n] = job;
        _ = Run();
        async Task Run()
        {
            using var task = Work.Start(sources[n] + "缓存缩略图");
            int done = 0;
            try
            {
                await Task.Run(async () =>
                {
                    foreach (var p in drive.Cache.Missing(photos))
                    {
                        if (job.IsCancellationRequested) break;
                        try
                        {
                            var bytes = await drive.ThumbnailOnly(p, job.Token);
                            // A visible tile can finish loading before its metadata batch is committed.
                            if (bytes != null && !job.IsCancellationRequested && drive.Cache.Thumbnail(p) == null)
                                drive.Cache.Thumbnail(p, Images.Encode(bytes, default).Item1);
                        }
                        catch (Exception) { if (job.IsCancellationRequested) break; }
                        task.Report($"已处理 {++done:N0} 张");
                    }
                });
            }
            catch (OperationCanceledException) { }
            catch (Exception)
            {
                if (!IsDisposed && warming[n] == job && source == n) status.Text = "缩略图缓存异常，请刷新重试";
            }
            finally
            {
                if (warming[n] == job) warming[n] = null;
                job.Dispose();
            }
        }
    }

    void StopWarm(int n)
    {
        warming[n]?.Cancel();
        warming[n] = null;
    }

    async void ConfirmClearDrive()
    {
        if (source == 1)
        {
            if (Ui.Prompt(this, "清除所有 GitHub 图库在本机保存的缩略图？已显示的画面、登录和仓库原件都会保留。", "清除缓存", MessageBoxButtons.OKCancel) != DialogResult.OK) return;
            using var op = Work.Start("清除 GitHub 缩略图");
            try { await Task.Run(previews.Clear); if (!IsDisposed && source == 1) status.Text = "已清除本机 GitHub 缩略图缓存"; }
            catch { if (!IsDisposed) Ui.Prompt(this, "清除失败，请检查缓存目录权限。", "清除缓存"); }
            return;
        }
        int n = source;
        if (n is not (2 or 3) || restoring[n] || scans[n] != null || indexing != null) return;
        if (Ui.Prompt(this, $"清除{sources[n]}的本地照片列表、缩略图和扫描范围？\n网盘文件、登录和智能索引都会保留。",
            "清除缓存", MessageBoxButtons.OKCancel, MessageBoxIcon.Question) == DialogResult.OK)
            await ClearDriveCache(n);
    }

    internal async Task ClearDriveCache(int n)
    {
        if (drives[n] is not Drive drive || scans[n] != null || restoring[n]) return;
        using var task = Work.Start(sources[n] + "清除缓存");
        restoring[n] = true;
        autoIndex.StopAuto(n);
        StopWarm(n);
        if (source == n)
        {
            searching?.Cancel();
            wall.ClearCache();
            DriveControls();
        }
        try
        {
            if (drive.Cache != null) await Task.Run(drive.Cache.Clear);
            if (IsDisposed || drives[n] != drive) return;
            drive.ClearMemory();
            ranges[n].Clear();
            catalogs[n] = [];
            notes[n] = "本地照片列表与缩略图已清除";
        }
        catch { notes[n] = "清除失败，请检查缓存文件是否被占用"; }
        finally
        {
            if (drives[n] == drive) restoring[n] = false;
            if (!IsDisposed && source == n) Switch(n);
        }
    }
}
