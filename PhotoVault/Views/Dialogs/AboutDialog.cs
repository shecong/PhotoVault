namespace PhotoVault;

sealed class AboutDialog : AppWindow
{
    readonly CancellationTokenSource life = new();

    public AboutDialog(GitHubReleases releases)
    {
        Text = "关于光屿相册"; Font = Ui.Font();
        MaximizeBox = MinimizeBox = false;
        StartPosition = FormStartPosition.CenterParent;
        SetContentSize(550, 443);
        var logo = Ui.Brand();
        logo.Bounds = new(30, 29, 75, 75);
        Controls.Add(logo);
        Ui.Label(this, "光屿相册", 124, 25, 370, 44, 19, true);
        Ui.Label(this, $"PhotoVault   ·   v{GitHubReleases.Current}   ·   Windows x64", 126, 68, 390, 32, 10).ForeColor = Ui.Muted;
        Ui.Label(this, "在同一面照片墙上浏览百度和夸克的照片与视频，按画面或图中文字找回想看的那一张。你也可以把相机里的照片备份到自己的 GitHub 私有仓库。",
            29, 116, 490, 88, 10);
        Ui.Label(this, "GitHub 发布仓库", 29, 220, 476, 33, 11, true);
        var repo = new AntdUI.Input { PlaceholderText = "公开项目地址或 所有者/仓库名", Bounds = new(24, 261, 405, 45), Radius = 9 };
        Controls.Add(repo);
        var note = Ui.Label(this, "", 29, 307, 500, 55, 9);
        note.ForeColor = Ui.Muted;
        var page = Ui.Btn(this, "查看发布页", "ExportOutlined", 205, 373, 150, () => { });
        page.Visible = false;
        string? link = null;
        page.Click += (_, _) => { if (link != null) Ui.Browser(link); };
        AntdUI.Button save = null!, check = null!;
        void Describe()
        {
            link = null;
            page.Visible = false;
            check.Enabled = !string.IsNullOrWhiteSpace(repo.Text);
            note.Text = check.Enabled ? "仅手动检查正式版。检查时会保存更新源。" : "尚未设置更新源。留空时不联网检查更新。";
        }
        repo.TextChanged += (_, _) => Describe();
        async Task<bool> Save()
        {
            string value = repo.Text ?? "";
            check.Enabled = repo.Enabled = save.Enabled = false;
            using var task = Work.Start("保存更新源");
            try
            {
                var saved = await Task.Run(() => releases.Save(value));
                if (IsDisposed) return false;
                repo.Text = saved;
                Describe();
                note.Text = check.Enabled ? "更新源已保存，检查时不会使用图库令牌。" : "更新源已清除。";
                return true;
            }
            catch (FormatException ex) { note.Text = ex.Message; }
            catch { note.Text = "无法保存更新源，请检查本地写入权限。"; }
            finally { if (!IsDisposed) { repo.Enabled = save.Enabled = true; check.Enabled = !string.IsNullOrWhiteSpace(repo.Text); } }
            return false;
        }
        save = Ui.Btn(this, "保存", "", 433, 262, 92, async () => await Save());
        check = Ui.Btn(this, "检查更新", "ReloadOutlined", 362, 373, 163, async () =>
        {
            if (!await Save() || !check.Enabled) return;
            check.Enabled = repo.Enabled = save.Enabled = false;
            note.Text = "正在检查 GitHub Releases…";
            try
            {
                using var operation = Work.Start("检查更新");
                var release = await Task.Run(() => releases.Latest(life.Token));
                if (life.IsCancellationRequested) return;
                note.Text = release.Version > GitHubReleases.Current
                    ? $"发现新版本 v{release.Version}，请在发布页下载 Windows x64 压缩包。"
                    : $"当前版本已是最新或更高版本。发布版本为 v{release.Version}。";
                link = release.Page;
                page.Visible = true;
            }
            catch (OperationCanceledException) { if (!IsDisposed) note.Text = "检查超时，请稍后重试。"; }
            catch (Exception ex) when (ex is FormatException or InvalidOperationException) { if (!IsDisposed) note.Text = ex.Message; }
            catch { if (!IsDisposed) note.Text = "检查更新失败，请检查网络或稍后再试。"; }
            finally { if (!IsDisposed) check.Enabled = repo.Enabled = save.Enabled = true; }
        }, true);
        Describe();
        try { repo.Text = releases.Read(); }
        catch { note.Text = "无法读取更新源，请重新设置。"; }
        FormClosed += (_, _) => life.Cancel();
    }
}
