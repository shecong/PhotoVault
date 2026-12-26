
namespace PhotoVault;

sealed partial class MainWindow
{
    readonly Drive?[] drives = new Drive?[5];
    readonly AntdUI.Button privateSpace;

    void OpenPrivateSpace() => OpenPrivateSpace(source);

    void OpenPrivateSpace(int n)
    {
        if (n is not (2 or 3) || busy || binBusy || CloudLocked || restoring[n] ||
            scans[n] != null || drives[n] is not PanDrive account) return;
        var cloud = cloudLife.Token;
        using var login = new PrivateUnlockDialog(n == 2 ? "百度隐藏空间" : "夸克隐私空间", () => account.CreatePrivate(cloud), cloud);
        if (login.ShowDialog(this) != DialogResult.OK) return;
        using var session = login.Session;
        if (session == null || session.Lifetime.IsCancellationRequested) return;
        using var browser = new PrivateGallery(session, Options.Recursive);
        browser.Shown += (_, _) => browser.BeginInvoke(() =>
        {
            if (!browser.IsDisposed && !session.Lifetime.IsCancellationRequested) browser.Choose();
        });
        browser.ShowDialog(this);
        if (!cloud.IsCancellationRequested && drives[n] == account && !IsDisposed && session.LockReason != null)
            Ui.Prompt(this, session.LockReason, session.Title);
    }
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
            Ui.Prompt(this, "扫码登录后可选择普通目录。隐藏空间或隐私空间需要单独验证网盘密码，仅限本次在线预览。", "授权范围"); return;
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
        using var dialog = new ScanPicker(sources[source], drive, Options.Recursive,
            drive is PanDrive ? source == 2 ? "隐藏空间" : "隐私空间" : null);
        var choice = dialog.ShowDialog(this);
        if (choice == DialogResult.Retry) OpenPrivateSpace();
        else if (choice == DialogResult.OK) _ = ScanDriveAsync(dialog.Selected, dialog.Recursive);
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
        privateSpace.Text = source == 2 ? "百度隐藏空间" : "夸克隐私空间";
        privateSpace.Visible = drives[source] is PanDrive && !active && !restoring[source];
        status.Width = content.Width - (privateSpace.Visible ? 487 : clearDrive.Visible ? 345 : 211);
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
