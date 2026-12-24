namespace PhotoVault;

sealed class UnlockDialog : AppWindow
{
    internal bool Verified { get; private set; }
    internal static AntdUI.Input Password(string hint, int x, int y, int width) =>
        new() { PlaceholderText = hint, UseSystemPasswordChar = true, MaxLength = 4, Bounds = new(x, y, width, 44) };

    public UnlockDialog(AppLock security)
    {
        Text = "光屿相册 · 已锁定";
        MaximizeBox = false;
        Font = Ui.Font(); StartPosition = FormStartPosition.CenterParent;
        SetContentSize(420, 382);
        var logo = Ui.Brand();
        logo.Bounds = new(175, 26, 70, 70); Controls.Add(logo);
        Ui.Label(this, "云端图库已锁定", 20, 105, 380, 42, 17, true).TextAlign = ContentAlignment.MiddleCenter;
        var hint = Ui.Label(this, "输入四位数字密码访问 GitHub 和在线网盘", 24, 150, 372, 39, 9);
        hint.ForeColor = Ui.Muted; hint.TextAlign = ContentAlignment.MiddleCenter;
        var pin = Password("四位数字密码", 69, 196, 282);
        pin.PrefixSvg = "LockOutlined";
        Controls.Add(pin);
        var note = Ui.Label(this, "", 22, 245, 376, 39, 9);
        note.ForeColor = Ui.Danger; note.TextAlign = ContentAlignment.MiddleCenter;
        AntdUI.Button button = null!;
        button = Ui.Btn(this, "解锁", "UnlockOutlined", 69, 295, 282, () => Submit(), true);
        try { if (security.Hint is { Length: > 0 } text) hint.Text = "提示 · " + text; }
        catch { note.Text = "无法读取云端锁，请使用原 Windows 账户。"; button.Enabled = false; }
        pin.KeyDown += (_, e) =>
        {
            if (e.KeyCode != Keys.Enter) return;
            e.SuppressKeyPress = true;
            Submit();
        };
        Shown += (_, _) => pin.Focus();

        async void Submit()
        {
            if (!button.Enabled) return;
            string typed = pin.Text ?? "";
            pin.Enabled = button.Enabled = false;
            note.Text = "";
            try
            {
                using var operation = Work.Start("验证密码");
                await Task.Run(() => security.Verify(typed));
                if (!IsDisposed) { Verified = true; Close(); }
            }
            catch (Exception ex)
            {
                if (IsDisposed) return;
                note.Text = ex is InvalidOperationException ? ex.Message : "云端锁验证失败，请检查本地存储。";
                pin.Text = ""; pin.Enabled = button.Enabled = true; pin.Focus();
            }
        }
    }
}
