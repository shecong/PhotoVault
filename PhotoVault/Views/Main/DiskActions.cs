namespace PhotoVault;

sealed partial class MainWindow
{
    AntdUI.Button scanDisk = null!;
    CancellationTokenSource? diskJob;

    void SetupDiskScan(int right)
    {
        scanDisk = Ui.Btn(content, "全盘扫描", "SearchOutlined", right - 279, content.Height - 46, 135, ChooseDisks);
        scanDisk.Anchor = AnchorStyles.Bottom | AnchorStyles.Right;
    }

    async void ChooseDisks()
    {
        if (diskJob != null) { diskJob.Cancel(); return; }
        if (busy || source != 0) return;
        try
        {
            var roots = await Task.Run(DiskScanViewModel.Roots);
            if (IsDisposed || source != 0 || diskJob != null || busy) return;
            using var dialog = new DiskPicker(roots);
            if (dialog.ShowDialog(this) == DialogResult.OK) await ScanDisks(dialog.Selected);
        }
        catch { if (!IsDisposed) status.Text = "磁盘扫描中断，已保留找到的文件。"; }
    }

    internal async Task ScanDisks(string[] roots)
    {
        if (diskJob != null || roots.Length == 0) return;
        using var job = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
        diskJob = job;
        var scan = new DiskScanViewModel();
        using var progress = Work.Start("全盘扫描");
        var snapshot = catalogs[0].ToArray();
        int added = 0;
        folders[0] = null;
        scanDisk.Text = "取消扫描";
        status.Text = "正在查找照片和视频…";
        try
        {
            var seen = await Task.Run(() => snapshot.Select(p => p.Path).ToHashSet(StringComparer.OrdinalIgnoreCase), job.Token);
            await scan.Run(roots, group =>
            {
                if (IsDisposed) return;
                int previous = visible.Count;
                foreach (var file in group)
                    if (seen.Add(file.Path)) { gallery.Append(0, file); added++; }
                progress.Report($"新增 {added:N0} 项");
                if (source != 0) return;
                if (visible.Count != previous) wall.Appended(previous);

                sub.Text = $"{visible.Count:N0} 项";
            }, job.Token);
        }
        catch (OperationCanceledException) when (job.IsCancellationRequested) { }
        finally
        {
            diskJob = null;
            if (!IsDisposed)
            {
                RequestChecks();
                scanDisk.Text = "全盘扫描";
                if (source == 0)
                {
                    Filter();
                    status.Text = (job.IsCancellationRequested ? "已取消" : "扫描结束") + $" · 新增 {added:N0} 项 · 无法读取 {scan.Skipped:N0} 项";
                }
            }
        }
    }
}
