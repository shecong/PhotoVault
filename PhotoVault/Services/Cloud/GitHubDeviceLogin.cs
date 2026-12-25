using System.Net.Http.Json;
using System.Reflection;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace PhotoVault;

// Plain personal access tokens from older installations have no expiry metadata.
internal sealed class GitHubCredential(string token, string? refreshToken = null, DateTimeOffset? expiresAt = null)
{
    internal string Token { get; } = token;
    internal string? RefreshToken { get; } = refreshToken;
    internal DateTimeOffset? ExpiresAt { get; } = expiresAt;
    internal bool RefreshDue => RefreshToken != null && ExpiresAt <= DateTimeOffset.UtcNow.AddMinutes(2);
}

internal sealed class GitHubDeviceLogin(HttpClient? transport = null, Func<TimeSpan, CancellationToken, Task>? delay = null)
{
    internal static string ClientId { get; } = typeof(GitHubDeviceLogin).Assembly
        .GetCustomAttributes<AssemblyMetadataAttribute>().Single(x => x.Key == "GitHubClientId").Value!;
    internal const string VerificationUrl = "https://github.com/login/device";
    static readonly HttpClient shared = new(new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false })
    {
        Timeout = TimeSpan.FromSeconds(35)
    };

    async Task<JsonElement> Post(string path, Dictionary<string, string> fields, CancellationToken ct)
    {
        fields["client_id"] = ClientId;
        using var req = new HttpRequestMessage(HttpMethod.Post, "https://github.com/login/" + path)
        {
            Content = new FormUrlEncodedContent(fields)
        };
        req.Headers.Accept.ParseAdd("application/json");
        req.Headers.UserAgent.ParseAdd("PhotoVault/" + GitHubReleases.Current);
        using var res = await (transport ?? shared).SendAsync(req, ct).ConfigureAwait(false);
        if ((int)res.StatusCode == 429) throw new InvalidOperationException("登录请求过多，请稍后再试。");
        if (!res.IsSuccessStatusCode) throw new HttpRequestException($"GitHub 登录服务暂时不可用（{(int)res.StatusCode}）。");
        return await res.Content.ReadFromJsonAsync<JsonElement>(ct).ConfigureAwait(false);
    }

    static string? Value(JsonElement json, string key) =>
        json.TryGetProperty(key, out var field) && field.ValueKind == JsonValueKind.String ? field.GetString() : null;

    static int Seconds(JsonElement json, string key, int fallback) =>
        json.TryGetProperty(key, out var field) && field.TryGetInt32(out int n) && n > 0 ? n : fallback;

    static Exception Failure(string? error) => new InvalidOperationException(error switch
    {
        "access_denied" => "已取消 GitHub 授权。",
        "expired_token" or "incorrect_device_code" => "设备码已失效，请重新登录。",
        "bad_refresh_token" => "GitHub 登录已过期或被撤销，请重新登录。",
        "device_flow_disabled" or "incorrect_client_credentials" => "应用的设备登录暂不可用，请改用令牌登录。",
        _ => "GitHub 未能完成登录，请稍后重试。"
    });

    static GitHubCredential Parse(JsonElement json)
    {
        var token = Value(json, "access_token");
        if (string.IsNullOrWhiteSpace(token)) throw Failure(Value(json, "error"));
        var refresh = Value(json, "refresh_token");
        int seconds = Seconds(json, "expires_in", 0);
        return new(token, refresh, seconds == 0 ? null : DateTimeOffset.UtcNow.AddSeconds(seconds));
    }

    internal async Task<GitHubCredential> Login(Func<string, Task> present, CancellationToken ct)
    {
        var challenge = await Post("device/code", new() { ["scope"] = "repo" }, ct);
        var userCode = Value(challenge, "user_code");
        var deviceCode = Value(challenge, "device_code");
        if (string.IsNullOrWhiteSpace(deviceCode) || userCode == null ||
            !Regex.IsMatch(userCode, @"\A[A-Z0-9]{4}-[A-Z0-9]{4}\z") ||
            Value(challenge, "verification_uri") != VerificationUrl)
            throw Failure(Value(challenge, "error"));

        int interval = Seconds(challenge, "interval", 5);
        var deadline = DateTimeOffset.UtcNow.AddSeconds(Seconds(challenge, "expires_in", 900));
        ct.ThrowIfCancellationRequested();
        // Only the short user-facing code is displayed. The device credential stays in this method.
        await present(userCode);
        while (DateTimeOffset.UtcNow < deadline)
        {
            await (delay ?? Task.Delay)(TimeSpan.FromSeconds(interval), ct);
            ct.ThrowIfCancellationRequested();
            if (DateTimeOffset.UtcNow >= deadline) break;
            var result = await Post("oauth/access_token", new()
            {
                ["device_code"] = deviceCode,
                ["grant_type"] = "urn:ietf:params:oauth:grant-type:device_code"
            }, ct);
            switch (Value(result, "error"))
            {
                case "authorization_pending": continue;
                case "slow_down": interval = Math.Max(interval + 5, Seconds(result, "interval", 0)); continue;
                default: return Parse(result);
            }
        }
        throw Failure("expired_token");
    }

    internal async Task<GitHubCredential> Refresh(string refreshToken)
    {
        // Rotation invalidates the old pair. Complete it even if the initiating thumbnail is cancelled.
        var json = await Post("oauth/access_token", new()
        {
            ["grant_type"] = "refresh_token",
            ["refresh_token"] = refreshToken
        }, CancellationToken.None).ConfigureAwait(false);
        return Parse(json);
    }
}
