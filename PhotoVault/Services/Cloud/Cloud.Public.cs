using System.Text.RegularExpressions;

namespace PhotoVault;

sealed partial class Cloud
{
    const string RawRoot = "https://raw.githubusercontent.com/";
    public bool Anonymous => credential == null;
    public static Cloud Public(HttpMessageHandler? transport = null) => new(transport);

    sealed record Quota(int Remaining, int Limit, DateTimeOffset? Reset);
    volatile Quota? quota;
    internal string GuestStatus
    {
        get
        {
            var q = quota;
            if (q == null) return "免登录只读   ·   同一出口 IP 每小时通常可请求 60 次 API";
            if (q.Remaining == 0) return LimitNotice(q);
            return $"免登录只读   ·   API 剩余 {q.Remaining}/{q.Limit} 次（同一出口 IP 共享）";
        }
    }

    static string LimitNotice(Quota q)
    {
        string when = q.Reset is { } t && t > DateTimeOffset.Now ? $"预计 {t.ToLocalTime():HH:mm} 恢复" : "请稍后刷新";
        return $"免登录 API 额度已用完，{when}。也可在「我的仓库」登录后使用账号额度。";
    }

    string? ReadQuota(HttpResponseMessage response)
    {
        long? Header(string name) => response.Headers.TryGetValues(name, out var values) &&
            long.TryParse(values.FirstOrDefault(), out long value) ? value : null;
        if (Header("X-RateLimit-Remaining") is >= 0 and <= int.MaxValue and var left)
        {
            DateTimeOffset? reset = Header("X-RateLimit-Reset") is > 0 and < 253402300800 and var seconds
                ? DateTimeOffset.FromUnixTimeSeconds(seconds) : null;
            quota = new((int)left, (int)(Header("X-RateLimit-Limit") ?? 60), reset);
            if (left == 0) return LimitNotice(quota);
        }
        if (response.Headers.RetryAfter?.Delta is { } wait)
            return $"GitHub 暂时限流，请在 {Math.Ceiling(wait.TotalSeconds)} 秒后重试。";
        return null;
    }

    // A guest client is scoped to one repository. Keep each file bound to the scanned revision.
    sealed record PublicSnapshot(string Repository, string Revision, Dictionary<string, string> Paths);
    volatile PublicSnapshot? snapshot;

    internal static string RepositoryName(string input)
    {
        var repo = GitHubReleases.Normalize(input);
        if (repo.Length == 0) throw new FormatException("请输入公开仓库地址，例如 owner/photos。");
        return repo;
    }

    public async Task<Library> OpenPublic(string input, CancellationToken ct)
    {
        var name = RepositoryName(input);
        var repo = Parse(await Api("repos/" + name, ct));
        if (repo.Private || !name.Equals(repo.Name, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("无法确认公开仓库，请核对仓库地址。");
        return repo;
    }

    void IndexPublicFiles(Library repo, string revision, Dictionary<string, (string sha, long size)> files)
    {
        if (!Regex.IsMatch(revision, @"\A[0-9a-f]{40}\z") || RepositoryName(repo.Name) != repo.Name)
            throw new InvalidDataException("公开仓库版本信息无效。");
        var paths = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (path, file) in files)
            paths.TryAdd(file.sha, path);
        snapshot = new(repo.Name, revision, paths);
    }

    string PublicUrl(Library repo, string sha)
    {
        var current = snapshot;
        if (repo.Private || current == null || current.Repository != repo.Name || !current.Paths.TryGetValue(sha, out var path))
            throw new InvalidOperationException("文件已变更，请刷新公开图库。");
        var parts = path.Split('/');
        if (parts.Any(part => part is "" or "." or "..")) throw new InvalidDataException("仓库文件路径无效。");
        return $"{RawRoot}{current.Repository}/{current.Revision}/" + string.Join("/", parts.Select(Uri.EscapeDataString));
    }
}
