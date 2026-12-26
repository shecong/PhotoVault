namespace PhotoVault;

// A challenge belongs to the current unlock attempt. Nothing is cached, logged or recognized.
sealed class BaiduCaptchaDialog : AppWindow
{
    internal string? Answer { get; private set; }

    internal BaiduCaptchaDialog(Func<CancellationToken, Task<byte[]>> load, CancellationToken session)
    {
        Text = "百度网盘 · 安全验证";
        StartPosition = FormStartPosition.CenterParent;
        MaximizeBox = MinimizeBox = false;
        Font = Ui.Font();
        SetContentSize(440, 322);
        var life = CancellationTokenSource.CreateLinkedTokenSource(session);
        var ct = life.Token;
        Ui.Label(this, "请输入图片中的验证码", 28, 11, 380, 46, 15, true);
        Ui.Label(this, "百度要求额外验证（-20）。提交后继续验证安全密码。", 30, 57, 390, 28, 9).ForeColor = Ui.Muted;
        var picture = new PictureBox { Bounds = new(32, 96, 220, 70), SizeMode = PictureBoxSizeMode.Zoom, BackColor = Color.White };
        var input = new AntdUI.Input { PlaceholderText = "验证码", MaxLength = 32, Bounds = new(27, 175, 386, 43) };
        Controls.AddRange([picture, input]);
        var note = Ui.Label(this, "", 30, 218, 385, 44, 9);
        note.TextMultiLine = true;
        note.ForeColor = Ui.Danger;
        Ui.Btn(this, "取消", "", 26, 263, 117, Close);
        AntdUI.Button submit = null!;
        submit = Ui.Btn(this, "提交验证", "SafetyOutlined", 150, 263, 264, Submit, true);
        AntdUI.Button change = null!;
        change = Ui.Btn(this, "换一张", "ReloadOutlined", 266, 109, 145, Reload);
        input.KeyDown += (_, e) =>
        {
            if (e.KeyCode != Keys.Enter) return;
            e.SuppressKeyPress = true;
            Submit();
        };
        CancellationTokenRegistration registration = default;
        Shown += (_, _) =>
        {
            var ui = SynchronizationContext.Current!;
            registration = session.Register(() => ui.Post(_ => { if (!IsDisposed) Close(); }, null));
            Reload();
        };
        FormClosed += (_, _) =>
        {
            registration.Dispose();
            life.Cancel();
            life.Dispose();
            picture.Image?.Dispose();
            input.Text = "";
        };
        void Submit()
        {
            if (ct.IsCancellationRequested || !submit.Enabled || picture.Image == null || string.IsNullOrWhiteSpace(input.Text)) return;
            Answer = input.Text.Trim();
            DialogResult = DialogResult.OK;
        }

        async void Reload()
        {
            if (ct.IsCancellationRequested || !change.Enabled) return;
            input.Enabled = change.Enabled = submit.Enabled = false;
            note.Text = input.Text = "";
            picture.Image?.Dispose();
            picture.Image = null;
            try
            {
                using var job = Work.Start("加载验证码");
                var bitmap = await Task.Run(async () =>
                {
                    var bytes = await load(ct).ConfigureAwait(false);
                    using var stream = new MemoryStream(bytes, writable: false);
                    using var decoded = Image.FromStream(stream);
                    if (decoded.Width > 2048 || decoded.Height > 1024) throw new InvalidDataException();
                    return new Bitmap(decoded);
                }, ct);
                if (ct.IsCancellationRequested) { bitmap.Dispose(); return; }
                picture.Image = bitmap;
                input.Enabled = submit.Enabled = true;
                input.Focus();
            }
            catch (Exception ex)
            {
                if (!ct.IsCancellationRequested)
                    note.Text = ex is PrivateSpaceException ? ex.Message : "无法加载验证码，请换一张或在百度客户端完成安全验证。";
            }
            finally { if (!ct.IsCancellationRequested) change.Enabled = true; }
        }
    }
}
