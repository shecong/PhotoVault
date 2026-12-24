using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Security.Cryptography;
using System.Text.RegularExpressions;

namespace PhotoVault;

sealed class Cloud : IDisposable
{
    readonly HttpClient http;
    public Cloud(string token, HttpMessageHandler? handler = null)
    {
        http = new(handler ?? new HttpClientHandler { AllowAutoRedirect = false }) { BaseAddress = new("https://api.github.com/"), Timeout = TimeSpan.FromMinutes(3) };
        http.DefaultRequestHeaders.UserAgent.ParseAdd("PhotoVault/1.0");
        http.DefaultRequestHeaders.Authorization = new("Bearer", token.Trim());
    }
    internal void Remember(GitHubSession store, string user, Library? repo) =>
        store.Save(http.DefaultRequestHeaders.Authorization!.Parameter!, user, repo);

    readonly RecentImages recent = new();
    public void Dispose() { recent.Dispose(); http.Dispose(); }

    public static async Task<string> Login(string id, Action<string> show, CancellationToken ct)
    {
        using var client = new HttpClient { BaseAddress = new("https://github.com/login/") };
        client.DefaultRequestHeaders.Accept.ParseAdd("application/json");
        async Task<JsonElement> Post(string path, Dictionary<string, string> fields)
        {
            using var response = await client.PostAsync(path, new FormUrlEncodedContent(fields), ct);
            response.EnsureSuccessStatusCode();
            return await response.Content.ReadFromJsonAsync<JsonElement>(ct);
        }
        var code = await Post("device/code", new() { ["client_id"] = id, ["scope"] = "repo" });
        if (!code.TryGetProperty("user_code", out var key)) throw new Exception("请确认 Client ID 正确，并启用 Device Flow。");
        show(key.GetString()!);
        int seconds = code.GetProperty("interval").GetInt32();
        var until = DateTime.UtcNow.AddSeconds(code.GetProperty("expires_in").GetInt32());
        while (DateTime.UtcNow < until)
        {
            await Task.Delay(seconds * 1000, ct);
            var r = await Post("oauth/access_token", new() { ["client_id"] = id, ["device_code"] = code.GetProperty("device_code").GetString()!, ["grant_type"] = "urn:ietf:params:oauth:grant-type:device_code" });
            if (r.TryGetProperty("access_token", out var token)) return token.GetString()!;
            switch (r.GetProperty("error").GetString())
            {
                case "authorization_pending": break;
                case "slow_down": seconds += 5; break;
                default: throw new Exception("授权已取消或过期，请重新登录。");
            }
        }
        throw new Exception("设备码已过期。");
    }

    async Task<HttpResponseMessage> Send(string path, CancellationToken ct, object? data = null, bool raw = false)
    {
        using var req = new HttpRequestMessage(data == null ? HttpMethod.Get : HttpMethod.Post, path);
        if (data != null) req.Content = JsonContent.Create(data);
        if (raw) req.Headers.Accept.ParseAdd("application/vnd.github.raw+json");
        var res = await http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct);
        if (res.IsSuccessStatusCode) return res;
        using (res)
        {
            string reason = (int)res.StatusCode switch
            {
                401 => "凭据无效或过期，请重新登录",
                403 or 429 => "权限不足或 GitHub 限流，请检查授权后稍后重试",
                404 => "仓库或文件不存在，或当前凭据无权访问",
                409 => "仓库为空或存在冲突，请初始化 README 后刷新",
                422 => "名称已被占用、分支受保护或远端已更新，请检查后刷新",
                _ => "GitHub 请求失败"
            };
            throw new Exception($"{reason} ({(int)res.StatusCode})");
        }
    }
    async Task<JsonElement> Api(string path, CancellationToken ct, object? data = null)
    {
        using var res = await Send(path, ct, data);
        return await res.Content.ReadFromJsonAsync<JsonElement>(ct);
    }
    public async Task<string> User(CancellationToken ct) => (await Api("user", ct)).GetProperty("login").GetString()!;
    static Library Parse(JsonElement e) => new(e.GetProperty("full_name").GetString()!, e.GetProperty("default_branch").GetString()!, e.GetProperty("private").GetBoolean());
    public async Task<List<Library>> Libraries(CancellationToken ct)
    {
        List<Library> libs = [];
        for (int page = 1; ; page++)
        {
            var list = await Api($"user/repos?per_page=100&sort=updated&page={page}", ct);
            libs.AddRange(list.EnumerateArray().Select(Parse));
            if (list.GetArrayLength() < 100) return libs;
        }
    }
    public async Task<Library> Create(string name, CancellationToken ct)
    {
        if (!Regex.IsMatch(name, @"^[\w.-]{1,100}$", RegexOptions.ECMAScript)) throw new Exception("请输入英文、数字、点、下划线或短横线组成的仓库名。");
        return Parse(await Api("user/repos", ct, new { name, @private = true, auto_init = true }));
    }
    static string Sha(JsonElement e) => e.GetProperty("sha").GetString()!;
    static string Root(Library lib) => "repos/" + lib.Name + "/";
    async Task<JsonElement> Head(Library lib, CancellationToken ct) => await Api(Root(lib) + "commits/" + Uri.EscapeDataString(lib.Branch), ct);
    static string Tree(JsonElement head) => Sha(head.GetProperty("commit").GetProperty("tree"));
    public async Task<List<Photo>> Scan(Library lib, CancellationToken ct)
    {
        return await ScanHead(lib, await Head(lib, ct), ct);
    }

    async Task<List<Photo>> ScanHead(Library lib, JsonElement head, CancellationToken ct)
    {
        Dictionary<string, (string sha, long size)> files = [];
        async Task Walk(string tree, string prefix, bool recursive)
        {
            var r = await Api(Root(lib) + "git/trees/" + tree + (recursive ? "?recursive=1" : ""), ct);
            if (r.GetProperty("truncated").GetBoolean())
            {
                if (!recursive) throw new Exception("目录过大，无法完整列出。");
                await Walk(tree, prefix, false); return;
            }
            foreach (var item in r.GetProperty("tree").EnumerateArray())
            {
                var path = prefix + item.GetProperty("path").GetString();
                var type = item.GetProperty("type").GetString();
                if (!recursive && type == "tree") await Walk(Sha(item), path + "/", false);
                if (type == "blob" && Photo.Supported(path)) files[path] = (Sha(item), item.GetProperty("size").GetInt64());
            }
        }
        await Walk(Tree(head), "", true);
        List<Photo> photos = [];
        foreach (var (path, entry) in files)
        {
            if (path.StartsWith("photovault/thumbs/")) continue;
            var parts = path.Split('/');
            DateTime date = default;
            string? thumb = null;
            if (parts.Length == 5 && parts[0] == "photovault" && parts[1] == "originals")
            {
                DateTime.TryParseExact(parts[2], "yyyyMMdd", null, System.Globalization.DateTimeStyles.None, out date);
                if (files.TryGetValue($"photovault/thumbs/{parts[3]}.jpg", out var t)) thumb = t.sha;
            }
            photos.Add(new(path, entry.size, date, entry.sha, thumb));
        }
        return photos;
    }
    public Task<byte[]> Read(Library lib, string sha, CancellationToken ct, IProgress<long>? progress = null) =>
        recent.Get(lib.Name + "/" + sha, token => Download(lib, sha, token, progress), ct);

    async Task<byte[]> Download(Library lib, string sha, CancellationToken ct, IProgress<long>? progress)
    {
        using var res = await Send(Root(lib) + "git/blobs/" + sha, ct, raw: true);
        const int limit = 100 * 1024 * 1024;
        if (progress != null)
        {
            if (res.Content.Headers.ContentLength > limit) throw new IOException("视频超过 100 MiB。");
            using var stream = await res.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
            using var buffer = new MemoryStream((int)(res.Content.Headers.ContentLength ?? 0));
            byte[] chunk = new byte[65536];
            int read;
            while ((read = await stream.ReadAsync(chunk, ct).ConfigureAwait(false)) > 0)
            {
                if (buffer.Length + read > limit) throw new IOException("视频超过 100 MiB。");
                buffer.Write(chunk, 0, read);
                progress.Report(buffer.Length);
            }
            return buffer.ToArray();
        }
        await res.Content.LoadIntoBufferAsync(limit, ct);
        return await res.Content.ReadAsByteArrayAsync(ct);
    }
    public async Task<int> Upload(Library lib, string[] paths, List<Photo> current, Action<string> status, CancellationToken ct)
    {
        var root = Root(lib);
        var fresh = Parse(await Api(root.TrimEnd('/'), ct));
        if (!fresh.Private || fresh.Branch != lib.Branch) throw new Exception("仅允许写入默认分支未变的私有仓库。");
        var head = await Head(lib, ct);
        var ids = current.Select(p => p.Path.Split('/')).Where(a => a.Length == 5 && a[0] == "photovault" && a[1] == "originals").Select(a => a[3]).ToHashSet();
        List<object> changes = [];
        async Task Add(string path, byte[] bytes)
        {
            var blob = await Api(root + "git/blobs", ct, new { content = Convert.ToBase64String(bytes), encoding = "base64" });
            changes.Add(new { path, mode = "100644", type = "blob", sha = Sha(blob) });
        }
        int i = 0, uploaded = 0;
        foreach (var path in paths)
        {
            status($"正在上传 {++i} / {paths.Length}    {Path.GetFileName(path)}");
            if (new FileInfo(path).Length > 50 * 1024 * 1024) throw new Exception("单个文件超过 50 MiB，已停止本批提交。");
            var data = await File.ReadAllBytesAsync(path, ct);
            var id = Convert.ToHexStringLower(SHA256.HashData(data));
            if (!ids.Add(id)) continue;
            var date = File.GetLastWriteTime(path);
            byte[]? thumb;
            if (Photo.VideoFile(path)) thumb = await Task.Run(() => VideoCover.Read(path), ct);
            else (thumb, date) = await Task.Run(() => Images.Encode(data, date), ct);
            await Add($"photovault/originals/{date:yyyyMMdd}/{id}/{Path.GetFileName(path)}", data);
            if (thumb != null) await Add($"photovault/thumbs/{id}.jpg", thumb);
            uploaded++;
        }
        if (changes.Count == 0) return 0;
        await CommitChanges(lib, head, changes, "PhotoVault: import photos", ct);
        return uploaded;
    }

    public async Task<List<Photo>> Delete(Library lib, Photo[] selected, CancellationToken ct)
    {
        if (!lib.Private || Parse(await Api(Root(lib).TrimEnd('/'), ct)) != lib)
            throw new InvalidOperationException("仅可删除当前私有仓库中的文件，请核对仓库和分支。");
        var head = await Head(lib, ct);
        var current = await ScanHead(lib, head, ct);
        var live = current.ToDictionary(p => p.Path, StringComparer.Ordinal);
        if (selected.Length == 0 || selected.Any(p => p.Blob == null || !live.TryGetValue(p.Path, out var file) || file.Blob != p.Blob || file.Size != p.Size))
            throw new InvalidOperationException("仓库中的文件已变更，未提交删除。请先刷新。");
        var paths = selected.Select(p => p.Path).ToHashSet(StringComparer.Ordinal);
        var kept = current.Where(p => !paths.Contains(p.Path)).ToList();
        var used = kept.Select(p => p.Thumb).ToHashSet();
        foreach (var p in selected)
        {
            var parts = p.Path.Split('/');
            if (parts.Length == 5 && parts[0] == "photovault" && parts[1] == "originals" && p.Thumb != null &&
                p.Thumb == live[p.Path].Thumb && !used.Contains(p.Thumb) && Regex.IsMatch(parts[3], "^[a-f0-9]{64}$"))
                paths.Add($"photovault/thumbs/{parts[3]}.jpg");
        }
        var changes = paths.Select(path => (object)new { path, mode = "100644", type = "blob", sha = (string?)null }).ToList();
        await CommitChanges(lib, head, changes, "PhotoVault: remove selected media", ct);
        return kept;
    }

    async Task CommitChanges(Library lib, JsonElement head, List<object> changes, string message, CancellationToken ct)
    {
        string root = Root(lib);
        var tree = await Api(root + "git/trees", ct, new { base_tree = Tree(head), tree = changes });
        var commit = await Api(root + "git/commits", ct, new { message, tree = Sha(tree), parents = new[] { Sha(head) } });
        using var req = new HttpRequestMessage(HttpMethod.Patch, root + "git/refs/heads/" + string.Join("/", lib.Branch.Split('/').Select(Uri.EscapeDataString))) { Content = JsonContent.Create(new { sha = Sha(commit), force = false }) };
        using var response = await http.SendAsync(req, ct);
        if (!response.IsSuccessStatusCode) throw new Exception($"分支更新失败 ({(int)response.StatusCode})，请刷新并检查分支保护规则。");
    }
}
