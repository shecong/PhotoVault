namespace PhotoVault;

abstract class Drive : IDisposable
{
    public string IndexScope { get; protected set; } = Guid.NewGuid().ToString();
    protected readonly HttpClient http;
    protected Drive(HttpMessageHandler? handler = null)
    {
        http = new(handler ?? new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false });
    }
    public DriveCache? Cache { get; set; }
    public virtual void Restore(Photo photo) { }
    public virtual void Restore(ScanFolder folder) { }
    public virtual void ClearMemory() { }
    public virtual void Dispose() { Cache?.Dispose(); http.Dispose(); }
    protected abstract string Root { get; }
    protected abstract IAsyncEnumerable<CloudItem> Children(string id, CancellationToken ct, bool listing = false);
    public abstract Task<byte[]> Read(Photo photo, bool small, CancellationToken ct);
    // Indexing must never use Read(small: true), which can fall back to originals.
    public virtual Task<byte[]?> ThumbnailOnly(Photo photo, CancellationToken ct) => Task.FromResult<byte[]?>(null);
    public ScanFolder Top => new(Root, "");
    public async Task<FolderListing> Folders(ScanFolder parent, CancellationToken ct)
    {
        var result = new List<ScanFolder>();
        var media = MediaKind.None;
        await foreach (var item in Children(parent.Id, ct, listing: true))
        {
            ct.ThrowIfCancellationRequested();
            if (!item.Folder)
            {
                media |= Photo.VideoFile(item.Name) ? MediaKind.Video : Path.GetExtension(item.Name).ToLowerInvariant() switch
                {
                    ".heic" or ".heif" or ".webp" or ".avif" or ".tif" or ".tiff" or ".dng" or ".raw"
                        or ".cr2" or ".cr3" or ".nef" or ".arw" or ".raf" => MediaKind.Photo,
                    _ => Photo.Supported(item.Name) ? MediaKind.Photo : MediaKind.None
                };
                continue;
            }
            if (item.Id != parent.Id && item.Id.Length > 0)
                result.Add(new(item.Id, parent.Path + item.Name + "/"));
        }
        return new(result, media);
    }
    public async IAsyncEnumerable<Photo> Scan(ScanFolder start, bool recursive, Action<int> progress,
        [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct)
    {
        var queue = new Queue<ScanFolder>();
        queue.Enqueue(start);
        var seen = new HashSet<string> { start.Id };
        int dirs = 0;
        while (queue.TryDequeue(out var dir))
        {
            ct.ThrowIfCancellationRequested();
            progress(++dirs);
            await foreach (var item in Children(dir.Id, ct))
            {
                ct.ThrowIfCancellationRequested();
                if (item.Id == "" || !seen.Add(item.Id)) continue;
                var path = dir.Path + item.Name;
                if (item.Folder)
                {
                    if (recursive) queue.Enqueue(new(item.Id, path + "/"));
                    continue;
                }
                if (!Photo.Supported(path)) continue;
                var time = item.Modified > 0 ? DateTimeOffset.FromUnixTimeMilliseconds(item.Modified).LocalDateTime : default;
                yield return new Photo(path, item.Size, time, item.Id, item.Thumbnail);
            }
        }
    }
    protected static bool Trusted(Uri uri, string[] domains, IReadOnlyDictionary<string, string>? headers = null) => uri.Scheme == "https" && uri.IsDefaultPort && domains.Any(d => uri.IdnHost == d || uri.IdnHost.EndsWith("." + d, StringComparison.OrdinalIgnoreCase));
    protected Task<byte[]> Fetch(string address, CancellationToken ct, string[] domains, IReadOnlyDictionary<string, string>? headers = null, int maxBytes = 100 * 1024 * 1024)
        => ReadResponse(address, ct, domains, headers, async content =>
        {
            await content.LoadIntoBufferAsync(maxBytes, ct);
            var data = await content.ReadAsByteArrayAsync(ct);
            if (data.Length == 0 || data[0] == '{' || data[0] == '<') throw new Exception("图片链接已失效，请刷新图库。");
            return data;
        });

    protected async Task<T> ReadResponse<T>(string address, CancellationToken ct, string[] domains,
        IReadOnlyDictionary<string, string>? headers, Func<HttpContent, Task<T>> read)
    {
        using var response = await OpenResponse(address, ct, domains, headers).ConfigureAwait(false);
        return await read(response.Content).ConfigureAwait(false);
    }

    protected async Task<HttpResponseMessage> OpenResponse(string address, CancellationToken ct, string[] domains,
        IReadOnlyDictionary<string, string>? headers, System.Net.Http.Headers.RangeHeaderValue? range = null)
    {
        var uri = new Uri(address);
        if (uri.Scheme == "http" && uri.IsDefaultPort) uri = new UriBuilder(uri) { Scheme = "https", Port = -1 }.Uri;
        string[] sessionDomains = domains[0] == "baidu.com" ? ["baidu.com", "baidupcs.com"] : ["quark.cn", "uc.cn"];
        for (int i = 0; i < 6 && Trusted(uri, domains); i++)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, uri);
            if (range != null) request.Headers.Range = range;
            if (headers != null)
            {
                foreach (var pair in headers)
                {
                    if (pair.Key == "User-Agent" || pair.Key == "Referer" || (i == 0 && pair.Key == "Cookie" && Trusted(uri, sessionDomains)))
                        request.Headers.TryAddWithoutValidation(pair.Key, pair.Value);
                }
            }
            var res = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
            if ((int)res.StatusCode is >= 300 and < 400 && res.Headers.Location is Uri next) { res.Dispose(); uri = new Uri(uri, next); continue; }
            try { return res.EnsureSuccessStatusCode(); }
            catch { res.Dispose(); throw; }
        }
        throw new Exception("无法验证媒体地址。");
    }
}
