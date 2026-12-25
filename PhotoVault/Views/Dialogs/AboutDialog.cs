namespace PhotoVault;

sealed class AboutDialog : AppWindow
{
    readonly CancellationTokenSource life = new();

    public AboutDialog(GitHubReleases releases)
    {
        Text = "关于光屿相册"; Font = Ui.Font();
        MaximizeBox = MinimizeBox = false;
        StartPosition = FormStartPosition.CenterParent;
        SetContentSize(560, 510);
        var logo = Ui.Brand();
        logo.Bounds = new(28, 24, 75, 75);
        Controls.Add(logo);
        string edition = RuntimeAssets.IsLite ? "精简免安装版" : AppUpdate.Installed ? "安装版" : "免安装版";
        Ui.Label(this, "光屿相册", 120, 22, 390, 43, 19, true);
        Ui.Label(this, $"v{GitHubReleases.Current}   ·   Windows x64   ·   {edition}", 122, 65, 405, 32, 10).ForeColor = Ui.Muted;
        Ui.Label(this, !RuntimeAssets.ClipAvailable ? "支持照片、视频和图片文字搜索。将配套的 model_quantized.onnx 放入程序旁的 Models 文件夹，重启后可搜索画面。" :
            "浏览本地照片和网盘视频，按画面或图中文字搜索，也可以把相机里的照片备份到自己的 GitHub 私有仓库。",
            29, 110, 501, 68, 10);
        Ui.Label(this, "GitHub 更新源", 29, 191, 270, 33, 11, true);
        var repo = new AntdUI.Input { PlaceholderText = GitHubReleases.DefaultRepo, Bounds = new(24, 232, 410, 45), Radius = 9 };
        var auto = new AntdUI.Checkbox { Text = "自动检查更新", Checked = releases.Automatic, Bounds = new(357, 189, 175, 36) };
        Controls.AddRange([repo, auto]);
        Ui.Label(this, "启动后和每 24 小时检查正式版。下载前会征求确认。", 29, 282, 505, 33, 9).ForeColor = Ui.Muted;
        var note = Ui.Label(this, "", 29, 327, 505, 72, 10);
        var page = Ui.Btn(this, "发布页", "ExportOutlined", 22, 437, 115, () => { });
        var save = Ui.Btn(this, "保存", "", 436, 234, 99, () => { });
        var check = Ui.Btn(this, "检查更新", "ReloadOutlined", 374, 437, 162, () => { }, true);
        var update = Ui.Btn(this, "下载更新", "DownloadOutlined", 192, 437, 175, () => { }, true);
        var cancel = Ui.Btn(this, "取消下载", "", 374, 437, 162, () => { });
        CancellationTokenSource? download = null;
        GitHubReleases.Release? offered = null;
        string url = "";
        void ShowRelease(GitHubReleases.Release? release)
        {
            offered = release;
            url = release?.Page ?? "";
            page.Visible = url != "";
            bool newer = release != null && release.Version > GitHubReleases.Current;
            update.Visible = newer && release!.Asset != null;
            check.Type = newer && release!.Asset != null ? AntdUI.TTypeMini.Default : AntdUI.TTypeMini.Primary;
            note.Text = release == null ? "留空并保存可恢复默认仓库。检查更新不使用图库令牌。" :
                !newer ? $"当前已是最新版本。GitHub 正式版为 v{release.Version}。" :
                release.Asset is { } asset ? $"发现新版本 v{release.Version}   ·   {edition}   ·   {Math.Ceiling(asset.Size / 1048576d):N0} MB" :
                $"发现新版本 v{release.Version}，请在发布页查看可用的安装包。";
        }
        void Busy(bool busy)
        {
            auto.Enabled = repo.Enabled = save.Enabled = check.Enabled = page.Enabled = update.Enabled = !busy;
            cancel.Visible = download != null;
            check.Visible = download == null;
        }
        cancel.Visible = false;
        ShowRelease(releases.Available);
        try { repo.Text = releases.Read(); }
        catch { note.Text = "无法读取更新源，请重新设置。"; }
        repo.TextChanged += (_, _) => ShowRelease(null);
        page.Click += (_, _) => { if (url != "") Ui.Browser(url); };
        auto.CheckedChanged += async (_, _) =>
        {
            bool value = auto.Checked;
            if (value == releases.Automatic) return;
            Busy(true);
            try { await Task.Run(() => releases.SetAutomatic(value)); }
            catch { if (!IsDisposed) { auto.Checked = releases.Automatic; note.Text = "无法保存自动检查设置。"; } }
            finally { if (!IsDisposed) Busy(false); }
        };

        async Task Check(bool query)
        {
            Busy(true);
            using var task = Work.Start(query ? "检查更新" : "保存更新源");
            string value = repo.Text ?? "";
            ShowRelease(null);
            try
            {
                string saved = await Task.Run(() => releases.Save(value));
                if (life.IsCancellationRequested) return;
                repo.Text = saved;
                releases.Remember(null);
                if (!query) { note.Text = "更新源已保存。"; return; }
                note.Text = "正在检查 GitHub 正式版…";
                var release = await Task.Run(() => releases.Latest(life.Token));
                if (life.IsCancellationRequested) return;
                releases.Remember(release);
                ShowRelease(release);
            }
            catch (Exception ex)
            {
                if (!IsDisposed) note.Text = ex is FormatException or InvalidOperationException ? ex.Message :
                    ex is OperationCanceledException ? "检查超时，请稍后重试。" : "无法检查更新，请检查网络和更新源。";
            }
            finally { if (!IsDisposed) Busy(false); }
        }
        save.Click += async (_, _) => await Check(false);
        check.Click += async (_, _) => await Check(true);
        cancel.Click += (_, _) => { download?.Cancel(); cancel.Enabled = false; };
        FormClosing += (_, e) =>
        {
            if (download == null) return;
            download.Cancel();
            e.Cancel = true;
        };
        FormClosed += (_, _) => life.Cancel();
        update.Click += async (_, _) =>
        {
            if (offered is not { Asset: { } asset } release || download != null) return;
            string action = asset.Installed ? "退出相册并打开安装向导" : "替换当前程序并重启相册";
            if (Ui.Prompt(this, $"下载 v{release.Version} {edition}？校验通过后会{action}。请先完成扫描、上传和下载。", "确认更新",
                MessageBoxButtons.OKCancel, MessageBoxIcon.Question) != DialogResult.OK) return;
            using var job = Work.Start("下载更新");
            using var stop = download = new();
            cancel.Enabled = true;
            Busy(true);
            note.Text = "正在下载并校验更新包…";
            bool restart = false;
            try
            {
                await Task.Run(() => AppUpdate.Prepare(release, p => job.Report($"{p}%"), stop.Token));
                restart = true;
            }
            catch (OperationCanceledException) { note.Text = stop.IsCancellationRequested ? "已取消更新。" : "下载超时，请稍后重试。"; }
            catch (Exception ex) { note.Text = ex is InvalidDataException or InvalidOperationException ? ex.Message :
                "更新失败，请检查网络、剩余空间和目录写入权限，或从发布页手动下载。"; }
            finally { download = null; Busy(false); }
            if (restart) DialogResult = DialogResult.OK;
        };
    }
}
