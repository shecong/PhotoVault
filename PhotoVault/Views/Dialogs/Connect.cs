namespace PhotoVault;

sealed class Connect : AppWindow
{
    readonly AntdUI.Input token, client, name;
    readonly AntdUI.Select repos;
    readonly AntdUI.Label status;
    readonly CancellationTokenSource life = new();
    readonly AntdUI.Panel actions = new();
    readonly AntdUI.Button open, create;
    public Cloud? Session;
    public Library? Selected;
    public string Account = "";
    public Connect(Cloud? previous, string account)
    {
        Text = "连接 GitHub"; StartPosition = FormStartPosition.CenterParent; Resizable = false;
        MaximizeBox = MinimizeBox = false; BackColor = Color.White; Font = Ui.Font(); SetContentSize(530, 550);
        actions.Bounds = new(0, 0, 530, 449); Controls.Add(actions);
        Ui.Label(actions, "GitHub 图库", 24, 15, 460, 44, 18, true);
        Ui.Label(actions, "登录后在此 Windows 账户下加密保存，点击侧栏“退出”可清除。", 25, 60, 490, 28, 9).ForeColor = Ui.Muted;
        token = new() { PlaceholderText = "Personal access token", UseSystemPasswordChar = true, Bounds = new(22, 95, 352, 44) };
        client = new() { PlaceholderText = "OAuth Client ID（设备授权）", Bounds = new(22, 145, 352, 44) };
        actions.Controls.AddRange([token, client]);
        Ui.Btn(actions, "令牌登录", "", 378, 96, 130, () => Run(() => SignIn(false)), true);
        Ui.Btn(actions, "设备登录", "", 378, 146, 130, () => Run(() => SignIn(true)));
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
        status = Ui.Label(this, "选择一种登录方式。设备登录会申请 repo 权限。", 25, 451, 480, 83, 10);
        status.ForeColor = Ui.Blue; status.BringToFront();
        Session = previous; Account = account; open.Enabled = create.Enabled = false;
        Shown += (_, _) => { if (Session != null) Run(RefreshList); };
        FormClosed += (_, _) => life.Cancel();
        original = previous;
    }
    readonly Cloud? original;
    record RepoItem(Library Lib)
    {
        public override string ToString() => (Lib.Private ? "私有    " : "公开 · 只读    ") + Lib.Name;
    }
    async void Run(Func<Task> task)
    {
        using var operation = Work.Start("连接 GitHub");
            actions.Enabled = false; status.Text = "正在连接 GitHub…";
        try { await task(); }
        catch (Exception e) { if (!IsDisposed) status.Text = e.Message; }
        finally { if (!IsDisposed) actions.Enabled = true; }
    }
    async Task SignIn(bool device)
    {
        string key = device ? client.Text.Trim() : token.Text.Trim();
        if (key == "") throw new Exception(device ? "请填写 OAuth App Client ID。" : "请填写个人访问令牌。");
        if (device) key = await Cloud.Login(key, code =>
        {
            status.Text = "请在 GitHub 输入设备码  " + code + "  完成授权。"; Ui.Browser("https://github.com/login/device");
        }, life.Token);
        if (key.Any(c => c <= 32 || c >= 127)) throw new Exception("令牌格式不正确，请检查是否有多余的空格或换行。");
        var candidate = new Cloud(key);
        try { var login = await candidate.User(life.Token); life.Token.ThrowIfCancellationRequested(); Account = login; }
        catch { candidate.Dispose(); throw; }
        if (Session != original) Session?.Dispose();
        Session = candidate; token.Text = ""; await RefreshList();
    }
    async Task RefreshList()
    {
        if (Session == null) throw new Exception("请先登录。");
        repos.SelectedIndex = -1; repos.Items.Clear(); open.Enabled = false; create.Enabled = true;
        var list = await Session.Libraries(life.Token);
        foreach (var lib in list.OrderByDescending(l => l.Private)) repos.Items.Add(new RepoItem(lib));
        if (list.Count > 0) { repos.SelectedIndex = 0; open.Enabled = true; }
        status.Text = $"已登录 {Account}，找到 {list.Count} 个仓库。可创建私有仓库，或在网页建库并初始化 README 后刷新。";
    }
    async Task CreateLibrary()
    {
        if (Session == null || name.Text.Trim() == "") throw new Exception("请登录并填写仓库名。");
        if (Ui.Prompt(this, $"在 {Account} 下创建私有仓库 {name.Text.Trim()}？", "创建图库", MessageBoxButtons.OKCancel) != DialogResult.OK) { status.Text = "已取消"; return; }
        Selected = await Session.Create(name.Text.Trim(), life.Token);
        DialogResult = DialogResult.OK;
    }
}
