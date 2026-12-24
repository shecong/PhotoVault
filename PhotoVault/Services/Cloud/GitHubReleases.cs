using System.Text.Json;
using System.Text.RegularExpressions;

namespace PhotoVault;

sealed class GitHubReleases(string directory)
{
    readonly string path = Path.Combine(directory, "release-repository.txt");
    static readonly HttpClient http = new(new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false })
        { Timeout = TimeSpan.FromSeconds(15), MaxResponseContentBufferSize = 4 * 1024 * 1024 };
    public static Version Current { get; } = Version.Parse(typeof(GitHubReleases).Assembly.GetName().Version!.ToString(3));
    public record Release(Version Version, string Page);

    public static string Normalize(string input)
    {
        var value = input.Trim();
        if (value.Length == 0) return "";
        var match = Regex.Match(value, @"\A(?:https://github\.com/)?([a-z0-9][a-z0-9-]{0,38})/([a-z0-9_.-]{1,100}?)(?:\.git)?(?:/releases)?/?\z",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        if (!match.Success || match.Groups[2].Value is "." or "..")
            throw new FormatException("请填写 GitHub 公开仓库地址或“所有者/仓库名”。");
        return match.Groups[1].Value + "/" + match.Groups[2].Value;
    }

    public string Read() => File.Exists(path) ? Normalize(File.ReadAllText(path)) : "";
    public string Save(string input)
    {
        string repo = Normalize(input);
        if (repo == "") { File.Delete(path); return ""; }
        Directory.CreateDirectory(directory);
        File.WriteAllText(path, repo);
        return repo;
    }

    public async Task<Release> Latest(CancellationToken ct, HttpClient? transport = null)
    {
        var repo = Read();
        if (repo.Length == 0) throw new InvalidOperationException("请先配置发布仓库。");
        using var message = new HttpRequestMessage(HttpMethod.Get, $"https://api.github.com/repos/{repo}/releases/latest");
        message.Headers.UserAgent.ParseAdd("PhotoVault/" + Current);
        message.Headers.Accept.ParseAdd("application/vnd.github+json");
        using var response = await (transport ?? http).SendAsync(message, ct);
        if ((int)response.StatusCode == 404) throw new InvalidOperationException("未找到公开仓库或正式发布版本，请检查更新源。");
        if ((int)response.StatusCode is 403 or 429) throw new InvalidOperationException("GitHub 暂时限制了请求，请稍后再试。");
        response.EnsureSuccessStatusCode();
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct));
        var root = json.RootElement;
        if (root.GetProperty("draft").GetBoolean() || root.GetProperty("prerelease").GetBoolean())
            throw new InvalidOperationException("尚未找到正式发布版本。");
        string tag = root.GetProperty("tag_name").GetString() ?? "";
        if (!Regex.IsMatch(tag, @"\A[vV]?[0-9]+\.[0-9]+\.[0-9]+\z") ||
            !Version.TryParse(tag.TrimStart('v','V'), out var version))
            throw new FormatException("无法识别版本标签，请使用 v1.9.0 这样的版本号。");
        return new(version, $"https://github.com/{repo}/releases/tag/{tag}");
    }
}
