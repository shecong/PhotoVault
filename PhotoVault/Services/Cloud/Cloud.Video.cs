namespace PhotoVault;

sealed partial class Cloud
{
    readonly RecentImages covers = new();

    async Task<HttpResponseMessage> MediaResponse(Library repo, string sha, CancellationToken ct,
        (long Start, long End)? range = null)
    {
        if (!repo.Private && (Anonymous || snapshot?.Repository == repo.Name))
        {
            try { return await Send(PublicUrl(repo, sha), ct, range: range).ConfigureAwait(false); }
            catch (Exception) when (!Anonymous && !ct.IsCancellationRequested) { }
        }
        if (Anonymous) throw new InvalidOperationException("请先登录。");
        return await Send(Root(repo) + "git/blobs/" + sha, ct, raw: true, range: range).ConfigureAwait(false);
    }

    // A private blob endpoint may ignore Range. Resolve a temporary raw URL per stream,
    // verify the revision, and never send the API credential to the media host.
    Func<long, long, CancellationToken, Task<HttpResponseMessage>> VideoReader(Library repo, Photo video)
    {
        string? url = null;
        bool resolve = repo.Private && !Anonymous && video.Size > 1024 * 1024;
        return async (start, end, ct) =>
        {
            bool refresh = url != null;
            while (resolve)
            {
                url ??= await PrivateVideoUrl(repo, video, ct).ConfigureAwait(false);
                if (url == null) { resolve = false; break; }
                try { return await Send(url, ct, range: (start, end)).ConfigureAwait(false); }
                catch (Exception) when (!ct.IsCancellationRequested)
                {
                    // A cached link may expire while paused. Refresh it at most once per range.
                    url = null;
                    resolve = refresh;
                    refresh = false;
                }
            }
            return await MediaResponse(repo, video.Blob!, ct, (start, end)).ConfigureAwait(false);
        };
    }

    async Task<string?> PrivateVideoUrl(Library repo, Photo video, CancellationToken ct)
    {
        var parts = video.Path.Split('/');
        if (parts.Any(p => p is "" or "." or "..")) return null;
        try
        {
            var path = string.Join("/", parts.Select(Uri.EscapeDataString));
            var info = await Api(Root(repo) + "contents/" + path + "?ref=" + Uri.EscapeDataString(repo.Branch),
                ct, metadata: true).ConfigureAwait(false);
            if (Sha(info) == video.Blob && info.TryGetProperty("download_url", out var raw) &&
                raw.GetString() is { } value && value.StartsWith(RawRoot + repo.Name + "/", StringComparison.Ordinal))
                return value;
        }
        catch (Exception) when (!ct.IsCancellationRequested) { /* Fall back to the pinned blob. */ }
        return null;
    }

    internal Task<RangeVideoStream> OpenVideo(Library repo, Photo file, CancellationToken ct, Action<int> received)
    {
        if (!file.IsVideo || file.Blob == null || file.Size is <= 0 or > 100 * 1024 * 1024)
            throw new InvalidDataException("视频不在预览范围内。");
        return RangeVideoStream.Open(file.Size, VideoReader(repo, file), ct, received, bufferSequential: true);
    }

    // Reuse a completed sequential buffer or a saved original for files with a trailing MP4 index.
    internal Task<byte[]> CachePlayedVideo(Library repo, Photo video, Stream stream, CancellationToken ct) =>
        covers.Get(repo.Name + "/" + video.Blob, async token =>
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
            timeout.CancelAfter(TimeSpan.FromSeconds(6));
            return await VideoFrame.Capture(stream, timeout).ConfigureAwait(false);
        }, ct);

    internal async Task<byte[]> VideoThumbnail(Library repo, Photo video, CancellationToken ct)
    {
        if (video.Thumb is { } thumbnail)
        {
            try { return await Read(repo, thumbnail, ct).ConfigureAwait(false); }
            catch (Exception e) when (e is not OperationCanceledException && !ct.IsCancellationRequested) { }
        }
        if (video.Blob is not { } sha || video.Size is <= 0 or > 100 * 1024 * 1024)
            throw new InvalidDataException("视频大小超出封面预览范围。");

        return await covers.Get(repo.Name + "/" + sha, async token =>
        {
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
            deadline.CancelAfter(TimeSpan.FromSeconds(18));
            var read = VideoReader(repo, video);
            int remaining = 8 * 1024 * 1024;
            using var stream = await RangeVideoStream.Open(video.Size, (start, end, cancel) =>
            {
                if (remaining <= 0) throw new IOException("视频封面读取已达到流量上限。");
                return read(start, end, cancel);
            }, deadline.Token, count =>
            {
                if ((remaining -= count) < 0) throw new IOException("视频封面读取已达到流量上限。");
            }).ConfigureAwait(false);
            return await VideoFrame.Capture(stream, deadline).ConfigureAwait(false);
        }, ct).ConfigureAwait(false);
    }
}
