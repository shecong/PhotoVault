namespace PhotoVault;

abstract class AppWindow : AntdUI.BorderlessForm
{
    const int BarHeight = 42;
    readonly AntdUI.PageHeader header = new()
    {
        Dock = DockStyle.Top, Height = BarHeight, ShowButton = true, DragMove = true,
        ShowIcon = true, UseTitleFont = false, UseTextBold = false, UseSystemStyleColor = false,
        DividerShow = true, DividerThickness = 1, Font = Ui.Font(9)
    };
    protected bool TitleBarVisible { get => header.Visible; set => header.Visible = value; }
    bool attached;
    internal WorkBoard Work { get; } = new();

    void SetupTasks()
    {
        AntdUI.Button? picker = null;
        if (this is MainWindow)
        {
            picker = Ui.Btn(header, "", "SyncOutlined", 119, 2, 200, () =>
            {
                var menu = new Ui.Popup();
                foreach (var job in Work.Jobs)
                    menu.Add((Work.Current == job ? "✓  " : "    ") + job.Caption, () => Work.Select(job));
                if (Work.Current != null) menu.Show(picker!, new(0, 38));
            });
            picker.AccessibleName = "任务进度，点击切换";
            picker.Height = 38;
            picker.Font = Ui.Font(9);
            picker.Visible = false;
            void Fit() => picker.Width = Math.Clamp(header.Width - 740, 100, 500);
            header.Resize += (_, _) => Fit();
            Fit();
        }
        var timer = new System.Windows.Forms.Timer { Interval = 180 };
        timer.Tick += (_, _) =>
        {
            var current = Work.Current;
            string title = current == null ? Text : picker == null ? Text + "  ·  " + current.Caption : "光屿相册";
            if (header.Text != title) header.Text = title;
            if (picker == null) return;
            picker.Visible = current != null;
            if (current == null) return;
            var caption = current.Caption;
            var count = Work.Jobs.Count;
            var prefix = count > 1 ? $"{count} 项 ▾  " : "";
            int limit = Math.Max(4, (picker.Width - 49) / 13 - prefix.Length);
            var label = prefix + (caption.Length > limit ? caption[..limit] + "…" : caption);
            if (picker.Text != label) picker.Text = label;
        };
        Disposed += (_, _) => timer.Dispose();
        timer.Start();
    }

    protected AppWindow()
    {
        AutoHandDpi = false;
        Radius = 10;
        Shadow = 0;
        Icon = Ui.LoadIcon(32);
    }

    protected void SetContentSize(int width, int height)
    {
        ClientSize = new(width, height + BarHeight);
    }

    protected override void OnLoad(EventArgs e)
    {
        if (!attached)
        {
            attached = true;
            Resizable = MaximizeBox;
            header.MaximizeBox = MaximizeBox;
            header.MinimizeBox = MinimizeBox;
            header.EnableDoubleClickMaximize = MaximizeBox;
            header.Text = Text;
            TextChanged += (_, _) => header.Text = Text;
            SuspendLayout();
            foreach (Control child in Controls)
                if (child.Dock == DockStyle.None) child.Top += BarHeight;
            Controls.Add(header);
            header.SendToBack();
            ResumeLayout(true);
            if (this is MainWindow) AddThemeSelector();
            SetupTasks();
            Appearance.Changed += ApplyAppearance;
        }
        base.OnLoad(e);
        ApplyAppearance();
    }

    AntdUI.Select? selector;
    bool updating;
    void AddThemeSelector()
    {
        selector = new AntdUI.Select
        {
            AccessibleName = "外观模式", List = true, Font = Ui.Font(9), Radius = 8, WheelModifyEnabled = false,
            Bounds = new(header.Width - 323, 2, 149, 38), Anchor = AnchorStyles.Top | AnchorStyles.Right
        };
        selector.Items.Add("跟随系统");
        selector.Items.Add("浅色模式");
        selector.Items.Add("深色模式");
        header.Controls.Add(selector);
        ((MainWindow)this).AddSettings(header);
        var about = Ui.Btn(header, "关于", "InfoCircleOutlined", header.Width - 422, 2, 96, () =>
        {
            using var dialog = new AboutDialog(((MainWindow)this).Releases);
            if (dialog.ShowDialog(this) == DialogResult.OK) Close();
        });
        var releases = ((MainWindow)this).Releases;
        releases.Changed += () =>
        {
            if (about.IsDisposed) return;
            about.Text = releases.Available != null ? "有新版" : "关于";
            about.IconSvg = releases.Available != null ? "CloudDownloadOutlined" : "InfoCircleOutlined";
        };
        about.Height = 38;
        about.Anchor = AnchorStyles.Top | AnchorStyles.Right;
        selector.SelectedIndexChanged += (_, _) =>
        {
            if (updating || selector.SelectedIndex < 0 || selector.SelectedIndex == (int)Appearance.Preference) return;
            try { Appearance.Save((AppearanceMode)selector.SelectedIndex); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                ApplyAppearance();
                Ui.Prompt(this, "无法保存外观设置，请检查本地目录的写入权限。");
            }
        };
    }

    void ApplyAppearance()
    {
        if (IsDisposed || Disposing) return;
        Mode = Appearance.IsDark ? AntdUI.TAMode.Dark : AntdUI.TAMode.Light;
        BackColor = header.BackColor = Ui.Surface;
        ForeColor = header.ForeColor = Ui.Ink;
        header.DividerColor = Ui.Line;
        if (selector != null)
        {
            updating = true;
            try
            {
                if (selector.SelectedIndex != (int)Appearance.Preference) selector.SelectedIndex = (int)Appearance.Preference;
                selector.PrefixSvg = Appearance.Preference switch
                {
                    AppearanceMode.Light => "SunOutlined", AppearanceMode.Dark => "MoonOutlined", _ => "DesktopOutlined"
                };
            }
            finally { updating = false; }
        }
        PaintChildren(this);
        OnAppearanceChanged();
        Invalidate(true);
    }

    static void PaintChildren(Control parent)
    {
        foreach (Control c in parent.Controls)
        {
            switch (c)
            {
                case AntdUI.Label label: label.ForeColor = Ui.Refresh(label.ForeColor); break;
                case AntdUI.Button button: button.ForeColor = Ui.Refresh(button.ForeColor); break;
                case AntdUI.Panel panel:
                    panel.Back = panel.BackColor = Ui.Surface;
                    break;
                case Wall wall: wall.BackColor = Ui.Surface; break;
                case AntdUI.Table table:
                    table.Back = Ui.Surface;
                    table.ColumnBack = Ui.Pill;
                    table.ColumnFore = table.ForeColor = Ui.Ink;
                    table.BorderColor = Ui.Line;
                    break;
                case AntdUI.Tree tree:
                    tree.BackColor = Ui.Surface;
                    tree.ForeColor = Ui.Ink;
                    tree.ForeActive = Ui.Blue;
                    tree.BackActive = Ui.Selected;
                    RecolorNodes(tree.Items);
                    break;
                case AntdUI.Slider slider:
                    slider.Fill = Ui.Blue;
                    slider.TrackColor = Ui.Line;
                    break;
                case AntdUI.Progress bar: bar.Fill = Ui.Blue; bar.Back = Ui.Line; break;
            }
            if (c.HasChildren) PaintChildren(c);
        }
    }

    static void RecolorNodes(AntdUI.TreeItemCollection nodes)
    {
        foreach (var item in nodes)
        {
            item.Fore = Ui.Refresh(item.Fore);
            if (item.CanExpand) RecolorNodes(item.Sub);
        }
    }

    protected virtual void OnAppearanceChanged() { }

    protected override void Dispose(bool disposing)
    {
        if (disposing) Appearance.Changed -= ApplyAppearance;
        base.Dispose(disposing);
    }
}
