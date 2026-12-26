using PhotoVault;
using System.Net.Http.Json;
using System.Text.Json;

class Program
{
    [STAThread]
    static void Main(string[] args)
    {
        Application.SetHighDpiMode(HighDpiMode.SystemAware); Application.EnableVisualStyles();
        var sessions = Directory.CreateTempSubdirectory("PhotoVaultTests-");
        string file = Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".png");
        using (var b = new Bitmap(540, 320))
        {
            using var g = Graphics.FromImage(b); g.Clear(Color.AliceBlue); Ui.DrawLogo(g, 270, 160, 100);
            b.Save(file, System.Drawing.Imaging.ImageFormat.Png);
        }
        try
        {
            if (args.Contains("--private")) { PrivateSpaceTests.Verify(sessions.FullName, file); return; }
            if (args.Contains("--folders")) { FolderTests.Verify(sessions.FullName, file); return; }
            if (args.Contains("--device-live")) { DeviceTests.Live(); return; }
            if (args.Contains("--device")) { DeviceTests.Verify(sessions.FullName); return; }
            if (args.Contains("--public")) { PublicTests.Verify(sessions.FullName); return; }
            if (args.Contains("--public-video")) { PublicTests.LiveVideo(sessions.FullName); return; }
            if (args.Contains("--public-live")) { PublicTests.Live(); return; }
            if (args.Contains("--updates")) { UpdateTests.Verify(sessions.FullName); return; }
            if (args.Contains("--theme"))
            {
                using var themeForm = new MainWindow(sessions.FullName);
                themeForm.Show(); Pump(); Capture(themeForm, "main");
                AppearanceTests.Verify(themeForm, sessions.FullName);
                themeForm.Close();
                return;
            }
            if (args.Contains("--probe")) { ProbeTests.Verify(sessions.FullName, file); return; }
            if (args.Contains("--video")) { VideoTests.Verify(sessions.FullName); return; }
            if (args.Contains("--ai")) { SearchTests.Verify(sessions.FullName); SearchTests.VerifyWindow(sessions.FullName); return; }
            if (args.Contains("--perf")) { LoadTests.Benchmark(File.ReadAllBytes(file)); return; }
            Test(file).GetAwaiter().GetResult();
            OnlineTests.Verify(File.ReadAllBytes(file)).GetAwaiter().GetResult();
            if (args.Contains("--check-qr")) OnlineTests.CheckQr().GetAwaiter().GetResult();
            using var baidu = new DriveLogin(Pandre.Core.PanProvider.Baidu);
            SettingsTests.Verify(sessions.FullName);
            FolderTests.Verify(sessions.FullName, file);
            SessionTests.Verify(sessions.FullName);
            DeviceTests.Verify(sessions.FullName);
            PublicTests.Verify(sessions.FullName);
            WallCacheTests.Verify(sessions.FullName, File.ReadAllBytes(file));
            using var main = new MainWindow(sessions.FullName);
            main.Show(); Application.DoEvents(); Capture(main, "main");
            AppearanceTests.Verify(main, sessions.FullName);
            using var dialog = new Connect(null, "");
            dialog.Show(); Application.DoEvents(); Capture(dialog, "connect"); dialog.Close();
            using (var authenticated = new Cloud("fixture", new RepoList()))
            using (var select = new Connect(authenticated, "demo"))
            {
                select.Show(main); Pump();
                var repos = select.Controls.OfType<AntdUI.Panel>().Single().Controls.OfType<AntdUI.Select>().Single();
                if (repos.Items.Count != 2) throw new Exception("Repository choices");
                repos.SelectedIndex = 1;
                select.Controls.OfType<AntdUI.Panel>().Single().Controls.OfType<AntdUI.Button>().Single(b => b.Text == "打开图库").PerformClick();
                if (select.Selected?.Name != "demo/second") throw new Exception("Selected repository");
                select.Close();
            }
            var menu = new Ui.Popup();
            menu.Add("选项", () => { });
            var point = main.PointToClient(Cursor.Position);
            using (var popup = menu.Show(main, point))
            {
                Pump();
                if (popup == null) throw new Exception("Missing menu");
                if (!popup.Visible) throw new Exception("Menu hidden");
                popup.Close();
            }
            var p = new Photo(file, 0, DateTime.Now);
            using var preview = new Preview([p], 0, (photo, ct) => File.ReadAllBytesAsync(photo.Path, ct));
            preview.Show(); Pump();
            if (preview.Controls.OfType<PictureBox>().First().Image == null) throw new Exception("preview");
            preview.Close();
            var wall = main.Controls.OfType<AntdUI.Panel>().SelectMany(c => c.Controls.OfType<Wall>()).Single();
            wall.Reset([p]); Pump(); Capture(main, "tile");
            ZoomTests.Verify(main,wall,p);
            using var dark = new Bitmap(400, 400);
            using (var g = Graphics.FromImage(dark)) { g.Clear(Color.FromArgb(40, 50, 64)); Ui.DrawLogo(g, 200, 200, 100); }
            using var darkBytes = new MemoryStream();
            dark.Save(darkBytes, System.Drawing.Imaging.ImageFormat.Png);
            foreach (int index in new[] { 2, 3 }) { main.Navigate(index); var drive = OnlineTests.Create(index, index == 2 ? darkBytes.ToArray() : File.ReadAllBytes(file)); main.AttachDrive(drive); _ = main.ScanDriveAsync(drive.Top, true); Pump(); Capture(main, "drive" + index); if (!wall.Visible) throw new Exception("Native wall"); }
            main.Navigate(4); Pump();
            if (main.Results.Count != 2 || main.Results.Select(p => p.Origin).Distinct().Count() != 2) throw new Exception("Combined wall");
            Capture(main, "all-drives");
            using (var bin = new RecycleDialog(main.Results.Select(p => new Recycled(Guid.NewGuid(), p, DateTimeOffset.Now.AddHours(p.Origin == 2 ? 19 : 72), p.Origin == 2)).ToList(), main.recycle))
            {
                bin.Show(main); Pump(); Capture(bin, "recycle-bin");
                var selector = main.Controls.OfType<AntdUI.PageHeader>().Single().Controls.OfType<AntdUI.Select>().Single();
                selector.SelectedIndex = 2; Pump(); Capture(bin, "recycle-dark"); Capture(main, "all-drives-dark");
                selector.SelectedIndex = 0; File.Delete(Path.Combine(sessions.FullName, "appearance.txt"));
                var tiles = bin.Controls.OfType<Wall>().Single();
                if (!main.Results.All(tiles.Ready)) throw new Exception("Recycle thumbnails");
                bin.Controls.OfType<AntdUI.Button>().Single(b => b.Text == "全选").PerformClick();
                if (bin.Selected.Length != 2) throw new Exception("Recycle select all");
                using var prompt = new PurgeDialog(bin.Selected);
                prompt.Show(bin); Pump(); Capture(prompt, "purge");
                prompt.Controls.OfType<AntdUI.Checkbox>().Single().Checked = true;
                if (!prompt.IncludeLocal) throw new Exception("Confirm checkbox");
                prompt.Close();
                using var large = new PurgeDialog(Enumerable.Range(0, 2000).Select(i =>
                    new Recycled(Guid.NewGuid(), p with { Path = $"旅行/{new string('长', 70)}/{i}.jpg", Origin = 3 }, DateTimeOffset.Now.AddDays(1), true)).ToArray());
                large.Show(bin); Pump(); Capture(large, "purge-long-path"); large.Close();
                bin.Close();
            }
            Task.Run(() => AllDrivesTests.Verify(sessions.FullName)).GetAwaiter().GetResult();
            ScanTests.Verify(main, File.ReadAllBytes(file));
            main.Navigate(0);
            main.Close();
            Console.WriteLine("PASS: forms / preview / GitHub create, upload, dedup, tree, raw download, stale delete rejection, private deletion");
        }
        finally { File.Delete(file); sessions.Delete(); }
    }
    static void Pump() { for (int i = 0; i < 30; i++) { Application.DoEvents(); Thread.Sleep(20); } }
    internal static void Capture(Form f, string name)
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root != null && !File.Exists(Path.Combine(root.FullName, "PhotoVault.slnx")))
            root = root.Parent;
        var folder = Directory.CreateDirectory(Path.Combine(root?.FullName ?? AppContext.BaseDirectory, "screenshots"));
        using var bitmap = new Bitmap(f.Width, f.Height);
        f.DrawToBitmap(bitmap, new Rectangle(0, 0, f.Width, f.Height));
        if (f is PlaybackBar) bitmap.MakeTransparent(f.TransparencyKey);
        bitmap.Save(Path.Combine(folder.FullName, name + ".png"), System.Drawing.Imaging.ImageFormat.Png);
    }
    sealed class Counter : IProgress<long>
    {
        public long Total;
        public void Report(long bytes) => Total = bytes;
    }
    static async Task Test(string file)
    {
        var handler = new Fixture(); using var cloud = new Cloud("test", handler);
        var ct = CancellationToken.None;
        var lib = await cloud.Create("photos", ct);
        if (!lib.Private || await cloud.Upload(lib, [file, file], [], _ => { }, ct) != 1) throw new Exception("upload");
        var list = await cloud.Scan(lib, ct);
        if (list.Count != 1 || list[0].Thumb == null || !handler.Updated || await cloud.Upload(lib, [file], list, _ => { }, ct) != 0) throw new Exception("scan");
        var counter = new Counter();
        if (!(await cloud.Read(lib, list[0].Blob!, ct, counter)).SequenceEqual(File.ReadAllBytes(file)) ||
            counter.Total != new FileInfo(file).Length) throw new Exception("github received bytes");
        counter.Total = 0;
        await cloud.Read(lib, list[0].Blob!, ct, counter);
        if (counter.Total != 0) throw new Exception("github cache counted as network");
        try { await cloud.Delete(lib, [list[0] with { Blob = "stale" }], ct); throw new Exception("stale delete"); }
        catch (InvalidOperationException) { }
        handler.Updated = false;
        if ((await cloud.Delete(lib, list.ToArray(), ct)).Count != 0 || !handler.Updated || handler.Deleted != 2)
            throw new Exception("remote delete");
    }
}
class Fixture : HttpMessageHandler
{
    public bool Updated;
    public int Deleted;
    readonly List<byte[]> blobs = [];
    List<object> entries = [];
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage r, CancellationToken ct)
    {
        var path = r.RequestUri!.AbsolutePath;
        var body = r.Content != null ? await r.Content.ReadFromJsonAsync<JsonElement>(ct) : default;
        object value = new { sha = "abc" };
        if (path == "/user/repos" || path == "/repos/u/photos")
        {
            if (path == "/user/repos" && !body.GetProperty("private").GetBoolean()) throw new Exception("public");
            value = new { full_name = "u/photos", @private = true, default_branch = "main" };
        }
        else if (path.EndsWith("/commits/main")) value = new { sha = "head", commit = new { tree = new { sha = "tree" } } };
        else if (path.EndsWith("/blobs"))
        {
            blobs.Add(Convert.FromBase64String(body.GetProperty("content").GetString()!)); value = new { sha = blobs.Count.ToString() };
        }
        else if (path.EndsWith("/trees"))
        {
            foreach (var e in body.GetProperty("tree").EnumerateArray()) if (e.GetProperty("sha").ValueKind == JsonValueKind.Null) Deleted++; else entries.Add(new { type = "blob", path = e.GetProperty("path").GetString(), sha = e.GetProperty("sha").GetString(), size = 10 });
        }
        else if (path.EndsWith("/trees/tree")) value = new { truncated = false, tree = entries };
        else if (path.EndsWith("/blobs/1")) return new() { Content = new ByteArrayContent(blobs[0]) };
        else if (r.Method == HttpMethod.Patch) Updated = !body.GetProperty("force").GetBoolean();
        else if (!path.EndsWith("/commits")) throw new Exception(path);
        return new() { Content = JsonContent.Create(value) };
    }
}

sealed class RepoList : HttpMessageHandler
{
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        => Task.FromResult(new HttpResponseMessage { Content = JsonContent.Create(new[] {
            new { full_name = "demo/first", default_branch = "main", @private = true },
            new { full_name = "demo/second", default_branch = "main", @private = false }
        }) });
}
