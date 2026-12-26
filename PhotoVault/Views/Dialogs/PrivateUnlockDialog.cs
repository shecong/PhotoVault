using Microsoft.Win32;

namespace PhotoVault;

sealed class PrivateUnlockDialog : AppWindow
{
    public PrivateDrive? Session { get; private set; }

    internal PrivateUnlockDialog(string title, Func<PrivateDrive> create, CancellationToken cloud)
    {
        Text = title + " · 实验性功能";
        MaximizeBox = MinimizeBox = false;
        Font = Ui.Font();
        StartPosition = FormStartPosition.CenterParent;
        SetContentSize(480, 314);
        var password = UnlockDialog.Password(title.StartsWith("百度") ? "百度网盘安全密码" : "夸克网盘隐私密码", 30, 119, 420);
        password.MaxLength = 128;
        password.PrefixSvg = "LockOutlined";
        Controls.Add(password);
        Ui.Label(this, "解锁" + title, 33, 16, 410, 46, 16, true);
        Ui.Label(this, "社区接口，仅限本人账号。密码经 HTTPS 直接发送给网盘。", 34, 61, 420, 24, 9).ForeColor = Ui.Muted;
        Ui.Label(this, "相册不保存二级密码，隐私内容只在内存中预览。", 34, 85, 420, 24, 9).ForeColor = Ui.Muted;
        var note = Ui.Label(this, "请使用网盘的二级密码。解锁 15 分钟后自动上锁。", 34, 168, 418, 50, 9);
        note.ForeColor = Ui.Muted;
        var life = CancellationTokenSource.CreateLinkedTokenSource(cloud);
        var ct = life.Token;
        Ui.Btn(this, "取消", "", 30, 240, 117, Close);
        AntdUI.Button submit = null!;
        submit = Ui.Btn(this, "验证并选择目录", "UnlockOutlined", 152, 240, 298, Submit, true);
        password.KeyDown += (_, e) =>
        {
            if (e.KeyCode != Keys.Enter) return;
            e.SuppressKeyPress = true;
            Submit();
        };
        CancellationTokenRegistration registration = default;
        void OnSessionSwitch(object sender, SessionSwitchEventArgs e)
        {
            if (e.Reason is SessionSwitchReason.SessionLock or SessionSwitchReason.SessionLogoff
                or SessionSwitchReason.RemoteDisconnect or SessionSwitchReason.ConsoleDisconnect)
                if (!ct.IsCancellationRequested) life.Cancel();
        }
        Shown += (_, _) =>
        {
            var ui = SynchronizationContext.Current!;
            registration = ct.Register(() => ui.Post(_ => { if (!IsDisposed) Close(); }, null));
            SystemEvents.SessionSwitch += OnSessionSwitch;
            password.Focus();
        };
        FormClosed += (_, _) =>
        {
            SystemEvents.SessionSwitch -= OnSessionSwitch;
            registration.Dispose();
            life.Cancel();
            life.Dispose();
            password.Text = "";
        };

        async void Submit()
        {
            if (ct.IsCancellationRequested || !submit.Enabled || string.IsNullOrWhiteSpace(password.Text)) return;
            var typed = password.Text;
            password.Text = "";
            submit.Enabled = password.Enabled = false;
            note.Text = "正在等待网盘确认…";
            note.ForeColor = Ui.Muted;
            PrivateDrive? attempt = null;
            try
            {
                using var job = Work.Start("验证二级密码");
                attempt = create();
                if (attempt is BaiduPrivateDrive baidu)
                    baidu.PromptCaptcha = (load, token) => this.InvokeAsync<string?>(() =>
                    {
                        token.ThrowIfCancellationRequested();
                        using var dialog = new BaiduCaptchaDialog(load, token);
                        return dialog.ShowDialog(this) == DialogResult.OK ? dialog.Answer : null;
                    }, token);
                await Task.Run(() => attempt.Unlock(typed, ct), ct);
                if (ct.IsCancellationRequested || attempt.Lifetime.IsCancellationRequested) return;
                Session = attempt;
                DialogResult = DialogResult.OK;
            }
            catch (Exception e)
            {
                if (ct.IsCancellationRequested || IsDisposed) return;
                note.ForeColor = Ui.Danger;
                note.Text = e is PrivateSpaceException ? e.Message : attempt is BaiduPrivateDrive baidu
                    ? baidu.ExplainFailure(e)
                    : "无法完成验证。请检查网络，或在官方客户端确认登录。";
                submit.Enabled = password.Enabled = true;
                password.Focus();
            }
            finally
            {
                typed = "";
                if (attempt != Session) attempt?.Dispose();
            }
        }
    }
}
