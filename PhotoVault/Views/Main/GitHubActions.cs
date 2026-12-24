namespace PhotoVault;

sealed partial class MainWindow
{
    readonly GitHubSession githubSession;
    bool githubPending;

    async Task RestoreGitHub(CancellationToken ct)
    {
        try
        {
            if (await Task.Run(() => githubSession.Load()) is not { } login) return;
            if (ct.IsCancellationRequested || IsDisposed) { login.Client.Dispose(); return; }
            (cloud, user, library) = login;
            githubPending = library != null;
            identity.Text = user;
            logout.Visible = true;
        }
        catch
        {
            if (ct.IsCancellationRequested) return;
            identity.Text = "请重新登录";
            logout.Visible = true;
        }
    }

    async void ChooseLibrary()
    {
        if (managingSession || updating[1] || !await EnsureCloudAccess()) return;
        var ct = cloudLife.Token;
        using var dialog = new Connect(cloud, user);
        var opened = dialog.ShowDialog(this) == DialogResult.OK;
        if (dialog.Session == null || (!opened && dialog.Session == cloud)) return;
        wall.ClearCache();
        catalogs[1] = [];
        if (cloud != dialog.Session) cloud?.Dispose();
        cloud = dialog.Session;
        user = dialog.Account;
        library = opened ? dialog.Selected : null;
        githubPending = false;
        identity.Text = user;
        logout.Visible = true;
        using var task = Work.Start("保存 GitHub 登录");
        managingSession = true;
        var saved = (cloud, user, library);
        try { await Task.Run(() => saved.cloud.Remember(githubSession, saved.user, saved.library)); }
        catch when (ct.IsCancellationRequested) { return; }
        catch
        {
            Ui.Prompt(this, "无法保存 GitHub 登录，本次仍可使用。请检查文件权限，原有登录可能仍保留。", "保存失败");
        }
        finally { managingSession = false; }
        if (IsDisposed || ct.IsCancellationRequested) return;
        if (!opened && source != 1) return;
        Switch(1);
        if (opened) RefreshSource();
    }

    internal async Task Logout()
    {
        if (CloudLocked || managingSession || updating[1]) return;
        var ct = cloudLife.Token;
        using var task = Work.Start("退出 GitHub");
        managingSession = true;
        try { await Task.Run(githubSession.Forget); }
        catch { Ui.Prompt(this, "无法清除本机 GitHub 登录，请检查文件权限后重试。", "退出失败"); return; }
        finally { managingSession = false; }
        if (IsDisposed || ct.IsCancellationRequested) return;
        githubPending = false;
        wall.ClearCache();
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
