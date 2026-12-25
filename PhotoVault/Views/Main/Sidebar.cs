namespace PhotoVault;

sealed partial class MainWindow
{
    readonly Dictionary<AntdUI.Button, (int Left, int Width, string? Icon, string Text)> sideButtons = [];
    AntdUI.Button compactToggle = null!, indexMore = null!, recycleButton = null!;
    bool compactSidebar;
    internal int SidebarWidth => sidebar.Width;

    void SetupSidebar()
    {
        foreach (var b in sidebar.Controls.OfType<AntdUI.Button>())
            sideButtons[b] = (b.Left, b.Width, b.IconSvg, b.Text ?? "");
        compactToggle = Ui.Btn(sidebar, "", "MenuFoldOutlined", 171, 22, 39, async () => await ToggleSidebar());
        compactToggle.Font = Ui.Font(11);
        compactToggle.BringToFront();
        ApplySidebar(Options.CompactSidebar);
    }

    void SideText(AntdUI.Button button, string text)
    {
        if (sideButtons.TryGetValue(button, out var original))
            sideButtons[button] = (original.Left, original.Width, original.Icon, text);
        button.AccessibleName = text;
        button.Text = compactSidebar ? "" : text;
        folderTip.SetToolTip(button, compactSidebar ? text : null);
    }

    internal async Task ToggleSidebar()
    {
        compactToggle.Enabled = false;
        var previous = Options;
        Options = Options with { CompactSidebar = !compactSidebar };
        ApplySidebar(Options.CompactSidebar);
        try
        {
            var settings = Options;
            await Task.Run(() => settings.Save(settingsDirectory));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            if (!IsDisposed)
            {
                Options = previous;
                ApplySidebar(previous.CompactSidebar);
                status.Text = "导航栏宽度未能保存，请检查目录权限。";
            }
        }
        finally { if (!IsDisposed) compactToggle.Enabled = true; }
    }

    void ApplySidebar(bool compact)
    {
        compactSidebar = compact;
        SuspendLayout();
        sidebar.SuspendLayout();
        try
        {
            sidebar.Width = compact ? 68 : 216;
            var brand = sidebar.Controls.OfType<AntdUI.Avatar>().Single();
            brand.Left = compact ? 15 : 19;
            compactToggle.Location = compact ? new(14, 70) : new(171, 22);
            compactToggle.IconSvg = compact ? "MenuUnfoldOutlined" : "MenuFoldOutlined";
            compactToggle.AccessibleName = compact ? "展开导航栏" : "收起导航栏";
            folderTip.SetToolTip(compactToggle, compactToggle.AccessibleName);
            foreach (var label in sidebar.Controls.OfType<AntdUI.Label>()) label.Visible = !compact;
            foreach (var (button, normal) in sideButtons)
            {
                button.Left = compact ? 11 : normal.Left;
                button.Width = compact ? 46 : normal.Width;
                button.Text = compact ? "" : normal.Text;
                button.IconSvg = compact && button == indexMore ? "MoreOutlined" :
                    compact && button == logout ? "LogoutOutlined" : normal.Icon;
                string tip = button == indexMore ? "智能索引选项" : normal.Text;
                button.AccessibleName = tip;
                folderTip.SetToolTip(button, compact ? tip : null);
                button.Padding = !compact && nav.Contains(button) ? new Padding(12, 0, 0, 0) : Padding.Empty;
                button.TextAlign = !compact && nav.Contains(button) ? ContentAlignment.MiddleLeft : ContentAlignment.MiddleCenter;
            }
            int[] top = compact ? [115, 159, 259, 303, 215] : [128, 175, 298, 345, 251];
            for (int n = 0; n < nav.Count; n++) nav[n].Top = top[n];
            indexButton.Top = compact ? 357 : 401;
            indexMore.Top = compact ? 400 : 401;
            semantic.Bounds = compact ? new(21, 442, 31, 29) : new(25, 444, 156, 29);
            semantic.AccessibleName = RuntimeAssets.ClipAvailable ? "同时搜索画面" : "未加载画面模型";
            semantic.Text = compact ? "" : semantic.AccessibleName;
            folderTip.SetToolTip(semantic, compact ? semantic.AccessibleName : null);
            PositionRecycle();
        }
        finally
        {
            sidebar.ResumeLayout();
            ResumeLayout(true);
        }
        LayoutFolders();
    }

    void PositionRecycle()
    {
        recycleButton.Top = Math.Min(compactSidebar ? 477 : 512, sidebar.Height - 204);
        indexNote.Visible = !compactSidebar && recycleButton.Top >= indexNote.Bottom;
    }
}
