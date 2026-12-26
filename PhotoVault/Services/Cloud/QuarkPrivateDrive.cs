using System.Net.Http.Json;
using System.Text.Json;
using Pandre.Core;

namespace PhotoVault;

sealed class QuarkPrivateDrive(string cookie, CancellationToken account, CancellationToken cloud, HttpMessageHandler? handler)
    : PrivateDrive(PanProvider.Quark, cookie, account, cloud, handler)
{
    internal const string SecretRoot = "2";
    const string Host = "https://drive-m.quark.cn/1/clouddrive/";
    const string Query = "?pr=ucpro&fr=pc";
    protected override string Root => SecretRoot;

    protected override void Check(JsonElement response, string endpoint)
    {
        var code = response.GetProperty("code").GetInt32();
        if (code != 0 && code != 24005 && (endpoint.EndsWith("/file/delete") || endpoint.EndsWith("/task")))
            throw new PrivateSpaceException($"夸克未确认删除（{code}），请在官方客户端核对。");
        if (code == 23018) throw new PrivateSpaceException("夸克限制了这个文件的在线预览。");
        if (code != 0 || response.GetProperty("status").GetInt32() != 200)
            throw Refused(code == 24005 ? "夸克隐私授权已失效，请重新验证。" :
                "夸克拒绝了请求，请在官方客户端检查登录状态和隐私密码。");
    }

    protected override async Task<string> Authenticate(string password, CancellationToken ct)
    {
        var check = await Api("https://drive.quark.cn/1/clouddrive/secret/check/register" + Query, ct,
            JsonContent.Create(new { })).ConfigureAwait(false);
        if (!check.GetProperty("data").GetProperty("has_register").GetBoolean())
            throw new PrivateSpaceException("请先在夸克官方客户端开通隐私空间。");
        var result = await Api(Host + "secret/v2/login" + Query, ct,
            JsonContent.Create(new { secret_pwd = password })).ConfigureAwait(false);
        var data = result.GetProperty("data");
        if (!data.TryGetProperty("succ", out var success) || success.ValueKind != JsonValueKind.True)
            throw new PrivateSpaceException("隐私密码验证未通过，请在夸克客户端确认。");
        return Text(data, "token") ?? "";
    }

    protected override async Task<(CloudItem[], bool)> ListPage(string parent, int page, int offset, CancellationToken ct)
    {
        var response = await Api(Host + "file/sort" + Query + "&pdir_fid=" + Uri.EscapeDataString(parent) +
            $"&_page={page + 1}&_size={PageSize}&_fetch_total=1&_fetch_sub_dirs=0&name_space=0&_sort=file_type:asc,updated_at:desc", ct)
            .ConfigureAwait(false);
        var data = response.GetProperty("data");
        var items = data.GetProperty("list").EnumerateArray().Select(x =>
        {
            var id = Text(x, "fid");
            if (string.IsNullOrEmpty(id) || id == "0" ||
                (x.TryGetProperty("pdir_fid", out var p) && p.ToString() != parent))
                throw Refused("夸克返回的目录与授权范围不符，已锁定。");
            return new CloudItem(id, Text(x, "file_name") ?? "", x.GetProperty("file_type").GetInt32() == 0,
                Number(x, "size"), Number(x, "updated_at"), Text(x, "thumbnail"), parent, id);
        }).ToArray();
        long total = response.TryGetProperty("metadata", out var meta) || data.TryGetProperty("metadata", out meta)
            ? Number(meta, "_total", -1) : Number(data, "_total", -1);
        return (items, total >= 0 ? offset + items.Length < total : items.Length == PageSize);
    }

    protected override async Task DeleteFiles(CloudItem[] files, CancellationToken ct)
    {
        var result = await Api(Host + "file/delete" + Query, ct, JsonContent.Create(new
        {
            action_type = 2, filelist = files.Select(f => f.Id).ToArray(), exclude_fids = Array.Empty<string>()
        })).ConfigureAwait(false);
        var data = result.GetProperty("data");
        if (data.TryGetProperty("finish", out var done) && done.ValueKind == JsonValueKind.True) return;
        var id = Text(data, "task_id");
        if (string.IsNullOrWhiteSpace(id)) throw new InvalidDataException();
        for (var i = 0; i < 12; i++)
        {
            await Task.Delay(500, ct).ConfigureAwait(false);
            var task = await Api(Host + "task" + Query + "&task_id=" + Uri.EscapeDataString(id) + "&retry_index=" + i, ct)
                .ConfigureAwait(false);
            int status = task.GetProperty("data").GetProperty("status").GetInt32();
            if (status == 2) return;
            if (status is not (0 or 1)) break;
        }
        throw new InvalidDataException();
    }

    protected override async Task<string> DownloadUrl(string id, CancellationToken ct)
    {
        var result = await Api(Host + "file/download" + Query, ct, JsonContent.Create(new { fids = new[] { id } }))
            .ConfigureAwait(false);
        foreach (var file in result.GetProperty("data").EnumerateArray())
            if (Text(file, "fid") == id && Text(file, "download_url") is string url) return url;
        throw new InvalidDataException();
    }
}
