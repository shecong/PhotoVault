namespace PhotoVault;

sealed partial class MainWindow
{
    readonly GitHubSession githubSession;
    readonly GitHubPreviews previews;
    bool githubPending;

    void ShowGitHubIdentity()
    {
        bool guest = cloud?.Anonymous == true;
        wall.GitHubCache = library == null ? null : (previews, $"{user}/{library.Name}/{library.Private}");
        identity.Text = guest ? "公开访问 · 只读" : user;
        SideText(logout, guest ? "断开" : "退出");
        logout.Visible = true;
    }

    async Task RestoreGitHub(CancellationToken ct)
    {
        try
        {
            if (await Task.Run(() => githubSession.Load()) is not { } login) return;
            if (ct.IsCancellationRequested || IsDisposed) { login.Client.Dispose(); return; }
            (cloud, user, library) = login;
            githubPending = library != null;
            ShowGitHubIdentity();
        }
        catch
        {
            if (ct.IsCancellationRequested) return;
            identity.Text = "请重新登录";
            logout.Visible = true;
        }
    }

    [System.Diagnostics.CodeAnalysis.MemberNotNull(nameof(cloud))]
    internal void AttachGitHub(Cloud connection, string account, Library? repo, List<Photo> files)
    {
        if (source == 1) CloseFolders(false);
        wall.ClearCache();
        catalogs[1] = files;
        if (cloud != connection) cloud?.Dispose();
        cloud = connection;
        user = account;
        library = repo;
        githubPending = false;
        ShowGitHubIdentity();
    }

    async void ChooseLibrary()
    {
        if (managingSession || updating[1] || !await EnsureCloudAccess()) return;
        var ct = cloudLife.Token;
        using var dialog = new Connect(cloud, user, library?.Private == false ? library.Name : null, githubSession);
        var opened = dialog.ShowDialog(this) == DialogResult.OK;
        if (dialog.Session == null || (!opened && dialog.Session == cloud)) return;
        AttachGitHub(dialog.Session, dialog.Account, opened ? dialog.Selected : null, dialog.PublicFiles ?? []);
        using var task = Work.Start(cloud.Anonymous ? "保存公开图库" : "保存 GitHub 登录");
        managingSession = true;
        var saved = (cloud, user, library);
        try { await Task.Run(() => saved.cloud.Remember(githubSession, saved.user, saved.library)); }
        catch when (ct.IsCancellationRequested) { return; }
        catch
        {
            Ui.Prompt(this, saved.cloud.Anonymous ? "无法保存公开图库地址，本次仍可浏览。" : "无法保存 GitHub 登录，本次仍可使用。请检查文件权限，原有登录可能仍保留。", "保存失败");
        }
        finally { managingSession = false; }
        if (IsDisposed || ct.IsCancellationRequested) return;
        if (!opened && source != 1) return;
        Switch(1);
        if (opened && dialog.PublicFiles == null) RefreshSource();
    }

    internal async Task Logout()
    {
        if (CloudLocked || managingSession || updating[1]) return;
        var ct = cloudLife.Token;
        using var task = Work.Start("退出 GitHub");
        managingSession = true;
        try
        {
            if (cloud?.Anonymous == true) await Task.Run(githubSession.ForgetPublic);
            else await Task.Run(githubSession.Forget);
            if (IsDisposed || ct.IsCancellationRequested) return;
            wall.GitHubCache = null;
            if (source == 1) wall.Reset([]);
            wall.ClearCache();
            try { await Task.Run(previews.Clear); }
            catch { if (!IsDisposed) Ui.Prompt(this, "GitHub 已断开，部分加密缩略图未清除。", "清除缓存"); }
            if (IsDisposed || ct.IsCancellationRequested) return;
        }
        catch { Ui.Prompt(this, "无法清除本机 GitHub 登录，请检查文件权限后重试。", "退出失败"); return; }
        finally { managingSession = false; }
        githubPending = false;
        catalogs[1] = [];
        library = null;
        cloud?.Dispose();
        cloud = null;
        user = "";
        logout.Visible = false;
        identity.Text = "GitHub 未连接";
        if (source == 1) Switch(0);
    }
}
