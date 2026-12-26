namespace PhotoVault;

sealed partial class MainWindow
{
    readonly AntdUI.Tree folderTree = new()
    {
        BlockNode = true, Radius = 7, Gap = 7, Font = Ui.Font(9), Visible = false,
        AccessibleName = "图库目录树", Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Bottom
    };
    readonly System.Windows.Forms.Timer folderChanges = new() { Interval = 850 };
    readonly ToolTip folderTip = new();
    AntdUI.Button folderToggle = null!;
    CancellationTokenSource? treeJob;
    (List<Photo>? First, List<Photo>? Second, int Count) indexed;
    bool treeOpen, renderingTree;
    readonly Font narrowTitle = Ui.Font(15, true);
    Font regularTitle = null!;
    internal AntdUI.Tree FolderTree => folderTree;
    internal sealed record PrivateBranch(int Provider);

    void SetupFolderTree()
    {
        regularTitle = title.Font;
        folderToggle = Ui.Btn(content, "目录", "ApartmentOutlined", 188, 26, 88, ToggleFolders);
        folderToggle.AccessibleName = "目录";
        folderToggle.Font = Ui.Font(9);
        folderToggle.BringToFront();
        folderTree.Bounds = new(22, wall.Top, 222, wall.Height);
        content.Controls.Add(folderTree);
        folderTree.BeforeExpand += (_, e) =>
        {
            if (e.Value && e.Item.Tag is FolderIndex.Node node && e.Item.Sub.Count == 1 && e.Item.Sub[0].Tag == null)
                Populate(e.Item, node);
        };
        folderTree.SelectChanged += (_, _) =>
        {
            if (renderingTree) return;
            if (folderTree.SelectItem?.Tag is PrivateBranch branch)
            {
                var original = source;
                BeginInvoke(() =>
                {
                    if (!treeOpen || IsDisposed || original != source || !Equals(folderTree.SelectItem?.Tag, branch)) return;
                    OpenPrivateSpace(branch.Provider);
                    if (!IsDisposed && treeOpen && original == source) { indexed = default; RefreshFolders(); }
                });
                return;
            }
            if (folderTree.SelectItem?.Tag is not FolderIndex.Node node) return;
            if (gallery.Folder == node.Scope) return;
            if (wall.Selection != null) EndSelection();
            gallery.Folder = node.Scope;
            folderTip.SetToolTip(folderToggle, node.Scope == null ? "收起目录" : "当前目录  " + node.Scope.Prefix);
            Filter();
        };
        folderChanges.Tick += (_, _) => RefreshFolders();
        Disposed += (_, _) => { treeJob?.Cancel(); folderChanges.Dispose(); folderTip.Dispose(); narrowTitle.Dispose(); };
        content.SizeChanged += (_, _) => LayoutFolders();
        LayoutFolders();
        folderTip.SetToolTip(folderToggle, "按目录筛选");
    }

    void LayoutFolders()
    {
        var compact = content.Width < 848;
        folderToggle.Width = compact ? 42 : 88;
        folderToggle.Text = compact ? "" : "目录";
        folderToggle.Left = Math.Min(260, content.Width - 496 - folderToggle.Width);
        title.Width = Math.Clamp(folderToggle.Left - title.Left - 6, 120, 224);
        title.Font = title.Width < 215 ? narrowTitle : regularTitle;
        var width = Math.Clamp(content.Width / 4, 195, 280);
        folderTree.Width = width;
        int left = treeOpen ? folderTree.Right + 12 : 30;
        wall.SetBounds(left, wall.Top, Math.Max(1, content.Width - left - 12), wall.Height);
    }

    internal void ToggleFolders()
    {
        if (treeOpen) { CloseFolders(true); return; }
        treeOpen = folderTree.Visible = true;
        folderTree.BackActive = Ui.Selected;
        folderTree.ForeActive = folderToggle.ForeColor = Ui.Blue;
        folderToggle.DefaultBack = Ui.Selected;
        folderTip.SetToolTip(folderToggle, "收起目录并清除目录筛选");
        LayoutFolders();
        folderChanges.Start();
        RefreshFolders();
    }

    void CloseFolders(bool apply)
    {
        if (!treeOpen) return;
        folderChanges.Stop();
        treeJob?.Cancel();
        treeOpen = folderTree.Visible = false;
        indexed = default;
        bool filtered = gallery.Folder != null;
        gallery.Folder = null;
        folderTree.Items.Clear();
        folderToggle.DefaultBack = Ui.Pill;
        folderToggle.ForeColor = Ui.Ink;
        folderTip.SetToolTip(folderToggle, "按目录筛选");
        LayoutFolders();
        if (apply && filtered) Filter();
    }

    async void RefreshFolders()
    {
        if (!treeOpen || IsDisposed || lifetime.IsCancellationRequested || treeJob is { IsCancellationRequested: false }) return;
        int n = source;
        var first = catalogs[n == AllDrives ? 2 : n];
        var second = n == AllDrives ? catalogs[3] : null;
        var key = (first, second, first.Count + (second?.Count ?? 0));
        if (indexed == key) return;
        var files = second == null ? first.ToArray() : first.Concat(second).ToArray();
        using var job = CancellationTokenSource.CreateLinkedTokenSource(n == 0 ? lifetime.Token : cloudLife.Token);
        treeJob = job;
        try
        {
            var index = await Task.Run(() => FolderIndex.Build(files, n, job.Token), job.Token);
            if (job.IsCancellationRequested || IsDisposed || !treeOpen || source != n) return;
            bool missing = gallery.Folder != null && !index.Exists(gallery.Folder);
            if (missing) gallery.Folder = null;
            RenderFolders(index);
            indexed = key;
            if (missing) Filter();
        }
        catch (OperationCanceledException) { }
        catch (Exception) { if (!IsDisposed) status.Text = "目录加载失败，请收起后重试。"; }
        finally { if (treeJob == job) treeJob = null; }
    }

    internal static AntdUI.TreeItem FolderItem(FolderIndex.Node node)
    {
        var item = new AntdUI.TreeItem($"{node.Name}   {node.Count:N0}")
        {
            Tag = node, Name = node.Name, IconSvg = node.Scope == null ? "AppstoreOutlined" : "FolderOutlined"
        };
        if (node.Children.Count > 0) item.Sub.Add(new AntdUI.TreeItem("…") { Enabled = false });
        return item;
    }

    internal static void Populate(AntdUI.TreeItem item, FolderIndex.Node node)
    {
        item.Sub.Clear();
        foreach (var child in node.Children.Values.OrderBy(x => x.Name, StringComparer.CurrentCultureIgnoreCase))
            item.Sub.Add(FolderItem(child));
    }

    void RenderFolders(FolderIndex index)
    {
        renderingTree = folderTree.PauseLayout = true;
        try
        {
            folderTree.Items.Clear();
            foreach (var n in Providers)
            {
                if ((source != n && source != AllDrives) || drives[n] is not PanDrive) continue;
                var caption = source == AllDrives ? n == 2 ? "百度隐藏空间" : "夸克隐私空间" :
                    n == 2 ? "隐藏空间" : "隐私空间";
                folderTree.Items.Add(new AntdUI.TreeItem(caption) { Tag = new PrivateBranch(n), IconSvg = "LockOutlined" });
            }
            var root = FolderItem(index.Root);
            folderTree.Items.Add(root);
            var selected = root;
            var current = index.Root;
            // Materialize just the next level and the selected ancestry, even in large repositories.
            while (current.Children.Count > 0)
            {
                Populate(selected, current);
                selected.Expand = true;
                if (gallery.Folder is not { } active || current.Scope == active) break;
                var child = selected.Sub.FirstOrDefault(x => x.Tag is FolderIndex.Node { Scope: { } scope } &&
                    scope.Origin == active.Origin && active.Prefix.StartsWith(scope.Prefix, StringComparison.Ordinal));
                if (child == null) break;
                selected = child;
                current = (FolderIndex.Node)child.Tag!;
            }
            folderTree.Select(selected);
        }
        finally { folderTree.PauseLayout = renderingTree = false; }
    }
}
