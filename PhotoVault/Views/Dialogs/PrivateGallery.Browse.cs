namespace PhotoVault;

sealed partial class PrivateGallery
{
    // Reuse the ordinary gallery's predicate, folder index, tiles and player, but never its catalogs.
    readonly GalleryViewModel view = new();
    readonly AntdUI.Tree tree = new()
    {
        BlockNode = true, Radius = 7, Gap = 7, Font = Ui.Font(9), AccessibleName = "隐私目录树",
        Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Bottom, Bounds = new(18, 106, 217, 464)
    };
    readonly AntdUI.Input query = new()
    {
        PlaceholderText = "搜索文件名", PrefixSvg = "SearchOutlined", Bounds = new(329, 12, 224, 40),
        Anchor = AnchorStyles.Top | AnchorStyles.Right
    };
    readonly AntdUI.Panel kinds = new()
    {
        Radius = 8, Bounds = new(329, 59, 186, 32), Anchor = AnchorStyles.Top | AnchorStyles.Right
    };
    bool rebuilding;
    int treeVersion;

    void SetupBrowser()
    {
        view.Source = drive is BaiduPrivateDrive ? 2 : 3;
        view.Catalogs[view.Source] = gallery.Photos;
        Controls.AddRange([tree, query, kinds]);
        tree.BeforeExpand += (_, e) =>
        {
            if (e.Value && e.Item.Tag is FolderIndex.Node node && e.Item.Sub.Count == 1 && e.Item.Sub[0].Tag == null)
                MainWindow.Populate(e.Item, node);
        };
        tree.SelectChanged += (_, _) =>
        {
            if (rebuilding || tree.SelectItem?.Tag is not FolderIndex.Node node) return;
            view.Folder = node.Scope;
            Filter();
        };
        query.TextChanged += (_, _) => Filter();
        string[] labels = ["全部", "照片", "视频"];
        for (int i = 0; i < labels.Length; i++)
        {
            var kind = (MediaKind)i;
            var b = Ui.Btn(kinds, labels[i], "", 62 * i, 0, 62, () => { view.Filter = kind; PaintKinds(); Filter(); });
            b.Tag = kind;
            b.Font = Ui.Font(9);
            b.Height = 32;
            b.Radius = 7;
        }
        var minus = Ui.Btn(this, "", "MinusOutlined", 526, 56, 40, () => wall.StepZoom(-1));
        var plus = Ui.Btn(this, "", "PlusOutlined", 570, 56, 40, () => wall.StepZoom(1));
        minus.Anchor = plus.Anchor = AnchorStyles.Top | AnchorStyles.Right;
        wall.Reset(view.Results);
        BuildTree();
    }

    protected override void OnAppearanceChanged() => PaintKinds();
    void PaintKinds()
    {
        tree.BackActive = Ui.Selected;
        tree.ForeActive = Ui.Blue;
        kinds.Back = Ui.Pill;
        foreach (var button in kinds.Controls.OfType<AntdUI.Button>())
        {
            bool active = Equals(button.Tag, view.Filter);
            button.DefaultBack = active ? Ui.Active : Ui.Pill;
            button.ForeColor = active ? Ui.Blue : Ui.Ink;
        }
    }

    void ResetBrowser()
    {
        undo.Clear();
        wall.Selection = null;
        view.Folder = null;
        view.Filter = MediaKind.None;
        query.Text = "";
        PaintKinds();
        Filter();
        BuildTree();
        UpdateSelection();
    }

    async void Filter()
    {
        if (drive.Lifetime.IsCancellationRequested) return;
        try
        {
            if (!await view.FilterAsync(query.Text ?? "", Work, drive.Lifetime) || drive.Lifetime.IsCancellationRequested) return;
            wall.Reset(view.Results);
            if (scanning == null && !deleting) status.Text = $"显示 {view.Results.Count:N0} / {gallery.Photos.Count:N0} 项  ·  双击预览";
        }
        catch (OperationCanceledException) { }
    }

    async void BuildTree()
    {
        int generation = ++treeVersion;
        var files = gallery.Photos.ToArray();
        var ct = drive.Lifetime;
        try
        {
            var index = await Task.Run(() => FolderIndex.Build(files, view.Source, ct), ct);
            if (ct.IsCancellationRequested || generation != treeVersion) return;
            rebuilding = tree.PauseLayout = true;
            try
            {
                tree.Items.Clear();
                var root = MainWindow.FolderItem(index.Root);
                root.Text = (drive is BaiduPrivateDrive ? "隐藏空间" : "隐私空间") + $"   {files.Length:N0}";
                root.IconSvg = "UnlockOutlined";
                tree.Items.Add(root);
                if (view.Folder != null && !index.Exists(view.Folder)) { view.Folder = null; Filter(); }
                var selected = root;
                while (selected.Tag is FolderIndex.Node node && node.Children.Count > 0)
                {
                    MainWindow.Populate(selected, node);
                    selected.Expand = true;
                    var next = selected.Sub.FirstOrDefault(x => x.Tag is FolderIndex.Node { Scope: { } scope } &&
                        view.Folder?.Prefix.StartsWith(scope.Prefix, StringComparison.Ordinal) == true);
                    if (next == null) break;
                    selected = next;
                }
                tree.Select(selected);
            }
            finally { tree.PauseLayout = rebuilding = false; }
        }
        catch (OperationCanceledException) { }
    }
}
