namespace PhotoVault;

sealed partial class MainWindow : AppWindow
{
    const int AllDrives = GalleryViewModel.AllDrives;
    bool Showing(int n) => source == n || source == AllDrives && n is 2 or 3;
    internal GitHubReleases Releases { get; }
    readonly Wall wall = new();
    readonly AntdUI.Panel sidebar = new() { Radius = 0, Back = Color.FromArgb(245, 246, 249), Dock = DockStyle.Left, Width = 216, BackColor = Color.FromArgb(245, 246, 249) };
    readonly AntdUI.Panel content = new() { Radius = 0, Dock = DockStyle.Fill, BackColor = Color.White };
    readonly AntdUI.Label title, sub, status, identity;
    readonly AntdUI.Input search;
    readonly AntdUI.Button import, logout, refresh;

    readonly List<AntdUI.Button> nav = [];
    readonly string[] sources = ["本地照片", "GitHub 图库", "百度网盘", "夸克网盘", "全部网盘"];
    readonly GalleryViewModel gallery = new();
    List<Photo>[] catalogs => gallery.Catalogs;
    readonly string?[] folders = new string?[5];
    readonly CancellationTokenSource lifetime = new();
    Cloud? cloud;
    string user = "";
    Library? library;
    int source => gallery.Source;
    bool managingSession;
    readonly bool[] updating = new bool[5];
    bool busy => managingSession || updating[source];
    List<Photo> visible => gallery.Results;
    internal IReadOnlyList<Photo> Results => visible;


    internal MainWindow(string sessionDirectory)
    {
        settingsDirectory = sessionDirectory;
        Security = new(sessionDirectory);
        CloudLocked = Security.Enabled;
        Options = GeneralSettings.Read(sessionDirectory);
        wall.Target = Options.Tile;
        gallery.LocalPredicate = Options.LocalPredicate();
        semantic.Enabled = RuntimeAssets.ClipAvailable;
        semantic.Checked = RuntimeAssets.ClipAvailable && Options.Semantic;
        Appearance.Initialize(sessionDirectory);
        Releases = new(sessionDirectory);
        sessions = new DriveSessions(sessionDirectory);
        
        Text = "光屿相册  ·  PhotoVault"; Font = Ui.Font(); SetContentSize(1170, 760);
        StartPosition = FormStartPosition.CenterScreen; MinimumSize = new(940, 720);
        Controls.Add(content); Controls.Add(sidebar);
        sidebar.Controls.Add(Ui.Brand());
        Ui.Label(sidebar, "光屿相册", 63, 20, 109, 45, 15, true);
        Ui.Label(sidebar, "图库", 24, 97, 166, 25, 9, true).ForeColor = Ui.Muted;
        Ui.Label(sidebar, "在线网盘", 24, 222, 166, 25, 9, true).ForeColor = Ui.Muted;
        string[] icons = ["PictureOutlined", "GithubOutlined", "CloudOutlined", "CloudServerOutlined", "AppstoreOutlined"];
        for (int i = 0; i < sources.Length; i++)
        {
            int n = i;
            var b = Ui.Btn(sidebar, sources[i], icons[i], 12, i < 2 ? 128 + i * 47 : i == AllDrives ? 251 : 298 + (i - 2) * 47, 191, () => Navigate(n));
            b.TextAlign = ContentAlignment.MiddleLeft; b.Padding = new(12, 0, 0, 0); nav.Add(b);
        }
        var link = Ui.Btn(sidebar, "连接 / 切换仓库", "LinkOutlined", 12, sidebar.Height - 112, 191, ChooseLibrary);
        link.Anchor = AnchorStyles.Left | AnchorStyles.Bottom;
        identity = Ui.Label(sidebar, "GitHub 未连接", 24, sidebar.Height - 65, 135, 40, 9);
        identity.ForeColor = Ui.Muted; identity.Anchor = AnchorStyles.Left | AnchorStyles.Bottom;
        logout = Ui.Btn(sidebar, "退出", "", 146, sidebar.Height - 65, 62, async () => await Logout());
        logout.Anchor = AnchorStyles.Left | AnchorStyles.Bottom; logout.Visible = false;
        title = Ui.Label(content, "", 28, 20, 330, 48, 21, true);
        sub = Ui.Label(content, "", 31, 70, content.Width - 560, 29, 9);
        sub.Anchor = AnchorStyles.Left | AnchorStyles.Right | AnchorStyles.Top; sub.ForeColor = Ui.Muted;
        int right = content.Width - 25;
        search = new() { PlaceholderText = RuntimeAssets.ClipAvailable ? "搜文字或画面" : "搜文件名或文字", PrefixSvg = "SearchOutlined", Bounds = new(right - 456, 25, 243, 42), Anchor = AnchorStyles.Top | AnchorStyles.Right };
        content.Controls.Add(search); search.TextChanged += (_, _) => Filter();
        refresh = Ui.Btn(content, "", "ReloadOutlined", right - 207, 26, 44, RefreshSource);
        refresh.Anchor = AnchorStyles.Top | AnchorStyles.Right;
        import = Ui.Btn(content, "导入文件", "PlusOutlined", right - 157, 26, 157, Import, true); import.Anchor = AnchorStyles.Top | AnchorStyles.Right;
        AddZoomControls(right);
        AddMediaFilter(right);
        status = Ui.Label(content, "", 31, content.Height - 43, content.Width - 211, 36, 9);
        status.Anchor = AnchorStyles.Bottom | AnchorStyles.Right | AnchorStyles.Left; status.ForeColor = Ui.Muted;
        var browse = Ui.Btn(content, "打开文件夹", "FolderOpenOutlined", right - 140, content.Height - 46, 140, () => { if (source == 1) ChooseLibrary(); else if (source >= 2) DriveFooter(); else PickFolder(0); });
        browse.Anchor = AnchorStyles.Bottom | AnchorStyles.Right;
        navFooter = browse;
        clearDrive = Ui.Btn(content, "清除缓存", "DeleteOutlined", right - 282, content.Height - 46, 137, ConfirmClearDrive);
        clearDrive.Anchor = AnchorStyles.Bottom | AnchorStyles.Right;
        privateSpace = Ui.Btn(content, "隐私空间", "LockOutlined", right - 424, content.Height - 46, 137, OpenPrivateSpace);
        privateSpace.Anchor = AnchorStyles.Bottom | AnchorStyles.Right;
        wall.Bounds = new(30, 116, content.Width - 42, content.Height - 169);
        wall.Anchor = AnchorStyles.Left | AnchorStyles.Top | AnchorStyles.Right | AnchorStyles.Bottom;
        content.Controls.Add(wall);
        wall.LoadBytes = (p, ct) => Bytes(p, true, ct);
        wall.Open = OpenMedia;
        SetupBatch(right);
        SetupDiskScan(right);
        SetupFolderTree();
        wall.EmptyAction = () => { if (search.Text.Length > 0) search.Text = ""; else if (gallery.Folder != null) CloseFolders(true); else if (source >= 2 && drives[source] != null) { if (scans[source] == null) DriveAction(); } else Import(); };
        AllowDrop = true;
        DragEnter += (_, e) => e.Effect = !busy && (source == 0 || source == 1 && library?.Private == true) && e.Data?.GetDataPresent(DataFormats.FileDrop) == true ? DragDropEffects.Copy : DragDropEffects.None;
        DragDrop += (_, e) => { if (e.Data?.GetData(DataFormats.FileDrop) is string[] paths && source < 2) ImportPaths(paths); };
        FormClosed += (_, _) => { cloudLife.Cancel(); lifetime.Cancel(); cloud?.Dispose(); foreach (var drive in drives) drive?.Dispose(); };
        gallery.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(GalleryViewModel.Results)) wall.Reset(gallery.Results);
        };
        SetupSearch(sessionDirectory);
        autoIndex = new(indexPath, recognition, inference, lifetime.Token, () => Volatile.Read(ref indexing) != null);
        autoIndex.Updated += IndexUpdated;
        recycle = new(gallery, drives, indexPath);
        SetupRecycle();
        SetupSidebar();
        githubSession = new(sessionDirectory);
        previews = new(sessionDirectory);
        Disposed += (_, _) => previews.Dispose();
        Switch(0);
        if (CloudLocked) { cloudLife.Cancel(); identity.Text = "云端已锁定"; return; }
        if (githubSession.Exists || Providers.Any(n =>
            File.Exists(Marker(n)) || File.Exists(Path.Combine(sessionDirectory, ProviderFor(n).ToString().ToLowerInvariant() + ".dat"))))
        {
            sidebar.Enabled = content.Enabled = false;
            Load += (_, _) => Ready = RestoreAccounts();
        }
    }
    internal async void StartUpdateChecks()
    {
        var ct = lifetime.Token;
        try
        {
            await Task.Delay(5000, ct);
            while (!ct.IsCancellationRequested)
            {
                try
                {
                    if (Releases.Automatic)
                    {
                        var sourceAtStart = Releases.Read();
                        using var task = Work.Start("检查更新");
                        var latest = await Task.Run(() => Releases.Latest(ct), ct);
                        if (!ct.IsCancellationRequested && Releases.Automatic && sourceAtStart == Releases.Read())
                            Releases.Remember(latest);
                    }
                }
                catch (Exception) { /* Offline startup is normal. Manual checks show errors. */ }
                await Task.Delay(TimeSpan.FromDays(1), ct);
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
    }

    internal Task Ready { get; private set; } = Task.CompletedTask;

    async Task RestoreAccounts(bool openWall = true)
    {
        var ct = cloudLife.Token;
        using var task = Work.Start("恢复登录");
        try
        {
            await RestoreGitHub(ct);
            if (!ct.IsCancellationRequested) await RestoreDrives(ct);
            if (!ct.IsCancellationRequested) ScheduleCachedWalls(openWall);
        }
        finally { if (!IsDisposed) sidebar.Enabled = content.Enabled = true; }
    }
    void PaintNavigation(int n)
    {
        for (int i = 0; i < nav.Count; i++)
        {
            nav[i].DefaultBack = i == n ? Ui.Selected : Ui.Sidebar;
            nav[i].ForeColor = i is 2 or 3 && expired[i] ? Ui.Danger : i == n ? Ui.Blue : Ui.Ink;
        }
    }

    protected override void OnAppearanceChanged()
    {
        sidebar.Back = sidebar.BackColor = Ui.Sidebar;
        PaintNavigation(source);
        PaintFilter();
        folderToggle.DefaultBack = treeOpen ? Ui.Selected : Ui.Pill;
        wall.Arrange();
    }

    protected override void OnLoad(EventArgs e)
    {
        base.OnLoad(e);
        Microsoft.Win32.SystemEvents.UserPreferenceChanged += WindowsPreferenceChanged;
        Disposed += (_, _) => Microsoft.Win32.SystemEvents.UserPreferenceChanged -= WindowsPreferenceChanged;
    }

    void WindowsPreferenceChanged(object sender, Microsoft.Win32.UserPreferenceChangedEventArgs e)
    {
        if (IsDisposed || !IsHandleCreated) return;
        try { BeginInvoke(() => { if (!IsDisposed) Appearance.SystemChanged(); }); }
        catch (InvalidOperationException) { }
    }

    readonly AntdUI.Button navFooter;
    Task<byte[]> Bytes(Photo p, bool thumb, CancellationToken ct)
    {
        if (CloudLocked && (p.Blob != null || p.Origin != 0)) throw new OperationCanceledException();
        if (source >= 2)
        {
            var drive = drives[p.Origin]!;
            return Task.Run(() => drive.Read(p, thumb, ct), ct);
        }
        if (p.IsVideo && thumb)
        {
            if (p.Blob == null) return Task.Run(() => VideoCover.Read(p.Path) ?? throw new IOException(), ct);
            var github = cloud!; var target = library!;
            return Task.Run(() => github.VideoThumbnail(target, p, ct), ct);
        }
        if (p.Blob != null)
        {
            var client = cloud!; var repo = library!;
            return Task.Run(() => client.Read(repo, thumb ? p.Thumb ?? p.Blob : p.Blob, ct), ct);
        }
        if (p.Size > 100 * 1024 * 1024) throw new Exception("文件超过本地预览上限 100 MiB。");
        return Task.Run(() => File.ReadAllBytesAsync(p.Path, ct), ct);
    }

    void Switch(int n)
    {
        if (CloudLocked && n != 0) return;
        if (source != n) wall.Reset([]);
        CloseFolders(false);
        indexing?.Cancel();
        searching?.Cancel();
        featureCache = new();
        indexNote.Text = SearchHint;
        if (gallery.Source == AllDrives) catalogs[AllDrives] = [];
        gallery.Source = n;
        wall.ShowSource = n == AllDrives;
        EndSelection();
        batch.Visible = true;
        ShowIndexMode();
        clearDrive.Visible = false;
        privateSpace.Visible = false;
        scanDisk.Visible = localFilter.Visible = n == 0;
        sub.Width = content.Width - (n == 0 ? 650 : 560);
        status.Width = content.Width - (n == 0 ? 345 : 211);


        PaintNavigation(n);
        title.Text = sources[n]; search.Text = "";
        if (n >= 2)
        {
            DriveControls();
            Filter(); return;
        }
        navFooter.Visible = true; import.IconSvg = "PlusOutlined"; navFooter.IconSvg = "FolderOpenOutlined";
        import.Text = n switch { 0 => "导入文件", 1 when library == null => "连接 GitHub", _ => "上传文件" };
        import.Enabled = true;
        if (n == 1 && library?.Private == false)
        {
            import.Text = "下载原件";
            import.IconSvg = "DownloadOutlined";
        }
        if (n == 1 && library != null)
        {
            clearDrive.Visible = clearDrive.Enabled = true;
            status.Width = content.Width - 345;
        }
        navFooter.Text = n == 1 ? "切换仓库" : "打开文件夹";
        status.Text = n switch { 0 => "双击预览   ·   可拖入照片、视频或文件夹", 1 when cloud?.Anonymous == true => cloud.GuestStatus, 1 when library?.Private == false => "公开只读   ·   双击预览并下载", _ => "仅手动上传选中的文件   ·   双击预览并下载" };
        Filter();
    }
    async void Filter()
    {
        searching?.Cancel();

        var q = search.Text.Trim();
        try { if (!await gallery.FilterAsync(q, Work, lifetime.Token) || IsDisposed) return; }
        catch (OperationCanceledException) { return; }
        sub.Text = $"{visible.Count:N0} 项    " + (source == 1 ? library?.Name + (library == null ? "" : library.Private ? "  ·  私有" : "  ·  公开只读") : folders[source]);
        wall.EmptyText = q != "" ? "没有匹配的项目" : source switch { 0 => "添加照片或视频", 1 when library == null => "连接 GitHub 图库", _ => "仓库中暂无支持的文件" };
        wall.EmptyHint = q != "" ? "请检查筛选条件或换个关键词" : source switch { 0 => "点击选择媒体文件，或将文件夹拖到这里", 1 when library == null => "粘贴公开仓库地址即可浏览，私有仓库请登录", _ => "支持照片和视频" };
        if (source >= 2) UpdateDriveCaption();
        if (filter != MediaKind.None && catalogs[source].Count > 0 && q == "")
        {
            wall.EmptyText = filter == MediaKind.Video ? "暂无视频" : "暂无照片";
            wall.EmptyHint = "切换到“全部”查看其他内容";
        }
        if (source == 0 && q == "" && catalogs[0].Count > 0 && (Options.HideSmall || Options.HideVideoTypes || Options.HideUnreadable))
        {
            if (filter == MediaKind.None && visible.Count < catalogs[0].Count)
                sub.Text = $"{visible.Count:N0} 项   ·   已隐藏 {catalogs[0].Count - visible.Count:N0} 项";
            wall.EmptyText = "没有符合筛选条件的项目";
            wall.EmptyHint = "点击上方「筛选」调整显示条件，或切换到「全部」";
        }
        if (gallery.Folder != null && visible.Count == 0 && q == "")
        {
            wall.EmptyText = "此目录下没有符合筛选条件的文件";
            wall.EmptyHint = "选择其他目录或切换到“全部”";
        }
        RefreshFolders();
        SearchContent();
    }
    internal async void Navigate(int n)
    {
        if (managingSession || n != 0 && !await EnsureCloudAccess()) return;
        Switch(n);
        if (n == 1 && library == null) ChooseLibrary();
        else if (n == 1 && githubPending) RefreshSource();
    }
    void RefreshSource()
    {

        if (source >= 2)
        {
            if (binBusy || busy) return;
            if (source == AllDrives) { RefreshAll(); return; }
            if (scans[source] != null || restoring[source]) return;
            if (ranges[source].Count == 0) DriveAction();
            else _ = RefreshDriveAsync();
            return;
        }
        if (busy || source == 0 && diskJob != null) return;
        if (source == 1)
        {
            if (cloud == null || library == null) { ChooseLibrary(); return; }
            var client = cloud;
            var repo = library;
            var ct = cloudLife.Token;
            Run(async progress =>
            {
                var photos = await Task.Run(() => client.Scan(repo, ct), ct);
                ct.ThrowIfCancellationRequested();
                catalogs[1] = photos;
                githubPending = false;
                if (source == 1) Filter();
                return client.Anonymous ? client.GuestStatus : $"已刷新   ·   {DateTime.Now:HH:mm}   ·   双击可预览或另存";
            });
        }
        else if (folders[source] is string folder) ReadFolder(source, folder);
        else if (source == 0 && catalogs[0].Count > 0) ImportPaths(catalogs[0].Select(p => p.Path).ToArray(), true);
        else PickFolder(source);
    }
    void Import()
    {
        if (busy || source == 0 && diskJob != null) return;

        if (source >= 2) { DriveAction(); return; }
        if (source == 1 && library == null) { ChooseLibrary(); return; }
        if (source == 1 && library?.Private != true) { BeginSelection(); return; }
        using var picker = new OpenFileDialog { Filter = Images.Filter, Multiselect = true };
        if (picker.ShowDialog(this) == DialogResult.OK) ImportPaths(picker.FileNames);
    }
    void PickFolder(int index)
    {
        if (busy || diskJob != null) return;
        using var picker = new FolderBrowserDialog { Description = "选择要浏览的媒体目录（包括子目录）", UseDescriptionForTitle = true };
        if (picker.ShowDialog(this) == DialogResult.OK) ReadFolder(index, picker.SelectedPath);
    }
    static IEnumerable<string> Paths(string folder) => Directory.EnumerateFiles(folder, "*", new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = FileAttributes.ReparsePoint | FileAttributes.System }).Where(Photo.Supported);
    void ReadFolder(int n, string path) => Run(async progress =>
    {
        catalogs[n] = await Task.Run(() => GalleryViewModel.Import(Paths(path), progress.Report, lifetime.Token));
        RequestChecks();
        folders[n] = path;
        if (!IsDisposed && source == n) Filter();
        return $"已加载 {catalogs[n].Count:N0} 项";
    });
    internal void ImportPaths(string[] paths, bool replace = false)
    {
        if (busy || source == 0 && diskJob != null) return;
        if (source == 0) Run(async progress =>
        {
            var list = await Task.Run(() => GalleryViewModel.Import(paths.SelectMany(p => Directory.Exists(p) ? Paths(p) : new[] { p }.Where(Photo.Supported)), progress.Report, lifetime.Token));
            catalogs[0] = replace ? list : await Task.Run(() => catalogs[0].Concat(list).DistinctBy(p => p.Path, StringComparer.OrdinalIgnoreCase).ToList());
            RequestChecks();
            folders[0] = null; if (!IsDisposed && source == 0) Filter(); return "本地浏览   ·   文件保留在原位置";
        });
        else if (source == 1 && library?.Private == true)
        {
            var files = paths.Where(p => Photo.Supported(p)).ToArray();
            if (files.Length == 0) { status.Text = "请选择照片或视频。"; return; }
            if (Ui.Prompt(this, $"将 {files.Length} 个文件和缩略图上传至私有仓库 {library.Name}？\n文件可能包含 GPS 信息。Git 历史会保留已提交的文件。", "确认上传", MessageBoxButtons.OKCancel) != DialogResult.OK) return;
            Run(async progress =>
            {
                var ct = cloudLife.Token;
                var client = cloud!;
                var repo = library;
                var current = catalogs[1];
                int count = await Task.Run(() => client.Upload(repo, files, current, progress.Report, ct), ct);
                var photos = await Task.Run(() => client.Scan(repo, ct), ct);
                ct.ThrowIfCancellationRequested();
                catalogs[1] = photos;
                if (source == 1) Filter();
                return $"已上传 {count} 项，跳过重复 {files.Length - count} 项";
            }, "上传 GitHub");
        }
    }
    async void Run(Func<WorkBoard.Job, Task<string>> job, string? label = null)
    {
        if (busy) return;
        int n = source;
        var ct = n == 0 ? lifetime.Token : cloudLife.Token;
        updating[n] = true;
        using var operation = Work.Start(label ?? (source == 1 ? "读取 GitHub 图库" : "加载本地媒体"));
        try { var message = await job(operation); if (!IsDisposed && source == n) status.Text = message; }
        catch (Exception) when (ct.IsCancellationRequested) { }
        catch (Exception ex) { if (!IsDisposed) { status.Text = ex.Message; Ui.Prompt(this, ex.Message, "操作未完成"); } }
        finally { updating[n] = false; }
    }
}
