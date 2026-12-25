namespace PhotoVault;

sealed class Connect : AppWindow
{
    readonly AntdUI.Input token, name;
    readonly AntdUI.Select repos;
    readonly AntdUI.Label status;
    readonly CancellationTokenSource life = new();
    readonly AntdUI.Panel actions = new();
    readonly AntdUI.Button open, create, restore;
    readonly AntdUI.Checkbox useAccount;
    public Cloud? Session;
    public Library? Selected;
    public string Account = "";
    public List<Photo>? PublicFiles { get; private set; }
    public Connect(Cloud? previous, string account, string? publicName = null, GitHubSession? saved = null)
    {
        Text = "连接 GitHub"; StartPosition = FormStartPosition.CenterParent; Resizable = false;
        MaximizeBox = MinimizeBox = false; BackColor = Color.White; Font = Ui.Font(); SetContentSize(530, 550);
        actions.Bounds = new(0, 0, 530, 449); Controls.Add(actions);

        var hint = Ui.Label(actions, "自动复制设备码并打开浏览器，在 GitHub 粘贴并确认授权。", 25, 60, 490, 28, 9);
        hint.ForeColor = Ui.Muted;
        Ui.Btn(actions, "使用 GitHub 登录", "GithubOutlined", 22, 95, 486, () => Run(() => SignIn(true)), true);
        token = new() { PlaceholderText = "也可以使用个人访问令牌", UseSystemPasswordChar = true, Bounds = new(22, 145, 352, 44) };
        actions.Controls.Add(token);
        Ui.Btn(actions, "令牌登录", "", 378, 146, 130, () => Run(() => SignIn(false)));
        Ui.Btn(actions, "申请令牌", "LinkOutlined", 22, 193, 125, () => Ui.Browser("https://github.com/settings/personal-access-tokens/new"));
        Ui.Btn(actions, "网页建库", "ExportOutlined", 153, 193, 125, () => Ui.Browser("https://github.com/new"));
        Ui.Label(actions, "选择仓库", 25, 248, 180, 30, 11, true);
        Ui.Btn(actions, "刷新", "ReloadOutlined", 395, 245, 110, () => Run(RefreshList));
        repos = new() { Bounds = new(22, 285, 486, 45), List = true, Radius = 9, PlaceholderText = "登录后选择仓库", Font = Ui.Font() };
        actions.Controls.Add(repos);
        open = Ui.Btn(actions, "打开图库", "FolderOpenOutlined", 22, 332, 486, () => { if (repos.SelectedValue is RepoItem item) { Selected = item.Lib; DialogResult = DialogResult.OK; } }, true);
        name = new() { Bounds = new(22, 391, 350, 44), PlaceholderText = "新建私有仓库，如 my-photo-cloud" };
        actions.Controls.Add(name);
        create = Ui.Btn(actions, "创建并打开", "PlusOutlined", 372, 393, 136, () => Run(CreateLibrary));
        status = Ui.Label(this, "", 25, 451, 480, 83, 10);
        status.ForeColor = Ui.Blue; status.BringToFront();
        original = previous;
        Session = previous; Account = account; open.Enabled = create.Enabled = false;
        restore = Ui.Btn(actions, "恢复账号", "UserOutlined", 360, 193, 147, () => Run(async () =>
        {
            if (saved == null || await Task.Run(() => saved.LoadAccount()) is not { } login)
                throw new InvalidOperationException("未找到保存的登录，请重新登录。");
            if (life.IsCancellationRequested) { login.Client.Dispose(); return; }
            if (Session != original) Session?.Dispose();
            Session = login.Client;
            Account = login.User;
            restored = true;
            await RefreshList();
        }));
        var members = actions.Controls.Cast<Control>().ToArray();
        var address = new AntdUI.Input { Text = publicName ?? "", PlaceholderText = "https://github.com/owner/photos 或 owner/photos",
            Bounds = new(22, 105, 486, 46), PrefixSvg = "GithubOutlined", Radius = 9 };
        actions.Controls.Add(address);
        var label = Ui.Label(actions, "公开仓库地址", 26, 69, 200, 33, 11, true);
        useAccount = new AntdUI.Checkbox { Text = "使用已登录账号的 API 额度", Bounds = new(267, 69, 241, 33) };
        actions.Controls.Add(useAccount);
        var limit = Ui.Label(actions, "", 26, 157, 479, 64, 9);
        void ShowLimit() => limit.Text = useAccount.Checked && Session?.Anonymous == false
            ? $"用 {Account} 的额度读取这个公开仓库。仍为只读，不能上传或删除原件。"
            : "无需 GitHub 登录。同一出口 IP 每小时通常可发起 60 次 API 请求。一次请求可以列出多张照片和视频。";
        useAccount.CheckedChanged += (_, _) => ShowLimit();
        limit.ForeColor = Ui.Muted;
        var browse = Ui.Btn(actions, "打开公开图库", "FolderOpenOutlined", 22, 234, 486, () => Run(() => Browse(address.Text ?? "", useAccount.Visible && useAccount.Checked)), true);
        address.KeyDown += (_, e) =>
        {
            if (e.KeyCode == Keys.Enter && browse.Enabled) { e.SuppressKeyPress = true; browse.PerformClick(); }
        };
        var guest = Ui.Btn(actions, "公开仓库", "GlobalOutlined", 22, 14, 241, () => { });
        var member = Ui.Btn(actions, "我的仓库", "UserOutlined", 267, 14, 241, () => { });
        bool isGuest = false;
        void ModeFor(bool usePublic)
        {
            SuspendLayout();
            foreach (var c in members) c.Visible = !usePublic;
            restore.Visible = !usePublic && saved?.HasAccount == true && Session?.Anonymous != false;
            address.Visible = label.Visible = limit.Visible = browse.Visible = usePublic;
            useAccount.Visible = usePublic && Session?.Anonymous == false;
            ShowLimit();
            guest.DefaultBack = usePublic ? Ui.Active : Ui.Pill;
            member.DefaultBack = usePublic ? Ui.Pill : Ui.Active;
            guest.ForeColor = usePublic ? Ui.Blue : Ui.Ink;
            member.ForeColor = usePublic ? Ui.Ink : Ui.Blue;
            int delta = (usePublic ? 284 : 449) - actions.Height;
            actions.Height += delta;
            status.Top += delta;
            SetContentSize(530, usePublic ? 385 : 550);
            status.Text = usePublic ? "只读浏览默认分支，支持下载原件。登录请点「我的仓库」。" :
                Session?.Anonymous == false ? $"已登录 {Account}，选择仓库后打开。" : "设备登录申请 repo 权限，可读写私有仓库。登录信息会在此 Windows 账户下加密保存。";
            isGuest = usePublic;
            ResumeLayout();
            if (Visible) CenterToParent();
        }
        guest.Click += (_, _) => { if (!isGuest) ModeFor(true); };
        member.Click += (_, _) => { if (isGuest) ModeFor(false); };
        ModeFor(previous?.Anonymous != false);
        Shown += (_, _) => { if (!isGuest) Run(RefreshList); else address.Focus(); };
        FormClosed += (_, _) =>
        {
            life.Cancel();
            if (restored && DialogResult != DialogResult.OK) { Session?.Dispose(); Session = original; }
        };
    }
    readonly Cloud? original;
    bool restored;
    async Task Browse(string input, bool useAccount)
    {
        var reader = useAccount && Session?.Anonymous == false ? Session : Cloud.Public();
        try
        {
            var ct = life.Token;
            var repo = await reader.OpenPublic(input, ct);
            ct.ThrowIfCancellationRequested();
            status.Text = "正在读取公开仓库的照片和视频…";
            var files = await Task.Run(() => reader.Scan(repo, ct), ct);
            ct.ThrowIfCancellationRequested();
            if (Session != original && Session != reader) Session?.Dispose();
            restored = false;
            Session = reader;
            if (reader.Anonymous) Account = "";
            Selected = repo;
            PublicFiles = files;
            DialogResult = DialogResult.OK;
        }
        catch { if (reader.Anonymous) reader.Dispose(); throw; }
    }
    record RepoItem(Library Lib)
    {
        public override string ToString() => (Lib.Private ? "私有    " : "公开 · 只读    ") + Lib.Name;
    }
    async void Run(Func<Task> task)
    {
        using var operation = Work.Start("连接 GitHub");
        actions.Enabled = false; status.Text = "正在连接 GitHub…";
        try { await task(); }
        catch (OperationCanceledException) when (life.IsCancellationRequested) { }
        catch (OperationCanceledException) { if (!IsDisposed) status.Text = "连接超时，请检查网络后重试。"; }
        catch (Exception e) { if (!IsDisposed) status.Text = e.Message; }
        finally { if (!IsDisposed) actions.Enabled = true; }
    }
    async Task SignIn(bool device)
    {
        Cloud candidate;
        if (device)
        {
            using var prompt = new GitHubDevicePrompt(new GitHubDeviceLogin(), GitHubDevicePrompt.Copy, Ui.Browser)
            {
                Bounds = new(actions.Left, actions.Top, actions.Width, 540)
            };
            Controls.Add(prompt);
            prompt.BringToFront();
            actions.Visible = status.Visible = false;
            try
            {
                var login = await prompt.Start(life.Token);
                life.Token.ThrowIfCancellationRequested();
                if (login == null) { status.Text = "已取消登录。"; return; }
                candidate = new Cloud(login);
                status.Text = "已授权，正在读取账号和仓库…";
            }
            finally
            {
                if (!IsDisposed) actions.Visible = status.Visible = true;
            }
        }
        else
        {
            string key = token.Text.Trim();
            if (key == "") throw new Exception("请填写个人访问令牌。");
            if (key.Any(c => c <= 32 || c >= 127)) throw new Exception("令牌格式不正确，请检查是否有多余的空格或换行。");
            candidate = new Cloud(key);
        }
        try { var login = await candidate.User(life.Token); life.Token.ThrowIfCancellationRequested(); Account = login; }
        catch { candidate.Dispose(); throw; }
        if (Session != original) Session?.Dispose();
        restored = false;
        Session = candidate; token.Text = ""; await RefreshList();
    }
    async Task RefreshList()
    {
        if (Session == null || Session.Anonymous) throw new Exception("请先登录。");
        restore.Visible = false;
        if (Session != original) useAccount.Checked = true;
        repos.SelectedIndex = -1; repos.Items.Clear(); open.Enabled = false; create.Enabled = true;
        var list = await Session.Libraries(life.Token);
        life.Token.ThrowIfCancellationRequested();
        foreach (var lib in list.OrderByDescending(l => l.Private)) repos.Items.Add(new RepoItem(lib));
        if (list.Count > 0) { repos.SelectedIndex = 0; open.Enabled = true; }
        status.Text = $"已登录 {Account}，找到 {list.Count} 个仓库。打开私有图库，或切回「公开仓库」使用账号额度。";
    }
    async Task CreateLibrary()
    {
        if (Session == null || Session.Anonymous || name.Text.Trim() == "") throw new Exception("请登录并填写仓库名。");
        if (Ui.Prompt(this, $"在 {Account} 下创建私有仓库 {name.Text.Trim()}？", "创建图库", MessageBoxButtons.OKCancel) != DialogResult.OK) { status.Text = "已取消"; return; }
        Selected = await Session.Create(name.Text.Trim(), life.Token);
        DialogResult = DialogResult.OK;
    }
}
