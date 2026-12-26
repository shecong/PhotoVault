using System.Net;
using System.Text.Json;
using Pandre.Core;

namespace PhotoVault;

sealed class BaiduPrivateDrive(string cookie, CancellationToken account, CancellationToken cloud, HttpMessageHandler? handler)
    : PrivateDrive(PanProvider.Baidu, cookie, account, cloud, handler)
{
    internal const string HiddenRoot = "/_pcs_.safebox";
    const string Host = "https://pan.baidu.com";
    string bds = "";
    protected override string Root => HiddenRoot;

    internal Func<Func<CancellationToken, Task<byte[]>>, CancellationToken, Task<string?>>? PromptCaptcha { get; set; }
    internal string Step { get; private set; } = "扫码会话";

    // Show a bounded, non-sensitive diagnosis. Exception text may contain request URLs.
    internal string ExplainFailure(Exception error)
    {
        var detail = error switch
        {
            OperationCanceledException => "请求超时。",
            HttpRequestException { StatusCode: { } status } => $"HTTP {(int)status}，百度未接受请求。",
            HttpRequestException => "网络连接失败，未取得百度响应。",
            CookieException => "无法读取百度签发的授权信息。",
            JsonException or KeyNotFoundException or InvalidOperationException or FormatException
                => "百度响应格式异常，未能确认授权。",
            _ => "验证中断，未能确认授权。"
        };
        return $"百度 · {Step}失败。{detail}";
    }

    protected override void Check(JsonElement response, string endpoint)
    {
        int error = response.GetProperty("errno").GetInt32();
        if (error == 0) return;
        var step = endpoint switch
        {
            "/api/gettemplatevariable" => "扫码会话",
            "/sbox/auth/unlockbox" => Step,
            "/api/getcaptcha" => "获取验证码",
            "/api/list" => "读取目录",
            "/api/filemetas" => "读取文件",
            _ => "网盘操作"
        };
        var description = error switch
        {
            26 => "百度未通过安全密码验证，请核对网盘安全密码。",
            27 => "隐藏空间授权已失效，请重新验证。",
            -20 when step == "提交验证码" => "百度再次要求验证，本次没有获得授权。请在官方客户端确认。",
            -20 => "百度要求额外安全验证。",
            -6 or 110 => "百度未接受当前扫码会话访问隐藏空间，请在官方客户端确认。",
            -9 => "未找到隐藏目录，请在官方客户端确认已开通。",
            _ => "百度拒绝了本次操作，请在官方客户端确认。"
        };
        var message = $"百度 · {step}（{error}）{description}";
        if (endpoint == "/api/filemanager" && error is not (-6 or 110 or 27 or -20))
            throw new PrivateSpaceException(message, error);
        throw Refused(message, error);
    }

    protected override async Task<string> Authenticate(string password, CancellationToken ct)
    {
        var session = await Api(Host + "/api/gettemplatevariable?clienttype=0&app_id=38824127&web=1&fields=%5B%22bdstoken%22%5D",
            ct).ConfigureAwait(false);
        bds = Text(session.GetProperty("result"), "bdstoken") ?? "";
        if (string.IsNullOrWhiteSpace(bds)) throw new PrivateSpaceException("百度登录已失效，请重新扫码。");
        Step = "安全密码";
        try { return await Submit(password, null, null, ct).ConfigureAwait(false); }
        catch (PrivateSpaceException ex) when (ex.Code == -20 && PromptCaptcha != null)
        {
            // Only an interactive answer to this attempt's current challenge permits another POST.
            string? challenge = null;
            async Task<byte[]> Load(CancellationToken token)
            {
                challenge = null;
                Step = "获取验证码";
                var data = await Api(Host + "/api/getcaptcha?prod=sbox&channel=chunlei&web=1&app_id=250528&bdstoken=" +
                    Uri.EscapeDataString(bds), token).ConfigureAwait(false);
                var id = Text(data, "vcode_str");
                if (string.IsNullOrWhiteSpace(id) ||
                    !Uri.TryCreate(new Uri(Host), Text(data, "vcode_img"), out var image) ||
                    image.Scheme != "https" || !image.IsDefaultPort || image.UserInfo.Length != 0 ||
                    image.Host != "pan.baidu.com" || image.AbsolutePath != "/genimage")
                    throw new PrivateSpaceException("百度未提供可用的图形验证码，请在官方客户端确认。");
                Step = "读取验证码图片";
                using var request = new HttpRequestMessage(HttpMethod.Get, image);
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
                timeout.CancelAfter(TimeSpan.FromSeconds(20));
                using var response = await SendFirstParty(request, timeout.Token).ConfigureAwait(false);
                response.EnsureSuccessStatusCode();
                await response.Content.LoadIntoBufferAsync(512 * 1024, timeout.Token).ConfigureAwait(false);
                var bytes = await response.Content.ReadAsByteArrayAsync(timeout.Token).ConfigureAwait(false);
                token.ThrowIfCancellationRequested();
                challenge = id;
                return bytes;
            }
            var answer = await PromptCaptcha(Load, ct).ConfigureAwait(false);
            ct.ThrowIfCancellationRequested();
            if (string.IsNullOrWhiteSpace(answer) || string.IsNullOrEmpty(challenge))
                throw new PrivateSpaceException("已取消百度安全验证。");
            Step = "提交验证码";
            return await Submit(password, answer.Trim(), challenge, ct).ConfigureAwait(false);
        }
        finally { PromptCaptcha = null; }
    }

    async Task<string> Submit(string password, string? answer, string? challenge, CancellationToken ct)
    {
        var issued = new CookieContainer();
        var form = new Dictionary<string, string>
        {
            ["passwd"] = password, ["type"] = "0", ["bdstoken"] = bds
        };
        if (answer != null && challenge != null)
        {
            form.Add("vcode_input", answer);
            form.Add("vcode_str", challenge);
        }
        await Api(Host + "/sbox/auth/unlockbox", ct, new FormUrlEncodedContent(form), issued).ConfigureAwait(false);
        Step = "接收隐藏空间授权";
        var token = issued.GetCookies(new Uri(Host + "/sbox/auth/unlockbox"))["SBOXTKN"]?.Value;
        if (string.IsNullOrWhiteSpace(token))
            throw new PrivateSpaceException("百度 · 接收隐藏空间授权（0）服务返回成功，但未签发可用的授权凭据。");
        return token;
    }

    // Use full paths as session-local IDs. Each response must stay immediately below the selected folder.
    protected override async Task<(CloudItem[], bool)> ListPage(string parent, int page, int offset, CancellationToken ct)
    {
        var dir = parent + "/";
        var result = await Api(Host + "/api/list?dir=" + Uri.EscapeDataString(dir) +
            $"&start={offset}&limit={PageSize}&page={page + 1}&num={PageSize}&order=name&desc=0&preset=1&bdstoken=" +
            Uri.EscapeDataString(bds), ct).ConfigureAwait(false);
        var items = result.GetProperty("list").EnumerateArray().Select(x =>
        {
            var name = Text(x, "server_filename") ?? "";
            var path = Text(x, "path");
            if (path != dir + name) throw Refused("百度返回的目录与授权范围不符，已锁定。");
            var thumb = x.TryGetProperty("thumbs", out var t) && t.ValueKind == JsonValueKind.Object
                ? Text(t, "url3") ?? Text(t, "url2") ?? Text(t, "url1") : null;
            var remoteId = x.TryGetProperty("fs_id", out var fs) && ulong.TryParse(fs.ToString(), out var n) && n > 0
                ? n.ToString() : null;
            return new CloudItem(path, name, x.GetProperty("isdir").GetInt32() == 1, Number(x, "size"),
                Number(x, "server_mtime") * 1000, thumb, parent, remoteId);
        }).ToArray();
        return (items, Number(result, "has_more", items.Length == PageSize ? 1 : 0) == 1);
    }

    protected override async Task<string> DownloadUrl(string id, CancellationToken ct)
    {
        var target = Uri.EscapeDataString(JsonSerializer.Serialize(new[] { id }));
        var result = await Api(Host + "/api/filemetas?dlink=1&target=" + target, ct).ConfigureAwait(false);
        foreach (var file in result.GetProperty("info").EnumerateArray())
            if (Text(file, "path") == id && Text(file, "dlink") is string url) return url;
        throw new InvalidDataException();
    }

    protected override async Task DeleteFiles(CloudItem[] files, CancellationToken ct)
    {
        if (files.Any(f => !f.Id.StartsWith(HiddenRoot + "/", StringComparison.Ordinal) ||
            f.Id != f.Parent + "/" + f.Name || f.Folder)) throw new InvalidDataException();
        var paths = JsonSerializer.Serialize(files.Select(f => f.Id));
        var result = await Api(Host + "/api/filemanager?opera=delete&async=0&web=1&bdstoken=" +
            Uri.EscapeDataString(bds), ct, new FormUrlEncodedContent(new Dictionary<string, string>
            { ["filelist"] = paths })).ConfigureAwait(false);
        if (result.TryGetProperty("info", out var info) && info.ValueKind == JsonValueKind.Array &&
            info.EnumerateArray().Any(x => Number(x, "errno") != 0)) throw new InvalidDataException();
    }

    public override void Dispose() { bds = ""; base.Dispose(); }
}
