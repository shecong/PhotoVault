using PhotoVault;
using Pandre.Core;
using System.Net;

static class OnlineTests
{
    sealed class Server(byte[] png) : HttpMessageHandler
    {
        public int Thumbs, Originals, Expired;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage req, CancellationToken ct)
        {
            if (req.RequestUri!.AbsolutePath == "/thumb") Interlocked.Increment(ref Thumbs);
            if (req.RequestUri.AbsolutePath == "/expired")
            {
                Interlocked.Increment(ref Expired);
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.Forbidden));
            }
            if (req.RequestUri!.AbsolutePath == "/original")
            {
                Interlocked.Increment(ref Originals);
                if (!req.Headers.Contains("Cookie")) throw new Exception("no session");
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.Redirect) { Headers = { Location = new Uri("https://" + req.RequestUri.Host + "/redirected") } });
            }
            if (req.Headers.Contains("Cookie")) throw new Exception("unexpected session");
            return Task.FromResult(new HttpResponseMessage { Content = new ByteArrayContent(png) });
        }
    }
    internal sealed class Client(PanProvider provider, bool indexTest = false) : IPanClient
    {
        public PanFile? BinFile;
        public PanProvider Provider => provider;
        public bool IsAuthenticated => true;
        public void Attach(PanCredential credential) => throw new NotSupportedException();
        public void Detach() { }
        public string? ExportCookie() => null;
        public void Dispose() { }
        public Task<PanAccountInfo> GetAccountAsync(CancellationToken ct = default) => throw new NotSupportedException();
        public Task<IReadOnlyList<PanFile>> SearchAsync(string keyword, CancellationToken ct = default) => throw new NotSupportedException();
        string Host => provider == PanProvider.Baidu ? "https://pan.baidu.com" : "https://pan.quark.cn";
        public Task<IReadOnlyList<PanFile>> ListAsync(PanFile? dir, CancellationToken ct = default)
        {
            if (BinFile != null) return Task.FromResult<IReadOnlyList<PanFile>>([BinFile]);
            var folder = new PanFile("dir", "/albums", "albums", 0, true, null, null, provider);
            var file = new PanFile("1", "/albums/test.png", "test.png", 500, false, DateTimeOffset.Now, Host + "/thumb", provider);
            if (indexTest) return Task.FromResult<IReadOnlyList<PanFile>>([file,
                file with { Id = "2", Name = "missing.png", ThumbnailUrl = null },
                file with { Id = "3", Name = "expired.png", ThumbnailUrl = Host + "/expired" },
                file with { Id = "4", Name = "large.png", Size = 200_000_000 }]);
            return Task.FromResult<IReadOnlyList<PanFile>>(dir == null ? [folder, file with { Id = "2", Name = "sample.txt" }] : [file, file, folder]);
        }
        public Task<IReadOnlyList<PanDownloadLink>> GetDownloadLinksAsync(IReadOnlyList<PanFile> files, CancellationToken ct = default)
            => Task.FromResult<IReadOnlyList<PanDownloadLink>>([new(files.Single(), Host + "/original", new Dictionary<string, string> { { "Cookie", "fixture" } }, DateTimeOffset.Now.AddMinutes(3))]);
    }
    public static Drive Create(int index, byte[] png) => new PanDrive(new Client(index == 2 ? PanProvider.Baidu : PanProvider.Quark), new Server(png));
    public static async Task VerifyIndex(MainWindow form, byte[] png, string temp)
    {
        foreach (int n in new[] { 2, 3 })
        {
            var server = new Server(png);
            var drive = new PanDrive(new Client(n == 2 ? PanProvider.Baidu : PanProvider.Quark, true), server);
            form.Navigate(n);
            form.AttachDrive(drive);
            var items = new List<Photo>();
            await foreach (var p in drive.Scan(drive.Top, false, _ => { }, default)) items.Add(p);
            await drive.Read(items[0], true, default);
            await form.BuildIndex(items.ToArray());
            string scope = $"{n}/{drive.IndexScope}";
            using var db = new SearchIndex(Path.Combine(temp, "search-v1.sqlite"));
            if (server.Thumbs != 2 || server.Originals != 0 || server.Expired != 1 ||
                db.Find(scope, items[0]) == null || db.Find(scope, items[0], false) != null ||
                db.Find(scope, items[1]) != null || db.Find(scope, items[2]) != null || db.Find(scope, items[3]) == null)
                throw new Exception("thumbnail-only indexing");
            await form.BuildIndex([items[0], items[3]]);
            if (server.Thumbs != 2 || server.Originals != 0) throw new Exception("duplicate download");
            await form.BuildIndex([items[0], items[1]], originals: true);
            if (server.Originals != 2 || db.Find(scope, items[0], false) == null || db.Find(scope, items[1], false) == null)
                throw new Exception("explicit original upgrade");
            Console.WriteLine($"PASS: provider {n} 4 photos / 1 cached / 1 fetched / 2 unavailable / 0 automatic originals / 2 explicit upgrades");
        }
    }
    public static async Task Verify(byte[] png)
    {
        using var a = DriveLogin.Render(new(png, null, "test"));
        using var b = DriveLogin.Render(new(null, "test-only", "test"));
        foreach (int index in new[] { 2, 3 })
        {
            var kind = index == 2 ? PanProvider.Baidu : PanProvider.Quark;
            var host = index == 2 ? "https://pan.baidu.com" : "https://pan.quark.cn";
            var client = new Client(kind) { BinFile = new("abc", "/bin.png", "bin.png", png.Length, false, null, host + "/thumb", kind) };
            var server = new Server(png);
            using var removedDrive = new PanDrive(client, server);
            var reader = new PanDrive.BinReader(removedDrive, default);
            var removed = new Photo("bin.png", png.Length, default, "abc", host + "/expired", index);
            if (!(await reader.Thumbnail(removed, default)).SequenceEqual(png) || server.Originals != 0 ||
                !(await reader.Original(removed, default)).SequenceEqual(png)) throw new Exception("Recycle preview");
            Console.WriteLine($"PASS: recycle provider {index} expired thumbnail renewal and original");
            using var drive = Create(index, png);
            var files = new List<Photo>();
            await foreach (var photo in drive.Scan(drive.Top, true, _ => { }, default)) files.Add(photo);
            if (files.Single().Path != "albums/test.png") throw new Exception("recursive scan");
            foreach (bool small in new[] { true, false })
                if (!(await drive.Read(files.Single(), small, default)).SequenceEqual(png)) throw new Exception("bytes");
            try { await foreach (var photo in drive.Scan(drive.Top, true, _ => { }, new CancellationToken(true))) { } throw new Exception("cancel"); }
            catch (OperationCanceledException) { }
        }
        Console.WriteLine("PASS: QR rendering, recursive scan, dedup, thumbnails, original, redirect privacy, cancel (fixtures)");
    }
    public static async Task CheckQr()
    {
        foreach (var provider in new[] { PanProvider.Baidu, PanProvider.Quark })
        {
            using var flow = PanAuth.StartQrLogin(provider);
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(25));
            try
            {
                using var bmp = DriveLogin.Render(await flow.GetQrCodeAsync(timeout.Token));
                Console.WriteLine($"{provider} QR rendered {bmp.Width}x{bmp.Height}");
            }
            catch (Exception ex) { Console.WriteLine($"{provider} QR unavailable: {ex.GetType().Name} {(ex as HttpRequestException)?.StatusCode}"); }
        }
    }
}
