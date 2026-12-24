using PhotoVault;
using System.Net.Http.Json;
using System.Security.Cryptography;

static class UpdateTests
{
    static readonly byte[] bytes = [77, 90, 1, 2];
    sealed class Mock : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var uri = request.RequestUri!;
            if (request.Headers.Authorization != null) throw new Exception("unexpected token");
            if (uri.Host == "github.com")
                return Task.FromResult(new HttpResponseMessage { Content = new ByteArrayContent(bytes) });
            if (uri.AbsoluteUri != "https://api.github.com/repos/shecong/PhotoVault/releases/latest") throw new Exception("wrong repository");
            var assets = new[] { "Portable.zip", "Setup.exe", "Portable.exe" }.Select(suffix =>
            {
                string name = "PhotoVault-v1.11.0-win-x64-" + suffix;
                return new { name, size = bytes.Length, digest = "sha256:" + Convert.ToHexString(SHA256.HashData(bytes)),
                    state = "uploaded", browser_download_url = "https://github.com/shecong/PhotoVault/releases/download/v1.11.0/" + name };
            });
            return Task.FromResult(new HttpResponseMessage { Content = JsonContent.Create(new { tag_name = "v1.11.0", draft = false, prerelease = false, assets }) });
        }
    }

    public static void Verify(string folder)
    {
        using var http = new HttpClient(new Mock());
        var service = new GitHubReleases(folder);
        if (service.Read() != GitHubReleases.DefaultRepo || !service.Automatic) throw new Exception("default source");
        service.SetAutomatic(false);
        if (new GitHubReleases(folder).Automatic) throw new Exception("save");
        service.SetAutomatic(true);
        var exe = Path.Combine(folder, "PhotoVault.exe");
        if (!AppUpdate.IsInstalledPath(folder, exe) || AppUpdate.IsInstalledPath(folder, Path.Combine(folder, "copy.exe")))
            throw new Exception("edition");
        foreach (var setup in new[] { true, false })
        {
            var release = service.Latest(default, http, setup).GetAwaiter().GetResult();
            var pkg = release.Asset!;
            if (!pkg.Url.EndsWith(setup ? "-Setup.exe" : "-Portable.exe")) throw new Exception("wrong edition");
            var staged = Path.Combine(folder, "staged");
            var backup = exe + ".bak";
            try
            {
                try
                {
                    AppUpdate.Download(pkg with { Hash = new string('0', 64) }, staged, _ => { }, default, http).GetAwaiter().GetResult();
                    throw new Exception("digest bypass");
                }
                catch (InvalidDataException) { File.Delete(staged); }
                AppUpdate.Download(pkg, staged, _ => { }, default, http).GetAwaiter().GetResult();
                File.WriteAllText(exe, "old");
                AppUpdate.ReplacePortable(exe, staged, backup);
                if (File.ReadAllText(backup) != "old" || !File.ReadAllBytes(exe).SequenceEqual(bytes)) throw new Exception("swap");
                File.Delete(backup);
                try { AppUpdate.ReplacePortable(exe, staged, backup); throw new Exception("missing stage"); }
                catch (FileNotFoundException) { if (!File.Exists(exe)) throw; }
            }
            finally { File.Delete(staged); File.Delete(exe); File.Delete(backup); }
            service.Remember(release with { Asset = pkg with { Size = 358365779 } });
        }
        using var about = new AboutDialog(service);
        about.Show(); Application.DoEvents();
        Program.Capture(about, "about-update");
        about.Close();
        Console.WriteLine("PASS: default/automatic, install path, setup vs portable, verified download, bad digest, rollback");
    }
}
