using Pandre.Core;
using PhotoVault;
using System.Net;
using System.Text;

static class WallCacheTests
{
    sealed class Server(byte[] png) : HttpMessageHandler
    {
        public int Downloads;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Interlocked.Increment(ref Downloads);
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(png) });
        }
    }

    sealed class Listing : IPanClient
    {
        public int Version;
        public bool Cancel;
        public int Calls;
        public PanProvider Provider => PanProvider.Baidu;
        public bool IsAuthenticated => true;
        public void Attach(PanCredential credential) { }
        public void Detach() { }
        public void Dispose() { }
        public string? ExportCookie() => null;
        public Task<PanAccountInfo> GetAccountAsync(CancellationToken ct = default) => throw new NotSupportedException();
        public Task<IReadOnlyList<PanFile>> SearchAsync(string keyword, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<IReadOnlyList<PanDownloadLink>> GetDownloadLinksAsync(IReadOnlyList<PanFile> files, CancellationToken ct = default) => throw new Exception("unexpected original");
        public async Task<IReadOnlyList<PanFile>> ListAsync(PanFile? dir, CancellationToken ct = default)
        {
            Interlocked.Increment(ref Calls);
            if (dir?.Path != "/trip") throw new Exception("lost range");
            if (Cancel) await Task.Delay(Timeout.Infinite, ct);
            PanFile File(string id, int v = 0) => new(id, "/trip/" + id + ".png", id + ".png", 450 + v, false,
                DateTimeOffset.UnixEpoch.AddDays(2 + v), $"https://pan.baidu.com/{id}?ticket={Calls}", Provider);
            return Version == 0 ? [File("stable"), File("edited"), File("deleted")] :
                [File("stable"), File("edited", 1), File("added") with { Name = "added.MP4", Size = 250_000_000 }];
        }
    }

    static void Wait(Func<bool> complete)
    {
        var timer = System.Diagnostics.Stopwatch.StartNew();
        while (!complete())
        {
            Application.DoEvents(); Thread.Sleep(10);
            if (timer.Elapsed.TotalSeconds > 60) throw new Exception("wall cache timeout");
        }
    }
    static void Finish(Task job) { Wait(() => job.IsCompleted); job.GetAwaiter().GetResult(); }

    public static void Verify(string directory, byte[] png)
    {
        var credential = new PanCredential(PanProvider.Baidu, "fixture=test", null, DateTimeOffset.UtcNow);
        var path = Path.Combine(directory, $"wall-2-{credential.ObtainedAt.UtcTicks}.sqlite");
        using (var legacy = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={path};Pooling=False"))
        {
            legacy.Open();
            using var cmd = legacy.CreateCommand();
            cmd.CommandText = "CREATE TABLE photos (id BLOB UNIQUE, version BLOB, info BLOB, thumb BLOB)";
            cmd.ExecuteNonQuery();
        }
        var folder = new ScanFolder("42", "trip/");
        var client = new Listing();
        var server = new Server(png);
        using (var form = new MainWindow(directory))
        {
            form.Show(); Finish(form.Ready); form.Navigate(2);
            var cache = new DriveCache(path);
            var drive = new PanDrive(client, server, credential.ObtainedAt.UtcTicks.ToString()) { Cache = cache };
            form.AttachDrive(drive);
            drive.Restore(folder);
            Finish(form.ScanDriveAsync(folder, true));
            if (form.PhotoCount != 3 || cache.Page(0).Items.Count != 3) throw new Exception($"upgrade cache list: {form.PhotoCount} != 3");
            Wait(() => form.Results.All(p => cache.Thumbnail(p) != null));
            if (server.Downloads != 3) throw new Exception("initial downloads " + server.Downloads);
            Wait(() => form.AutomaticWrites == 3);
            var stable = form.Results[0];
            var old = form.Results[1];
            var deleted = form.Results[2];
            var scope = "2/" + drive.IndexScope;
            using var index = new SearchIndex(Path.Combine(directory, "search-v1.sqlite"));
            var original = index.Find(scope, deleted) ?? throw new Exception("auto index missing");
            index.Put(scope, deleted, original);
            index.Put(scope, old, original);
            client.Version = 1;
            Finish(form.RefreshDriveAsync());
            Wait(() => form.Results.All(p => cache.Thumbnail(p) != null));
            if (server.Downloads != 5 || !ReferenceEquals(stable, form.Results[0]) ||
                form.Results[1].Size != 451 || form.Results[2].Name != "added.MP4" || form.PhotoCount != 3)
                throw new Exception("delta update");
            Wait(() => form.AutomaticWrites == 5);
            if (index.Find(scope, deleted) != null || index.Find(scope, old) != null ||
                index.Find(scope, form.Results[1]) == null || index.Find(scope, form.Results[2]) == null)
                throw new Exception("index invalidation or video cover");
            form.SelectMedia(MediaKind.Video);
            if (form.Results.Count != 1 || !form.Results.Single().IsVideo) throw new Exception("video filter");
            form.SelectMedia(MediaKind.Photo);
            if (form.Results.Count != 2 || form.Results.Any(x => x.IsVideo)) throw new Exception("photo filter");
            form.SelectMedia(MediaKind.None);
            Finish(form.RefreshDriveAsync());
            if (cache.ReadyPhotos().Count != 0 || form.AutomaticWrites != 5) throw new Exception("unchanged inference");
            if (server.Downloads != 5) throw new Exception("unchanged redownload");
            client.Cancel = true;
            var cancelled = form.RefreshDriveAsync();
            Wait(() => client.Calls == 4);
            form.CancelScan(); Finish(cancelled);
            if (form.PhotoCount != 3 || cache.Page(0).Items.Count != 3) throw new Exception("cancel lost cache");
            form.Close();
        }
        if (System.IO.File.ReadAllBytes(path).AsSpan().IndexOf(Encoding.UTF8.GetBytes("stable.png")) >= 0)
            throw new Exception("plaintext name");
        var store = new DriveSessions(directory);
        Finish(store.Save(credential));
        using (var restarted = new MainWindow(directory))
        {
            restarted.Show();
            var wall = restarted.Controls.OfType<AntdUI.Panel>().SelectMany(p => p.Controls.OfType<Wall>()).Single();
            Wait(() =>
            {
                if (restarted.Results.Count != 3) return false;
                using var image = wall.CopyPreview(restarted.Results[0]);
                return image != null;
            });
            if (restarted.Results[2].Name != "added.MP4") throw new Exception("restart stale");
            Wait(() =>
            {
                using var cover = wall.CopyPreview(restarted.Results[2]);
                return cover != null;
            });
            Program.Capture(restarted, "cached-wall");
            if (restarted.AutomaticWrites != 0) throw new Exception("unexpected reindex");
            restarted.BeginSelection();
            wall.Selection!.Add(restarted.Results[0]);
            wall.Selection.Add(restarted.Results[1]);
            var select = restarted.Controls.OfType<AntdUI.Panel>().SelectMany(p => p.Controls.OfType<AntdUI.Panel>()).SelectMany(p => p.Controls.OfType<AntdUI.Button>()).First(b => b.Text == "全选当前");
            select.PerformClick();
            Application.DoEvents();
            Program.Capture(restarted, "batch-download");
            Finish(restarted.ClearDriveCache(2));
            if (restarted.PhotoCount != 0 || System.IO.File.Exists(path) || !restarted.IsConnected(2) || SessionTests.Read(store.Load(credential.Provider)) == null)
                throw new Exception("clear did not preserve login");
            Finish(restarted.DisconnectDrive()); restarted.Close();
        }
        File.Delete(Path.Combine(directory, "search-v1.sqlite"));
        Console.WriteLine("PASS: auto-index 3 + 2 + 0 / thumbnail and original purge / video cover / media filters / cached wall restart / 3 initial + 2 changed downloads / delete / unchanged / cancel / encrypted / clear preserves login");
    }
}
