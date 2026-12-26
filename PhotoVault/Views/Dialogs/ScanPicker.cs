namespace PhotoVault;

sealed class ScanPicker : AppWindow
{
    readonly AntdUI.Tree tree = new() { Bounds = new(24, 70, 465, 277), BlockNode = true, Gap = 8, Radius = 8, BackActive = Color.FromArgb(228, 240, 255), ForeActive = Ui.Blue };
    readonly AntdUI.Checkbox children = new() { Text = "包含子文件夹", Checked = true, Bounds = new(26, 390, 185, 36) };
    readonly CancellationTokenSource life = new();
    readonly System.Windows.Forms.Timer probe = new() { Interval = 220 };
    readonly Dictionary<AntdUI.TreeItem, Task<FolderListing>> listings = new();
    int pending;
    readonly AntdUI.Label label;
    readonly Drive drive;
    public bool Expired { get; private set; }
    public ScanFolder Selected => (ScanFolder)tree.SelectItem!.Tag!;
    public bool Recursive => children.Checked;

    public ScanPicker(string name, Drive drive, bool recursive = true, string? privateLabel = null)
    {
        this.drive = drive;
        children.Checked = recursive;
        Text = name + " · 选择扫描范围"; SetContentSize(515, 502); BackColor = Color.White;
        Font = Ui.Font(); StartPosition = FormStartPosition.CenterParent; MaximizeBox = MinimizeBox = false; Resizable = false;
        Ui.Label(this, "选择要扫描的文件夹", 23, 12, 250, 46, 15, true);
        Ui.Label(this, "标识仅统计本层文件", 340, 17, 158, 36, 9).ForeColor = Ui.Muted;
        label = Ui.Label(this, "", 25, 351, 460, 36, 9); label.ForeColor = Ui.Muted;
        Controls.AddRange([tree, children]);
        tree.SelectChanged += (_, _) => Describe();
        children.CheckedChanged += (_, _) => Describe();
        tree.BeforeExpand += (_, e) => { if (e.Value) Expand(e.Item); };
        var root = Node(name + "  /", drive.Top);
        var locked = new AntdUI.TreeItem(privateLabel ?? "") { IconSvg = "LockOutlined" };
        if (privateLabel != null) tree.Items.Add(locked);
        tree.Items.Add(root); tree.Select(root);
        Ui.Btn(this, "取消", "", 208, 442, 107, () => DialogResult = DialogResult.Cancel);
        var start = Ui.Btn(this, "开始扫描", "SearchOutlined", 320, 442, 170, () =>
        {
            if (tree.SelectItem == locked) DialogResult = DialogResult.Retry;
            else if (tree.SelectItem?.Tag is ScanFolder) DialogResult = DialogResult.OK;
        }, true);
        tree.SelectChanged += (_, _) =>
        {
            bool needsUnlock = tree.SelectItem == locked;
            children.Visible = !needsUnlock;
            start.Text = needsUnlock ? "验证并进入" : "开始扫描";
            start.IconSvg = needsUnlock ? "UnlockOutlined" : "SearchOutlined";
            if (needsUnlock) label.Text = "需要网盘二级密码，普通扫描不会读取此空间。";
        };
        probe.Tick += (_, _) =>
        {
            if (pending >= 2) return;
            for (int y = 6; y < tree.Height; y += 12)
            {
                var node = tree.HitTest(tree.Width / 2, y, out _);
                if (node?.Tag is not ScanFolder || listings.ContainsKey(node)) continue;
                _ = LoadListing(node);
                break;
            }
        };
        Shown += (_, _) =>
        {
            root.Expand = true;
            Expand(root);
            if (drive is not PrivateDrive) probe.Start();
        };
        FormClosed += (_, _) => { probe.Dispose(); life.Cancel(); };
    }
    static AntdUI.TreeItem Node(string name, ScanFolder folder)
    {
        var node = new AntdUI.TreeItem(name + "    …") { Tag = folder, Name = name, IconSvg = "FolderOutlined" };
        node.Sub.Add(new AntdUI.TreeItem("正在读取目录…") { Enabled = false });
        return node;
    }
    void Describe()
    {
        label.Text = tree.SelectItem?.Tag is ScanFolder f ?
            (f.Path.Length == 0 ? (Recursive ? drive is PrivateDrive ? "将扫描本次解锁的空间" : "将扫描整个网盘的普通目录" : "仅扫描根目录") : "扫描范围  /" + f.Path)
            : "请选择有效的文件夹";
    }
    async Task<FolderListing?> LoadListing(AntdUI.TreeItem node)
    {
        if (node.Tag is not ScanFolder folder || life.IsCancellationRequested) return null;
        var ct = life.Token;
        var first = !listings.TryGetValue(node, out var task);
        if (first)
        {
            pending++;
            listings[node] = task = Task.Run(() => drive.Folders(folder, ct), ct);
        }
        try
        {
            using var operation = Work.Start("读取目录");
            var listing = await task!;
            if (ct.IsCancellationRequested) return null;
            if (first)
            {
                var (suffix, color) = listing.Media switch
                {
                    MediaKind.Photo => ("    [照片]", Ui.Blue),
                    MediaKind.Video => ("    [视频]", Ui.Video),
                    MediaKind.Photo | MediaKind.Video => ("    [照片]  [视频]", Ui.Mixed),
                    _ => ("", tree.ForeColor)
                };
                node.Text = node.Name + suffix;
                node.Fore = color;
                if (listing.Folders.Count == 0) node.Sub.Clear();
            }
            return listing;
        }
        catch (Pandre.Core.PanException ex) when (ex.IsAuthExpired && !ct.IsCancellationRequested)
        {
            Expired = true;
            DialogResult = DialogResult.Abort;
        }
        catch (Exception)
        {
            if (!ct.IsCancellationRequested) node.Text = node.Name + "    [未读取]";
        }
        finally { if (first) pending--; }
        return null;
    }
    async void Expand(AntdUI.TreeItem node)
    {
        if (node.Tag is not ScanFolder folder || node.Sub.Count != 1 || node.Sub[0].Tag != null) return;
        node.Sub[0].Tag = "loading";
        if (listings.TryGetValue(node, out var prior) && !prior.IsCompletedSuccessfully && prior.IsCompleted)
            listings.Remove(node);
        var listing = await LoadListing(node);
        if (life.IsCancellationRequested || Expired) return;
        tree.PauseLayout = true;
        try
        {
            node.Sub.Clear();
            if (listing == null) node.Sub.Add(new AntdUI.TreeItem("读取失败，收起后展开重试") { Enabled = false });
            else foreach (var child in listing.Folders)
                node.Sub.Add(Node(child.Path[folder.Path.Length..].TrimEnd('/'), child));
        }
        finally { tree.PauseLayout = false; }
    }
}
