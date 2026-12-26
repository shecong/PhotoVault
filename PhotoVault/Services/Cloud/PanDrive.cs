using Pandre.Core;
using Pandre.Core.Baidu;
using Pandre.Core.Quark;

namespace PhotoVault;

sealed partial class PanDrive : Drive
{
    readonly IPanClient client;
    readonly CancellationTokenSource accountLife = new();
    public PrivateDrive CreatePrivate(CancellationToken cloudLife)
    {
        var cookie = client.ExportCookie();
        if (string.IsNullOrWhiteSpace(cookie)) throw new PrivateSpaceException("请先重新扫码登录网盘。");
        return PrivateDrive.Create(client.Provider, cookie, accountLife.Token, cloudLife);
    }
    readonly System.Collections.Concurrent.ConcurrentDictionary<string, PanFile> entries = new();
    readonly string[] domains;
    RecentImages thumbnails = new();
    RecentImages originals = new();
    readonly System.Collections.Concurrent.ConcurrentDictionary<string, byte> restored = new();
    readonly SemaphoreSlim fallback = new(3);
    protected override string Root => "";
    public PanDrive(PanCredential credential) : this(credential.Provider == PanProvider.Baidu ? new BaiduPanClient() : new QuarkPanClient())
    {
        IndexScope = credential.ObtainedAt.UtcTicks.ToString();
        client.Attach(credential);
    }
    internal PanDrive(IPanClient client, HttpMessageHandler? handler = null, string? indexScope = null) : base(handler)
    {
        this.client = client;
        if (indexScope != null) IndexScope = indexScope;
        domains = MediaDomains(client.Provider);
    }
    internal static string[] MediaDomains(PanProvider provider) => provider == PanProvider.Baidu
        ? ["baidu.com", "baidupcs.com", "bdstatic.com", "bcebos.com", "baidubce.com"]
        : ["quark.cn", "uc.cn", "alicdn.com", "aliyuncs.com", "quarkdrive.com", "quarkcdn.com"];
    internal async Task<bool> LoginExpired(CancellationToken ct)
    {
        try { await client.GetAccountAsync(ct).ConfigureAwait(false); return false; }
        catch (PanException ex) when (ex.IsAuthExpired) { return true; }
        catch (HttpRequestException ex) when (ex.StatusCode == System.Net.HttpStatusCode.Unauthorized) { return true; }
        catch (Exception) { return false; }
    }

    public override void Dispose()
    {
        if (accountLife.IsCancellationRequested) return;
        accountLife.Cancel();
        accountLife.Dispose();
        thumbnails.Dispose(); originals.Dispose(); client.Dispose(); entries.Clear(); base.Dispose();
    }
    public override void ClearMemory()
    {
        thumbnails.Dispose(); originals.Dispose();
        thumbnails = new(); originals = new();
        entries.Clear(); restored.Clear();
    }
    public override void Restore(Photo p)
    {
        restored[p.Blob!] = 1;
        entries[p.Blob!] = new(p.Blob!, "/" + p.Path, p.Name, p.Size, false,
            p.Date == default ? null : new DateTimeOffset(p.Date), p.Thumb, client.Provider);
    }
    public override void Restore(ScanFolder folder)
    {
        if (folder.Id == Root) return;
        var path = "/" + folder.Path.TrimEnd('/');
        entries[folder.Id] = new(folder.Id, path, Path.GetFileName(path), 0, true, null, null, client.Provider);
    }
    protected override async IAsyncEnumerable<CloudItem> Children(string id, [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct, bool listing = false)
    {
        await foreach (var file in client.EnumerateAsync(id == Root ? null : entries[id], ct))
        {
            ct.ThrowIfCancellationRequested();
            if (file.IsDirectory && (client.Provider == PanProvider.Baidu
                ? file.Path.TrimEnd('/') == BaiduPrivateDrive.HiddenRoot : file.Id == QuarkPrivateDrive.SecretRoot)) continue;
            if (!listing && !file.IsDirectory && !Photo.Supported(file.Name)) continue;
            if (file.IsDirectory || !listing) entries[file.Id] = file;
            if (!listing) restored.TryRemove(file.Id, out _);
            yield return new(file.Id, file.Name, file.IsDirectory, file.Size, file.ModifiedAt?.ToUnixTimeMilliseconds() ?? 0, file.ThumbnailUrl);
        }
    }
    public override Task<byte[]?> ThumbnailOnly(Photo photo, CancellationToken ct) =>
        GetThumbnail(photo, 2 * 1024 * 1024, ct);

    async Task<byte[]?> GetThumbnail(Photo photo, int maxBytes, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var file = MediaFile(photo);
        if (string.IsNullOrWhiteSpace(file.ThumbnailUrl)) return Cache?.Thumbnail(photo);
        return await thumbnails.Get(file.Id + "/" + file.ModifiedAt?.UtcTicks + "/" + file.Size, async token =>
        {
            if (Cache?.Thumbnail(photo) is byte[] local) return local;
            var bytes = await Fetch(file.ThumbnailUrl, token, domains, maxBytes: maxBytes).ConfigureAwait(false);
            if (Cache != null)
            {
                var small = Images.Encode(bytes, default).Item1;
                token.ThrowIfCancellationRequested();
                Cache.Thumbnail(photo, small);
            }
            return bytes;
        }, ct).ConfigureAwait(false);
    }
    public override async Task<byte[]> Read(Photo photo, bool small, CancellationToken ct)
    {
        var file = MediaFile(photo);
        if (small)
        {
            try { if (await GetThumbnail(photo, 100 * 1024 * 1024, ct) is byte[] bytes) return bytes; }
            catch (Exception) when (!ct.IsCancellationRequested) { }
            if (photo.IsVideo || restored.ContainsKey(file.Id)) throw new IOException("缩略图不可用，请刷新图库。");
        }
        if (file.Size > 100 * 1024 * 1024) throw new Exception("文件超过原图预览上限 100 MiB。");
        try
        {
            var data = await originals.Get(file.Id + "/" + file.ModifiedAt?.UtcTicks + "/" + file.Size, async token =>
            {
                if (small) await fallback.WaitAsync(token).ConfigureAwait(false);
                try
                {
                    var result = await client.GetDownloadLinksAsync([file], token).ConfigureAwait(false);
                    var link = result.FirstOrDefault(l => l.File.Id == file.Id) ?? throw new Exception("未获得原图读取权限。");
                    return await Fetch(link.Url, token, domains, link.Headers).ConfigureAwait(false);
                }
                finally { if (small) fallback.Release(); }
            }, ct).ConfigureAwait(false);
            if (small && Cache != null) Cache.Thumbnail(photo, Images.Encode(data, default).Item1);
            return data;
        }
        catch (PanException e) when (e.IsAuthExpired) { throw new Exception("登录已失效，请重新扫码。"); }
        catch (Exception) when (!ct.IsCancellationRequested) { throw new Exception("暂时无法获取原图，请刷新后重试。"); }
    }

    public Task<RangeVideoStream> OpenVideo(Photo photo, CancellationToken ct, Action<int>? received = null)
    {
        var file = MediaFile(photo);
        PanDownloadLink? link = null;
        return RangeVideoStream.Open(file.Size, async (start, end, token) =>
        {
            for (int attempt = 0; ; attempt++)
            {
                if (link == null || link.ExpiresAt <= DateTimeOffset.UtcNow.AddSeconds(10))
                {
                    var links = await client.GetDownloadLinksAsync([file], token).ConfigureAwait(false);
                    link = links.First(x => x.File.Id == file.Id);
                }
                try
                {
                    return await OpenResponse(link.Url, token, domains, link.Headers, new(start, end)).ConfigureAwait(false);
                }
                catch (HttpRequestException e) when (attempt == 0 && (int?)e.StatusCode is 401 or 403 or 410)
                {
                    link = null;
                }
            }
        }, ct, received);
    }

    public async Task DownloadOriginal(Photo photo, Stream output, IProgress<long> progress, CancellationToken ct)
    {
        var file = MediaFile(photo);
        var links = await client.GetDownloadLinksAsync([file], ct).ConfigureAwait(false);
        var link = links.First(l => l.File.Id == file.Id);
        await ReadResponse(link.Url, ct, domains, link.Headers, async content =>
        {
            if (content.Headers.ContentType?.MediaType is "text/html" or "application/json") throw new InvalidDataException();
            using var input = await content.ReadAsStreamAsync(ct);
            byte[] buffer = new byte[131072];
            long total = 0, last = 0;
            int read;
            while ((read = await input.ReadAsync(buffer, ct)) > 0)
            {
                total += read;
                if (file.Size > 0 && total > file.Size) throw new IOException();
                await output.WriteAsync(buffer.AsMemory(0, read), ct);
                if (total - last >= 1048576) progress.Report(last = total);
            }
            if (total == 0 || (file.Size > 0 && total != file.Size)) throw new IOException();
            return total;
        }).ConfigureAwait(false);
    }
}
