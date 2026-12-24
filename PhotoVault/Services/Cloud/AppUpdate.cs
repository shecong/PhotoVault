using System.Diagnostics;
using System.Security.Cryptography;
using Microsoft.Win32;

namespace PhotoVault;

static class AppUpdate
{
    static readonly HttpClient downloads = new(new HttpClientHandler { UseCookies = false })
        { Timeout = Timeout.InfiniteTimeSpan };

    public static bool Installed
    {
        get
        {
            try
            {
                using var key = Registry.CurrentUser.OpenSubKey(
                    @"Software\Microsoft\Windows\CurrentVersion\Uninstall\shecong.PhotoVault_is1");
                return key?.GetValue("InstallLocation") is string folder &&
                    IsInstalledPath(folder, Environment.ProcessPath!);
            }
            catch { return false; }
        }
    }

    internal static bool IsInstalledPath(string folder, string exe) =>
        !string.IsNullOrWhiteSpace(folder) && string.Equals(Path.GetFullPath(Path.Combine(folder, "PhotoVault.exe")),
            Path.GetFullPath(exe), StringComparison.OrdinalIgnoreCase);

    internal static async Task Download(GitHubReleases.Package package, string dest, Action<int> report,
        CancellationToken ct, HttpClient? transport = null)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromMinutes(45));
        var token = timeout.Token;
        using var request = new HttpRequestMessage(HttpMethod.Get, package.Url);
        request.Headers.UserAgent.ParseAdd("PhotoVault/" + GitHubReleases.Current);
        using var response = await (transport ?? downloads).SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        if (response.Content.Headers.ContentLength is long length && length != package.Size)
            throw new InvalidDataException("更新包大小不匹配。");
        await using var input = await response.Content.ReadAsStreamAsync(token).ConfigureAwait(false);
        using var digest = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var buffer = new byte[128 * 1024];
        long read = 0;
        int percent = -1;
        await using var output = new FileStream(dest, FileMode.CreateNew, FileAccess.Write, FileShare.None, buffer.Length, true);
        while (true)
        {
            var count = await input.ReadAsync(buffer, token).ConfigureAwait(false);
            if (count == 0) break;
            read += count;
            if (read > package.Size) throw new InvalidDataException("更新包超出预期大小。");
            digest.AppendData(buffer, 0, count);
            await output.WriteAsync(buffer.AsMemory(0, count), token).ConfigureAwait(false);
            var next = (int)(read * 100 / package.Size);
            if (next != percent) report(percent = next);
        }
        if (read != package.Size || !Convert.ToHexString(digest.GetHashAndReset()).Equals(package.Hash, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("更新包校验失败，已取消更新。");
    }

    static readonly string CurrentExe = Environment.ProcessPath!;
    static string? PendingSetup;
    static string? BackupId;

    public static async Task Prepare(GitHubReleases.Release release, Action<int> report, CancellationToken ct)
    {
        var package = release.Asset!;
        if (release.Version <= GitHubReleases.Current || Installed != package.Installed)
            throw new InvalidOperationException("请重新检查适用于当前版本的更新。");
        var exe = CurrentExe;
        string id = Guid.NewGuid().ToString("N");
        var folder = package.Installed
            ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "PhotoVault", "Updates", id)
            : Path.GetDirectoryName(exe)!;
        Directory.CreateDirectory(folder);
        string staged = Path.Combine(folder, package.Installed ? "PhotoVault-Setup.exe" : $".PhotoVault-{id}.tmp");
        try
        {
            await Download(package, staged, report, ct).ConfigureAwait(false);
            ct.ThrowIfCancellationRequested();
            if (package.Installed) PendingSetup = staged;
            else
            {
                ReplacePortable(exe, staged, exe + "." + id + ".bak");
                BackupId = id;
            }
        }
        catch
        {
            try { File.Delete(staged); } catch { }
            throw;
        }
    }

    internal static void ReplacePortable(string exe, string staged, string backup)
    {
        // Windows permits renaming a running executable. Keep it until the new process starts.
        File.Move(exe, backup);
        try { File.Move(staged, exe); }
        catch { File.Move(backup, exe); throw; }
    }

    public static void Finish()
    {
        if (PendingSetup == null && BackupId == null) return;
        var exe = CurrentExe;
        try
        {
            var start = new ProcessStartInfo(PendingSetup ?? exe) { UseShellExecute = true };
            if (BackupId != null) { start.ArgumentList.Add("--updated"); start.ArgumentList.Add(BackupId); }
            Process.Start(start)?.Dispose();
        }
        catch
        {
            if (BackupId != null)
            {
                try { File.Replace(exe + "." + BackupId + ".bak", exe, null); } catch { }
            }
            MessageBox.Show("无法启动更新，请从 GitHub 发布页手动下载。", "光屿相册");
        }
    }

    public static async Task Cleanup(string[] args)
    {
        if (args is not ["--updated", var id] || !Guid.TryParseExact(id, "N", out _)) return;
        var path = Environment.ProcessPath + "." + id + ".bak";
        for (int i = 0; i < 8; i++)
        {
            await Task.Delay(1000).ConfigureAwait(false);
            try { File.Delete(path); return; }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }
}
