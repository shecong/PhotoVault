using Pandre.Core;
using QRCoder;

namespace PhotoVault;

sealed class DriveLogin : AppWindow
{
    readonly PanProvider provider;
    readonly PictureBox picture = new() { Bounds = new(88, 86, 284, 284), SizeMode = PictureBoxSizeMode.Zoom };
    readonly AntdUI.Label state;
    CancellationTokenSource? request;
    public PanCredential? Result { get; private set; }

    public DriveLogin(PanProvider provider)
    {
        this.provider = provider;
        string name = provider == PanProvider.Baidu ? "百度网盘" : "夸克网盘";
        Text = name + "授权"; SetContentSize(460, 518); BackColor = Color.White;
        StartPosition = FormStartPosition.CenterParent; Resizable = false; MaximizeBox = MinimizeBox = false;
        Ui.Label(this, "扫码登录" + name, 20, 14, 420, 42, 17, true).TextAlign = ContentAlignment.MiddleCenter;
        Ui.Label(this, "请核对手机上的登录请求，登录后可选择扫描目录", 15, 56, 430, 26, 9).TextAlign = ContentAlignment.MiddleCenter;
        Controls.Add(picture);
        state = Ui.Label(this, "", 16, 374, 428, 53, 10); state.TextAlign = ContentAlignment.MiddleCenter;
        Ui.Label(this, "登录状态将加密保存在本机，断开连接即可清除。", 10, 425, 440, 26, 9).TextAlign = ContentAlignment.MiddleCenter;
        Ui.Btn(this, "取消", "", 42, 460, 162, Close);
        Ui.Btn(this, "刷新二维码", "ReloadOutlined", 221, 460, 198, Start, true);
        Shown += (_, _) => Start();
        FormClosed += (_, _) => Stop();
    }

    internal static Bitmap Render(QrCodePayload payload)
    {
        byte[] png;
        if (payload.ImagePng is { Length: > 0 } image) png = image;
        else if (!string.IsNullOrWhiteSpace(payload.Text))
        {
            using var generator = new QRCodeGenerator();
            using var data = generator.CreateQrCode(payload.Text, QRCodeGenerator.ECCLevel.M);
            using var code = new PngByteQRCode(data);
            png = code.GetGraphic(6);
        }
        else throw new InvalidDataException();
        using var stream = new MemoryStream(png);
        using var original = Image.FromStream(stream);
        return new Bitmap(original);
    }
    void Stop()
    {
        request?.Cancel(); request?.Dispose(); request = null;
        picture.Image?.Dispose(); picture.Image = null;
    }
    async void Start()
    {
        Stop();
        request = new CancellationTokenSource(TimeSpan.FromMinutes(4));
        var active = request; var ct = active.Token;
        state.Text = "正在获取二维码…";
        try
        {
            using var flow = PanAuth.StartQrLogin(provider);
            using var operation = Work.Start("扫码登录");
            var payload = await flow.GetQrCodeAsync(ct);
            ct.ThrowIfCancellationRequested();
            var rendered = await Task.Run(() => Render(payload), ct);
            if (ct.IsCancellationRequested) { rendered.Dispose(); return; }
            operation.Report("等待确认");
            picture.SizeMode = rendered.Width <= picture.Width && rendered.Height <= picture.Height ? PictureBoxSizeMode.CenterImage : PictureBoxSizeMode.Zoom;
            picture.Image = rendered;
            state.Text = payload.Hint;
            var progress = new Progress<QrLoginState>(step =>
            {
                if (ct.IsCancellationRequested || active != request) return;
                state.Text = step switch
                {
                    QrLoginState.Scanned => "已扫码，请在手机上确认",
                    QrLoginState.Confirmed => "正在完成登录…",
                    QrLoginState.Expired => "二维码已过期，请刷新",
                    _ => payload.Hint
                };
            });
            var credential = await flow.WaitAsync(progress, ct);
            ct.ThrowIfCancellationRequested();
            if (credential.Provider != provider) throw new InvalidDataException();
            Result = credential; DialogResult = DialogResult.OK;
        }
        catch (Exception e)
        {
            if (active != request || IsDisposed) return;
            Stop();
            state.Text = e is OperationCanceledException || e is PanException && e.Message.Contains("过期")
                ? "二维码过期或请求超时，请刷新。" : "未完成登录，请检查网络并刷新二维码。";
        }
    }
}
