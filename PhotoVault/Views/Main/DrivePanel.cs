
namespace PhotoVault;

sealed partial class MainWindow
{
    readonly Drive?[] drives = new Drive?[5];
    readonly CancellationTokenSource?[] scans = new CancellationTokenSource?[4];

    readonly string[] notes = ["", "", "", ""];

    async void ConnectDrive()
    {
        if (busy || scans[source] != null) return;
        using var form = new DriveLogin(source == 2 ? Pandre.Core.PanProvider.Baidu : Pandre.Core.PanProvider.Quark);
        if (form.ShowDialog(this) != DialogResult.OK || form.Result == null) return;
        await AcceptLogin(form.Result);
    }
    internal void AttachDrive(Drive? drive)
    {
        autoIndex.StopAuto(source);
        var old = drives[source];
        drives[source] = drive;
        StopWarm(source);
        catalogs[source] = []; ranges[source].Clear();
        notes[source] = drive == null ? "已断开连接" : "已登录，请选择扫描目录。";
        Switch(source);
        if (old != null) { wall.ClearCache(); wall.Invalidate(); old.Dispose(); }
    }
    async void DriveFooter()
    {
        if (busy || binBusy) return;
        if (source == AllDrives) { RefreshAll(); return; }
        if (restoring[source]) return;
        if (scans[source] != null) { CancelScan(); return; }
        if (drives[source] == null)
        {
            Ui.Prompt(this, "网盘只读取已授权的普通目录，未接入隐藏空间。", "授权范围"); return;
        }
        await DisconnectDrive();
    }
    async void DriveAction()
    {
        if (busy || binBusy) return;
        if (source == AllDrives) { ChooseDrive(); return; }
        if (restoring[source]) return;
        if (scans[source] != null) { CancelScan(); return; }
        if (drives[source] is not Drive drive) { ConnectDrive(); return; }
        using var dialog = new ScanPicker(sources[source], drive, Options.Recursive);
        if (dialog.ShowDialog(this) == DialogResult.OK) _ = ScanDriveAsync(dialog.Selected, dialog.Recursive);
        else if (dialog.Expired) await ExpireDrive(source);
    }
    internal void CancelScan()
    {
        if (scans[source] is not { } scan) return;
        scan.Cancel();
        status.Text = "正在停止，已发现的照片会保留…";
        import.Enabled = false;
    }
    void DriveControls()
    {
        if (source == AllDrives) { AllDriveControls(); return; }
        bool active = scans[source] != null;
        bool connected = drives[source] != null;
        import.Enabled = !restoring[source] && scans[source]?.IsCancellationRequested != true;
        clearDrive.Visible = connected && !active;
        clearDrive.Enabled = !restoring[source] && indexing == null;
        status.Width = content.Width - (clearDrive.Visible ? 345 : 211);
        import.Text = active ? "取消扫描" : connected ? "选择扫描" : "扫码登录";
        import.IconSvg = active ? "StopOutlined" : connected ? "FolderOpenOutlined" : "QrcodeOutlined";
        navFooter.Visible = !active && !restoring[source];
        navFooter.Text = connected ? "断开连接" : "授权范围";
        navFooter.IconSvg = active ? "StopOutlined" : connected ? "DisconnectOutlined" : "InfoCircleOutlined";
        status.Text = notes[source] == "" ? "登录后手动选择扫描范围" : notes[source];
    }
    internal int PhotoCount => catalogs[source].Count;
    internal Task ScanDriveAsync(ScanFolder folder, bool recursive) => SyncDrive([new(folder, recursive)], true);
    internal Task RefreshDriveAsync() => SyncDrive(ranges[source].ToArray(), false);

    async Task SyncDrive(ScanRange[] requested, bool remember, int? provider = null)
    {
        int n = provider ?? source;
        if (requested.Length == 0 || restoring[n] || scans[n] != null || drives[n] is not Drive drive) return;
        using var task = Work.Start(sources[n] + (remember ? "扫描" : "刷新"));
        StopWarm(n);
        autoIndex.StartAuto(n, drive);
        var session = cloudLife.Token;
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(session);
        scans[n] = cts;
        var token = cts.Token;
        if (remember) search.Text = "";
        var sync = new DriveSyncViewModel(gallery, n, drive, ranges[n], indexPath);
        sync.Invalidated += () =>
        {
            if (!Showing(n)) return;
            searching?.Cancel();
            featureCache = new();
        };
        sync.Progress += (message, appended) =>
        {
            if (session.IsCancellationRequested) return;
            task.Report(message);
            notes[n] = message;
            if (IsDisposed || !Showing(n)) return;

            UpdateDriveCaption();
            if (appended.HasValue) wall.Appended(appended.Value);
        };
        notes[n] = remember ? "正在扫描  /" + requested[0].Folder.Path : "正在核对已选目录…";
        DriveControls(); UpdateDriveCaption();
        try { await sync.Sync(requested, remember, token, session); }
        catch when (session.IsCancellationRequested) { return; }
        catch { notes[n] = status.Text = "无法读取回收站，请检查本地数据后重试"; return; }
        finally { scans[n] = null; if (!IsDisposed && Showing(n)) DriveControls(); }
        if (IsDisposed || session.IsCancellationRequested || drives[n] != drive) return;
        notes[n] = sync.Summary;
        if (sync.Expired) { await ExpireDrive(n); return; }
        WarmThumbnails(n, drive, sync.ToCache);
        if (!Showing(n)) return;
        DriveControls();
        if (sync.HasChanges || !remember) Filter();
        else
        {
            UpdateDriveCaption();
            if (search.Text.Trim().Length != 0) SearchContent();
        }
    }
    void UpdateDriveCaption()
    {
        if (source == AllDrives) { AllDriveControls(); return; }
        sub.Text = $"{visible.Count:N0} 项   ·   " + (drives[source] == null ? "未连接" : "在线图库");
        if (search.Text.Trim().Length != 0 || visible.Count != 0) return;
        bool active = scans[source] != null;
        wall.EmptyText = active ? "正在查找照片和视频…" : drives[source] == null ? "连接" + sources[source] : "选择要扫描的文件夹";
        wall.EmptyHint = active ? "发现文件后会直接显示，可随时取消扫描" : drives[source] == null ? "扫码登录后，自行选择扫描范围" : "点击选择目录，可指定是否包含子文件夹";
        wall.Invalidate();
    }
}
