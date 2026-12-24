namespace PhotoVault;

sealed partial class MainWindow
{
    static readonly int[] Providers = [2, 3];

    void AllDriveControls()
    {
        bool active = Providers.Any(n => scans[n] != null);
        bool loading = Providers.Any(n => restoring[n]);
        clearDrive.Visible = navFooter.Visible = false;
        import.Enabled = !loading;
        import.Text = active ? "取消扫描" : "选择网盘";
        import.IconSvg = active ? "StopOutlined" : "CloudOutlined";
        status.Width = content.Width - 68;
        status.Text = loading ? "正在加载缓存…" : active ? "正在刷新网盘…" :
            $"百度 {catalogs[2].Count:N0} 项   ·   夸克 {catalogs[3].Count:N0} 项   ·   右键可删除";
        sub.Text = $"{visible.Count:N0} 项   ·   全部网盘";
        if (search.Text.Trim().Length == 0 && visible.Count == 0)
        {
            wall.EmptyText = loading ? "正在加载…" : filter == MediaKind.Video ? "暂无视频" : "暂无媒体";
            wall.EmptyHint = "在百度或夸克中选择扫描范围，内容会自动汇总";
        }
    }

    void ChooseDrive()
    {
        if (binBusy || busy || Providers.Any(n => scans[n] != null))
        {
            foreach (int n in Providers) scans[n]?.Cancel();
            return;
        }
        var menu = new Ui.Popup();
        foreach (int n in Providers)
            menu.Add(sources[n] + (drives[n] == null ? " · 扫码登录" : " · 选择扫描"), () =>
            {
                if (CloudLocked || source != AllDrives) return;
                Switch(n);
                DriveAction();
            });
        
        menu.Show(import, new Point(0, import.Height));
    }

    async void RefreshAll()
    {
        if (Providers.Any(n => scans[n] != null || restoring[n])) return;
        var available = Providers.Where(n => drives[n] != null && ranges[n].Count != 0).ToArray();
        if (available.Length == 0) { ChooseDrive(); return; }
        await Task.WhenAll(available.Select(n => SyncDrive(ranges[n].ToArray(), false, n)));
        if (IsDisposed || source != AllDrives) return;
        Filter();
        status.Text = string.Join("   /   ", available.Select(n => sources[n] + " " + notes[n]));
    }
}
