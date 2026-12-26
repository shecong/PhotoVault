using System.Collections.Concurrent;
using System.Net;
using System.Runtime.CompilerServices;
using System.Text.Json;
using Pandre.Core;

namespace PhotoVault;

sealed class PrivateSpaceException(string message, int? code = null) : Exception(message)
{
    internal int? Code => code;
}

// A single unlock attempt owns its HTTP client, private grant and in-memory catalog.
// Never attach this drive to the ordinary gallery, persistence or indexing services.
abstract partial class PrivateDrive : Drive
{
    readonly CancellationTokenSource life;
    readonly ConcurrentDictionary<string, CloudItem> entries = new(StringComparer.Ordinal);
    readonly string[] domains;
    readonly string referer;
    readonly PanProvider provider;
    // Each private attempt has its own cookie jar. It is never used for media requests
    // or written back to the ordinary QR account.
    CookieContainer? baiduSession;
    string cookie;
    int attempted;
    bool unlocked;
    string grant = "";
    public CancellationToken Lifetime { get; }
    public string? LockReason { get; private set; }
    public void Lock() { if (!Lifetime.IsCancellationRequested) life.Cancel(); }
    public string Title => provider == PanProvider.Baidu ? "百度隐藏空间" : "夸克隐私空间";
    internal static PrivateDrive Create(PanProvider provider, string cookie, CancellationToken account,
        CancellationToken cloud, HttpMessageHandler? handler = null) => provider switch
    {
        PanProvider.Baidu => new BaiduPrivateDrive(cookie, account, cloud, handler),
        PanProvider.Quark => new QuarkPrivateDrive(cookie, account, cloud, handler),
        _ => throw new NotSupportedException()
    };

    protected PrivateDrive(PanProvider provider, string cookie, CancellationToken account,
        CancellationToken cloud, HttpMessageHandler? handler) : base(handler)
    {
        this.provider = provider;
        this.cookie = string.Join("; ", cookie.Split(';', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
            .Where(x => !x.StartsWith("SBOXTKN=", StringComparison.OrdinalIgnoreCase)));
        if (this.cookie.Length == 0 || this.cookie.Any(char.IsControl))
            throw new PrivateSpaceException("请先重新扫码登录网盘。");
        if (provider == PanProvider.Baidu)
            baiduSession = PanHttp.SeedCookies(this.cookie, "https://pan.baidu.com");
        domains = PanDrive.MediaDomains(provider);
        referer = provider == PanProvider.Baidu ? "https://pan.baidu.com/disk/home" : "https://pan.quark.cn/";
        life = CancellationTokenSource.CreateLinkedTokenSource(account, cloud);
        Lifetime = life.Token;
        http.Timeout = TimeSpan.FromSeconds(30);
    }

    public async Task Unlock(string password, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(password) || Interlocked.Exchange(ref attempted, 1) != 0)
            throw new PrivateSpaceException("请输入网盘的二级密码。");
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, Lifetime);
        try
        {
            var token = await Authenticate(password, linked.Token).ConfigureAwait(false);
            linked.Token.ThrowIfCancellationRequested();
            if (string.IsNullOrWhiteSpace(token) || token.Any(c => c < '!' || c > '~' || c == ';'))
                throw new PrivateSpaceException("网盘未签发有效的访问凭据，请在官方客户端确认。");
            grant = token;
            unlocked = true;
            life.CancelAfter(TimeSpan.FromMinutes(15));
        }
        catch { Lock(); throw; }
    }
    protected abstract Task<string> Authenticate(string password, CancellationToken ct);
    protected abstract Task<(CloudItem[] Items, bool More)> ListPage(string parent, int page, int offset, CancellationToken ct);
    protected abstract Task<string> DownloadUrl(string id, CancellationToken ct);
    protected abstract void Check(JsonElement response, string endpoint);
    protected const int PageSize = 100;
    protected static string? Text(JsonElement obj, string key) =>
        obj.TryGetProperty(key, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;
    protected static long Number(JsonElement obj, string key, long fallback = 0) =>
        obj.TryGetProperty(key, out var value) && long.TryParse(value.ToString(), out var n) ? n : fallback;
    protected PrivateSpaceException Refused(string reason, int? code = null)
    {
        if (unlocked && !Lifetime.IsCancellationRequested)
        {
            LockReason = reason;
            life.Cancel();
        }
        return new PrivateSpaceException(reason, code);
    }

    // The challenge response can rotate cookies even when its business code is -20.
    // Never let a cookie from that response serve as proof of successful verification.
    protected async Task<HttpResponseMessage> SendFirstParty(HttpRequestMessage req, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var uri = req.RequestUri!;
        if (uri.Scheme != "https" || !uri.IsDefaultPort || uri.UserInfo != "" ||
            (provider == PanProvider.Baidu ? uri.Host != "pan.baidu.com" :
                uri.Host is not ("drive.quark.cn" or "drive-m.quark.cn"))) throw new InvalidOperationException();
        var session = baiduSession;
        if (provider == PanProvider.Baidu)
        {
            ObjectDisposedException.ThrowIf(session == null, this);
            var cookies = session.GetCookies(uri).Cast<Cookie>().Where(c =>
                !c.Name.Equals("SBOXTKN", StringComparison.OrdinalIgnoreCase));
            if (uri.AbsolutePath == "/genimage")
            {
                // Only cookies established in this flow are needed for the verification image.
                var originalNames = cookie.Split(';', StringSplitOptions.TrimEntries)
                    .Select(pair => pair.Split('=', 2)[0]).ToHashSet(StringComparer.OrdinalIgnoreCase);
                cookies = cookies.Where(c => !originalNames.Contains(c.Name));
            }
            var value = string.Join("; ", cookies.Select(c => c.Name + "=" + c.Value));
            if (unlocked && uri.AbsolutePath != "/genimage") value += "; SBOXTKN=" + grant;
            if (value.Length != 0) req.Headers.Add("Cookie", value);
        }
        else
        {
            req.Headers.Add("Cookie", cookie);
            if (unlocked) req.Headers.Add("X-U-Drive-Secret-Auth", grant);
        }
        req.Headers.Referrer = new Uri(referer);
        req.Headers.Add("User-Agent", PanHttp.BrowserUa);
        var response = await http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
        if (session != null && response.IsSuccessStatusCode && response.Headers.TryGetValues("Set-Cookie", out var updates))
        {
            foreach (var update in updates)
            {
                if (update.TrimStart().StartsWith("SBOXTKN=", StringComparison.OrdinalIgnoreCase)) continue;
                try { session.SetCookies(uri, update); }
                catch (CookieException) { /* Ignore malformed optional cookies without exposing their contents. */ }
            }
        }
        return response;
    }

    // Only provider API calls receive the secondary grant. Redirects are never followed here.
    protected async Task<JsonElement> Api(string address, CancellationToken ct,
        HttpContent? content = null, CookieContainer? issued = null)
    {
        ct.ThrowIfCancellationRequested();
        var uri = new Uri(address);
        using var req = new HttpRequestMessage(content == null ? HttpMethod.Get : HttpMethod.Post, uri) { Content = content };
        req.Headers.Add("Origin", new Uri(referer).GetLeftPart(UriPartial.Authority));
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(30));
        using var response = await SendFirstParty(req, timeout.Token).ConfigureAwait(false);
        if ((int)response.StatusCode is 401 or 403 or >= 300 and < 400)
            throw Refused(this is BaiduPrivateDrive baidu && !unlocked
                ? $"百度 · {baidu.Step}（HTTP {(int)response.StatusCode}）请求被拒绝或跳转，已停止验证。"
                : "网盘拒绝本次访问，请在官方客户端确认账号和安全验证。");
        response.EnsureSuccessStatusCode();
        await response.Content.LoadIntoBufferAsync(8 * 1024 * 1024, timeout.Token).ConfigureAwait(false);
        using var doc = JsonDocument.Parse(await response.Content.ReadAsByteArrayAsync(timeout.Token).ConfigureAwait(false));
        ct.ThrowIfCancellationRequested();
        Check(doc.RootElement, uri.AbsolutePath);
        if (issued != null && response.Headers.TryGetValues("Set-Cookie", out var headers))
            foreach (var h in headers)
                if (h.StartsWith("SBOXTKN=", StringComparison.OrdinalIgnoreCase)) issued.SetCookies(uri, h);
        return doc.RootElement.Clone();
    }

    protected override async IAsyncEnumerable<CloudItem> Children(string id, [EnumeratorCancellation] CancellationToken ct,
        bool listing = false)
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, Lifetime);
        ct = linked.Token;
        ct.ThrowIfCancellationRequested();
        if (!unlocked || (id != Root && (!entries.TryGetValue(id, out var parent) || !parent.Folder)))
            throw new InvalidOperationException();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        for (int page = 0; ; page++)
        {
            var (items, more) = await ListPage(id, page, seen.Count, ct).ConfigureAwait(false);
            ct.ThrowIfCancellationRequested();
            bool advanced = false;
            foreach (var item in items)
            {
                ct.ThrowIfCancellationRequested();
                if (string.IsNullOrWhiteSpace(item.Id) || item.Id == Root || item.Id == id ||
                    item.Name is "" or "." or ".." || item.Name.IndexOfAny(['/', '\\', '\0']) >= 0)
                    throw new InvalidDataException();
                if (!seen.Add(item.Id)) continue;
                advanced = true;
                if (item.Folder || (!listing && Photo.Supported(item.Name))) entries[item.Id] = item;
                yield return item;
            }
            if (!more) yield break;
            if (!advanced) throw new InvalidDataException();
        }
    }

    CloudItem FileFor(Photo p)
    {
        Lifetime.ThrowIfCancellationRequested();
        if (!unlocked || p.Blob == null || !entries.TryGetValue(p.Blob, out var item) || item.Folder)
            throw new InvalidOperationException();
        return item;
    }
    Dictionary<string, string> MediaHeaders(string url)
    {
        var headers = new Dictionary<string, string> { ["Referer"] = referer, ["User-Agent"] =
            provider == PanProvider.Baidu ? PanHttp.BaiduNetdiskUa : PanHttp.BrowserUa };
        // Signed CDN URLs do not need the private grant or a copy of the account session.
        var uri = new Uri(url);
        if (provider == PanProvider.Baidu && Trusted(uri, ["pan.baidu.com", "baidupcs.com"])) headers["Cookie"] = cookie;
        if (provider == PanProvider.Quark && Trusted(uri, ["quark.cn"])) headers["Cookie"] = cookie;
        return headers;
    }
    public override async Task<byte[]> Read(Photo photo, bool small, CancellationToken ct)
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, Lifetime);
        ct = linked.Token;
        var file = FileFor(photo);
        if (small && !string.IsNullOrEmpty(file.Thumbnail))
        {
            try { return await Fetch(file.Thumbnail, ct, domains, maxBytes: 5 * 1024 * 1024).ConfigureAwait(false); }
            catch (Exception) when (!ct.IsCancellationRequested) { }
        }
        if (photo.IsVideo || file.Size > (small ? 4 : 100) * 1024 * 1024 || (small && file.Size <= 0))
            throw new IOException("没有可用的缩略图或文件过大。");
        var url = await DownloadUrl(file.Id, ct).ConfigureAwait(false);
        return await Fetch(url, ct, domains, MediaHeaders(url), (small ? 4 : 100) * 1024 * 1024).ConfigureAwait(false);
    }

    public Task<RangeVideoStream> OpenVideo(Photo photo, CancellationToken ct, Action<int>? received = null)
    {
        var file = FileFor(photo);
        string? link = null;
        return RangeVideoStream.Open(file.Size, async (start, end, token) =>
        {
            link ??= await DownloadUrl(file.Id, token).ConfigureAwait(false);
            return await OpenResponse(link, token, domains, MediaHeaders(link), new(start, end)).ConfigureAwait(false);
        }, ct, received, session: Lifetime);
    }
    public override void Dispose()
    {
        Lock();
        life.Dispose();
        grant = cookie = "";
        baiduSession = null;
        entries.Clear();
        base.Dispose();
    }
}
