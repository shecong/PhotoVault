using Microsoft.Win32;

namespace PhotoVault;

sealed partial class PrivateGallery : AppWindow
{
    readonly PrivateDrive drive;
    readonly PrivateGalleryViewModel gallery;
    readonly Wall wall = new() { EmptyText = "选择要浏览的目录", EmptyHint = "照片和视频只在本次解锁期间显示" };
    readonly AntdUI.Button scan;
    readonly AntdUI.Label status;
    CancellationTokenSource? scanning;
    Form? child;
    bool recursive;

    internal PrivateGallery(PrivateDrive drive, bool recursive)
    {
        this.drive = drive;
        this.recursive = recursive;
        gallery = new(drive);
        Text = drive.Title;
        StartPosition = FormStartPosition.CenterParent;
        Font = Ui.Font();
        SetContentSize(980, 620);
        MinimumSize = new(920, 480);
        Ui.Label(this, drive.Title, 24, 9, 300, 49, 18, true);
        Ui.Label(this, "独立图库  ·  关闭或解锁满 15 分钟后上锁", 26, 59, 280, 31, 9).ForeColor = Ui.Muted;
        scan = Ui.Btn(this, "选择目录", "FolderOpenOutlined", 558, 12, 132, Choose, true);
        var close = Ui.Btn(this, "立即上锁", "LockOutlined", 825, 12, 132, Close);
        scan.Anchor = close.Anchor = AnchorStyles.Top | AnchorStyles.Right;
        wall.Bounds = new(245, 106, 728, 464);
        wall.Anchor = AnchorStyles.Left | AnchorStyles.Right | AnchorStyles.Top | AnchorStyles.Bottom;
        Controls.Add(wall);
        status = Ui.Label(this, "请选择要扫描的目录", 25, 577, 755, 34, 9);
        status.ForeColor = Ui.Muted;
        status.Anchor = AnchorStyles.Left | AnchorStyles.Right | AnchorStyles.Bottom;
        wall.LoadBytes = (p, ct) => Task.Run(() => drive.Read(p, true, ct), ct);
        wall.Open = OpenMedia;
        wall.EmptyAction = () => { if (scanning == null && !deleting && gallery.Photos.Count == 0) Choose(); };
        SetupBrowser();
        SetupDeletion();
        gallery.Appended += before =>
        {
            var previous = view.Results.Count;
            for (int i = before; i < gallery.Photos.Count; i++)
                if (view.Matches(gallery.Photos[i])) view.Results.Add(gallery.Photos[i]);
            wall.Appended(previous);
            status.Text = $"已发现 {gallery.Photos.Count:N0} 项  ·  可随时取消";
            Work.Current?.Report($"{gallery.Photos.Count:N0} 项");
        };
        KeyPreview = true;
        KeyDown += (_, e) => { if (e.KeyCode == Keys.Escape) Close(); };
        CancellationTokenRegistration registration = default;
        Shown += (_, _) =>
        {
            var ui = SynchronizationContext.Current!;
            registration = drive.Lifetime.Register(() => ui.Post(_ => EndSession(), null));
            SystemEvents.SessionSwitch += OnSessionSwitch;
        };
        FormClosed += (_, _) =>
        {
            SystemEvents.SessionSwitch -= OnSessionSwitch;
            registration.Dispose();
            drive.Lock();
            wall.ClearCache();
            gallery.Photos.Clear();
            view.Results.Clear();
            undo.Clear();
            tree.Items.Clear();
        };
    }

    void OnSessionSwitch(object sender, SessionSwitchEventArgs e)
    {
        if (e.Reason is SessionSwitchReason.SessionLock or SessionSwitchReason.SessionLogoff
            or SessionSwitchReason.RemoteDisconnect or SessionSwitchReason.ConsoleDisconnect) drive.Lock();
    }
    void EndSession()
    {
        if (IsDisposed || !IsHandleCreated) return;
        if (child != null)
        {
            // VideoPreview finishes stopping VLC asynchronously before ShowDialog returns.
            Opacity = child.Opacity = 0;
            child.Close();
        }
        else Close();
    }

    DialogResult ShowChild(Form form)
    {
        if (drive.Lifetime.IsCancellationRequested) return DialogResult.Cancel;
        child = form;
        try { return form.ShowDialog(this); }
        finally
        {
            child = null;
            if (drive.Lifetime.IsCancellationRequested && !IsDisposed) Close();
        }
    }
    internal async void Choose()
    {
        if (deleting || drive.Lifetime.IsCancellationRequested) return;
        if (scanning != null) { scanning.Cancel(); scan.Enabled = false; return; }
        using var dialog = new ScanPicker(drive.Title, drive, recursive);
        if (ShowChild(dialog) != DialogResult.OK || drive.Lifetime.IsCancellationRequested) return;
        recursive = dialog.Recursive;
        using var job = Work.Start("扫描目录");
        using var stop = new CancellationTokenSource();
        scanning = stop;
        wall.ClearCache();
        gallery.Photos.Clear();
        ResetBrowser();
        wall.EmptyText = "正在查找照片和视频…";
        scan.Text = "取消扫描";
        scan.IconSvg = "StopOutlined";
        status.Text = "正在读取目录…";
        try
        {
            await gallery.Scan(dialog.Selected, recursive, stop.Token);
            if (!drive.Lifetime.IsCancellationRequested)
                status.Text = (stop.IsCancellationRequested ? "已取消，保留 " : "已完成，共 ") +
                    $"{gallery.Photos.Count:N0} 项  ·  双击预览";
        }
        catch
        {
            if (!drive.Lifetime.IsCancellationRequested) status.Text = "部分目录无法读取，已保留找到的项目。请检查连接或网盘权限。";
        }
        finally
        {
            scanning = null;
            if (!drive.Lifetime.IsCancellationRequested)
            {
                scan.Enabled = true;
                scan.Text = "选择目录";
                scan.IconSvg = "FolderOpenOutlined";
                BuildTree();
                UpdateSelection();
                wall.EmptyText = "当前没有照片或视频";
                wall.Invalidate();
            }
        }
    }

    internal void OpenMedia(int index)
    {
        var list = view.Results;
        if (drive.Lifetime.IsCancellationRequested || (uint)index >= list.Count) return;
        if (list[index].IsVideo)
        {
            using var video = new VideoPreview(new VideoPlaylist(list, index), p => new VideoSource(
                (_, _, _) => throw new NotSupportedException(),
                OpenStream: (ct, received) => drive.OpenVideo(p, ct, received)), canSave: false);
            ShowChild(video);
        }
        else
        {
            var photos = list.Where(p => !p.IsVideo).ToList();
            using var preview = new Preview(photos, photos.IndexOf(list[index]),
                (p, ct) => Task.Run(() => drive.Read(p, false, ct), ct), wall.CopyPreview, canSave: false);
            ShowChild(preview);
        }
    }
}
