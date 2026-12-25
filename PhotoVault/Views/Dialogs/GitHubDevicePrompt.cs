using System.Runtime.InteropServices;

namespace PhotoVault;

sealed class GitHubDevicePrompt : AntdUI.Panel
{
    readonly GitHubDeviceLogin login;
    readonly Action<string> copy, browse;
    readonly AntdUI.Label code, hint;
    readonly AntdUI.Button copyAgain, open;
    readonly CancellationTokenSource cancel = new();

    internal GitHubDevicePrompt(GitHubDeviceLogin login, Action<string> copy, Action<string> browse)
    {
        this.login = login;
        this.copy = copy;
        this.browse = browse;
        Font = Ui.Font();
        Size = new(530, 540);
        AntdUI.Label Center(string text, int top, int height, float size, bool bold = false)
        {
            var label = Ui.Label(this, text, 22, top, 486, height, size, bold);
            label.TextAlign = ContentAlignment.MiddleCenter;
            return label;
        }

        Center("登录 GitHub", 45, 48, 18, true);
        Center("在 github.com/login/device 粘贴下方设备码", 98, 34, 10).ForeColor = Ui.Muted;
        code = Center("正在获取设备码…", 151, 72, 20, true);
        code.ForeColor = Ui.Blue;
        hint = Center("正在连接 GitHub…", 229, 59, 10);
        copyAgain = Ui.Btn(this, "重新复制", "CopyOutlined", 69, 306, 192, async () =>
        {
            if (await TryCopy()) hint.Text = "已复制设备码，请在浏览器中按 Ctrl + V 粘贴。";
        });
        open = Ui.Btn(this, "打开浏览器", "ExportOutlined", 269, 306, 192, async () => await Open(), true);
        copyAgain.Enabled = open.Enabled = false;
        Ui.Btn(this, "取消登录", "", 175, 370, 180, () => cancel.Cancel());
        Center("请核对应用名称「光屿相册 PhotoVault」，不要分享设备码。", 454, 45, 9).ForeColor = Ui.Muted;
    }

    internal static void Copy(string value) => Clipboard.SetDataObject(ClipboardData(value), true, 0, 0);

    internal static DataObject ClipboardData(string value)
    {
        var data = new DataObject();
        data.SetText(value, TextDataFormat.UnicodeText);
        // Exclude this short-lived code from Windows clipboard history and cloud sync.
        var exclude = new MemoryStream(BitConverter.GetBytes(1));
        data.SetData("ExcludeClipboardContentFromMonitorProcessing", false, exclude);
        return data;
    }

    async Task<bool> TryCopy()
    {
        copyAgain.Enabled = false;
        try
        {
            for (int i = 0; i < 3 && !IsDisposed && !cancel.IsCancellationRequested; i++)
            {
                try { copy(code.Text!); return true; }
                catch (ExternalException) when (i < 2) { await Task.Delay(90); }
                catch (Exception) { break; }
            }
            if (!IsDisposed) hint.Text = "剪贴板不可用，请手动输入上方设备码。";
            return false;
        }
        finally { if (!IsDisposed) copyAgain.Enabled = true; }
    }

    async Task Open()
    {
        open.Enabled = false;
        try { await Task.Run(() => browse(GitHubDeviceLogin.VerificationUrl)); }
        catch { if (!IsDisposed) hint.Text = "浏览器未能打开，请手动访问上方 GitHub 地址。"; }
        finally { if (!IsDisposed) open.Enabled = true; }
    }

    internal async Task<GitHubCredential?> Start(CancellationToken ct)
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, cancel.Token);
        try
        {
            return await login.Login(async userCode =>
            {
                code.Text = userCode;
                code.Font = Ui.Font(28, true);
                bool copied = await TryCopy();
                linked.Token.ThrowIfCancellationRequested();
                if (copied) hint.Text = "设备码已复制，按 Ctrl + V 粘贴。授权后相册会自动登录。";
                await Open();
            }, linked.Token);
        }
        catch (OperationCanceledException) when (cancel.IsCancellationRequested) { return null; }
        finally { if (!IsDisposed) code.Text = ""; }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing && !IsDisposed) { cancel.Cancel(); cancel.Dispose(); }
        base.Dispose(disposing);
    }
}
