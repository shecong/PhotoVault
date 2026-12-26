using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Pandre.Core;
using PhotoVault;

static class PrivateSpaceTests
{
    const string Auth = "X-U-Drive-Secret-Auth";
    const string Sample = "sample+only&test";
    const string Hidden = "/_pcs_.safebox/";
    static void Require(bool ok, string what) { if (!ok) throw new Exception("Private space: " + what); }
    static async Task Fails<T>(Func<Task> call) where T : Exception
    {
        try { await call(); }
        catch (T) { return; }
        throw new Exception("Expected " + typeof(T).Name);
    }

    sealed class Server(bool baidu, byte[] png) : HttpMessageHandler
    {
        public string Mode = "";
        public byte[] Video = [1, 2, 3, 4];
        public long VideoBytes;
        public int Logins, Lists, Ranges, Originals;
        public int Challenges, Deletes;
        public readonly TaskCompletionSource Submitted = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public readonly TaskCompletionSource Respond = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public PrivateDrive Open(CancellationToken account = default, CancellationToken cloud = default) =>
            PrivateDrive.Create(baidu ? PanProvider.Baidu : PanProvider.Quark, "normal=demo; SBOXTKN=obsolete", account, cloud, this);
        static HttpResponseMessage Json(object value) => new() { Content = JsonContent.Create(value) };
        static HttpResponseMessage Quark(object data, int total = 1) =>
            Json(new { code = 0, status = 200, data, metadata = new { _total = total } });
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage req, CancellationToken ct)
        {
            var uri = req.RequestUri!;
            var query = Uri.UnescapeDataString(uri.Query);
            var cookie = req.Headers.TryGetValues("Cookie", out var c) ? c.Single() : "";
            var grant = req.Headers.TryGetValues(Auth, out var h) ? h.Single() : "";
            Require(uri.Scheme == "https" && !query.Contains("sample") && !cookie.Contains("obsolete"), "secret exposure");
            if (uri.AbsolutePath == "/genimage")
            {
                Require(baidu && uri.Host == "pan.baidu.com" && cookie == "" && grant == "" &&
                    query == "?test" + Challenges, "unexpected captcha image request");
                return new() { Content = new ByteArrayContent(png) };
            }
            if (uri.AbsolutePath == "/api/getcaptcha")
            {
                Require(baidu && uri.Host == "pan.baidu.com" && query.Contains("prod=sbox") && cookie == "normal=demo"
                    && grant == "" && Logins == 1, "challenge scope");
                Challenges++;
                return Json(new { errno = 0, vcode_str = "ref" + Challenges,
                    vcode_img = Mode == "external" ? "https://example.org/genimage?test" :
                    "https://pan.baidu.com/genimage?test" + Challenges });
            }
            if (uri.Host is "img.bdstatic.com" or "img.alicdn.com")
            {
                Require(cookie == "" && grant == "", "grant at CDN");
                if (uri.AbsolutePath == "/video")
                {
                    var range = req.Headers.Range!.Ranges.Single();
                    var start = (int)range.From!.Value;
                    var end = (int)range.To!.Value;
                    Require(start >= 0 && end < Video.Length && end >= start, "range bounds");
                    Ranges++;
                    Interlocked.Add(ref VideoBytes, end - start + 1);
                    var res = new HttpResponseMessage(HttpStatusCode.PartialContent)
                        { Content = new ByteArrayContent(Video, start, end - start + 1) };
                    res.Content.Headers.ContentRange = new(start, end, Video.Length);
                    return res;
                }
                if (uri.AbsolutePath == "/image") Originals++;
                return new() { Content = new ByteArrayContent(png) };
            }
            Require(cookie.StartsWith("normal=demo"), "primary login missing");
            if (uri.AbsolutePath.Contains("/secret/") || uri.AbsolutePath.StartsWith("/sbox/") ||
                uri.AbsolutePath == "/api/gettemplatevariable")
            {
                Require(cookie == "normal=demo" && grant.Length == 0 && Lists == 0, "grant before login");
                if (uri.AbsolutePath == "/api/gettemplatevariable") return Json(new { errno = 0, result = new { bdstoken = "bds" } });
                if (uri.AbsolutePath.EndsWith("/check/register")) return Quark(new { has_register = Mode != "unregistered" });
                Logins++;
                if (Mode == "late")
                {
                    Submitted.SetResult();
                    await Respond.Task;
                }
                Require(req.Method == HttpMethod.Post && req.Content != null, "login method");
                string body = await req.Content!.ReadAsStringAsync(ct);
                if (Mode == "redirect") return new(HttpStatusCode.Redirect) { Headers = { Location = new Uri("https://example.org/") } };
                if (baidu)
                {
                    Require(uri.Host == "pan.baidu.com" && uri.AbsolutePath == "/sbox/auth/unlockbox" &&
                        body.Contains("passwd=sample%2Bonly%26test") && body.Contains("type=0") && body.Contains("bdstoken=bds"), "Baidu login");
                    if (Logins == 2)
                        Require(body.Contains("vcode_input=demo") && body.Contains("vcode_str=ref" + Challenges)
                            && Challenges > 0, "stale challenge");
                    var res = Json(new { errno = Mode == "deny" ? 26 : Mode == "captcha" ||
                        (Mode is "interactive" or "external" && Logins == 1) ? -20 : 0 });
                    if (Mode != "missing") res.Headers.TryAddWithoutValidation("Set-Cookie", "SBOXTKN=demo; Domain=.baidu.com; Path=/; Secure; HttpOnly");
                    return res;
                }
                Require(uri.Host == "drive-m.quark.cn" && uri.AbsolutePath.EndsWith("/secret/v2/login") &&
                    JsonDocument.Parse(body).RootElement.GetProperty("secret_pwd").GetString() == Sample, "Quark login");
                if (Mode == "type") return Quark(new { succ = "true", token = "demo" });
                return Quark(new { succ = Mode != "deny", token = Mode == "missing" ? "" : "demo" });
            }
            Require(Logins == (Mode == "interactive" ? 2 : 1) && (baidu ? cookie == "normal=demo; SBOXTKN=demo" && grant == "" :
                cookie == "normal=demo" && grant == "demo"), "wrong private grant");
            var cdn = baidu ? "https://img.bdstatic.com" : "https://img.alicdn.com";
            if (Mode == "expired") return baidu ? Json(new { errno = -6 }) : Json(new { code = 24005, status = 403 });
            if (uri.AbsolutePath == "/api/filemanager" || uri.AbsolutePath.EndsWith("/file/delete"))
            {
                Deletes++;
                Require(req.Method == HttpMethod.Post && req.Content != null, "delete request");
                if (Mode == "timeout") throw new HttpRequestException();
                if (baidu)
                {
                    string form = Uri.UnescapeDataString(await req.Content!.ReadAsStringAsync(ct));
                    Require(uri.Host == "pan.baidu.com" && query.Contains("opera=delete") &&
                        form == "filelist=[\"/_pcs_.safebox/album/clip.avi\"]", "wrong hidden path");
                    return Json(new { errno = 0 });
                }
                var body = await req.Content!.ReadFromJsonAsync<JsonElement>(ct);
                Require(body.GetProperty("filelist").EnumerateArray().Single().GetString() == "v", "wrong private id");
                return Quark(new { task_id = "mock" });
            }
            if (uri.AbsolutePath.EndsWith("/task")) return Quark(new { status = 2 });
            if (uri.AbsolutePath.EndsWith("/file/download"))
            {
                Require(!baidu && uri.Host == "drive-m.quark.cn", "download endpoint");
                var id = (await req.Content!.ReadFromJsonAsync<JsonElement>(ct)).GetProperty("fids")[0].GetString();
                return Quark(new[] { new { fid = id, download_url = cdn + (id == "v" ? "/video" : "/image") } });
            }
            if (uri.AbsolutePath == "/api/filemetas")
            {
                var path = JsonSerializer.Deserialize<string[]>(query.Split("target=")[1])!.Single();
                Require(baidu && path.StartsWith(Hidden), "metadata scope");
                return Json(new { errno = 0, info = new[] { new { path, dlink = cdn + (Photo.VideoFile(path) ? "/video" : "/image") } } });
            }
            Lists++;
            bool nested = query.Contains(baidu ? "dir=" + Hidden + "album/" : "pdir_fid=dir");
            if (nested && Mode == "delete" && Deletes == 1)
                return baidu ? Json(new { errno = 0, list = Array.Empty<object>() }) : Quark(new { list = Array.Empty<object>() }, 0);
            Require(nested || query.Contains(baidu ? "dir=" + Hidden + "&" : "pdir_fid=2&"), "private root");
            bool second = query.Contains(baidu ? "start=1&" : "_page=2&");
            if (second && Mode == "slow") await Task.Delay(Timeout.Infinite, ct);
            var name = nested ? "clip.avi" : second ? "album" : "photo.jpg";
            var parent = nested ? Hidden + "album/" : Hidden;
            int dir = name == "album" ? 1 : 0;
            if (baidu)
                return Json(new { errno = 0, has_more = nested || second ? 0 : 1, list = new[] {
                    new { server_filename = name, isdir = dir, path = (Mode == "foreign" ? "/" : parent) + name,
                        fs_id = Mode == "changed" ? 201 : 200, server_mtime = 1700000000,
                        size = nested ? Video.Length : 4, thumbs = new { url3 = cdn + "/thumb" } } } });
            return Quark(new { list = new[] { new { file_name = name, file_type = 1 - dir,
                updated_at = Mode == "changed" ? 1700000000001 : 1700000000000,
                fid = nested ? "v" : second ? "dir" : "pic", pdir_fid = Mode == "foreign" ? "0" : nested ? "dir" : "2",
                size = nested ? Video.Length : 4, thumbnail = cdn + "/thumb" } } }, nested ? 1 : 2);
        }
    }

    static async Task Protocol(bool baidu, byte[] png)
    {
        if (baidu)
        {
            await BaiduChallengeTests.Verify(png);
            foreach (var mode in new[] { "cancel", "external", "rejected" })
            {
                var challenge = new Server(true, png) { Mode = mode == "external" ? mode : "captcha" };
                using var pendingLogin = (BaiduPrivateDrive)challenge.Open();
                pendingLogin.PromptCaptcha = async (load, ct) =>
                {
                    await load(ct);
                    return mode == "cancel" ? null : "demo";
                };
                await Fails<PrivateSpaceException>(() => pendingLogin.Unlock(Sample, default));
                Require(challenge.Logins == (mode == "rejected" ? 2 : 1) && challenge.Lists == 0 && challenge.Challenges == 1,
                    "cancelled, redirected or rejected captcha");
            }
        }
        foreach (var mode in new[] { "changed", "timeout", "unchanged", "delete" })
        {
            var remote = new Server(baidu, png);
            using var scope = remote.Open();
            await scope.Unlock(Sample, default);
            var gallery = new PrivateGalleryViewModel(scope);
            await gallery.Scan(scope.Top, true, default);
            remote.Mode = mode;
            var removed = await scope.DeleteVerified([gallery.Photos.Single(p => p.IsVideo)], default);
            Require(removed.Count == (mode == "delete" ? 1 : 0) && remote.Deletes == (mode == "changed" ? 0 : 1),
                "wrong delete confirmation " + mode);
        }
        foreach (var mode in new[] { "deny", "missing", "redirect", baidu ? "captcha" : "type", baidu ? "deny" : "unregistered" }.Distinct())
        {
            var mock = new Server(baidu, png) { Mode = mode };
            using var denied = mock.Open();
            await Fails<PrivateSpaceException>(() => denied.Unlock(Sample, default));
            Require(denied.Lifetime.IsCancellationRequested && mock.Lists == 0 &&
                mock.Logins == (mode == "unregistered" ? 0 : 1), "denial/retry");
        }
        var server = new Server(baidu, png);
        var late = new Server(baidu, png) { Mode = "late" };
        using var abandoned = late.Open();
        using var abort = new CancellationTokenSource();
        var auth = abandoned.Unlock(Sample, abort.Token);
        await late.Submitted.Task;
        abort.Cancel();
        late.Respond.SetResult();
        await Fails<OperationCanceledException>(() => auth);
        Require(abandoned.Lifetime.IsCancellationRequested && late.Lists == 0, "late login accepted");
        using var drive = server.Open();
        await Fails<InvalidOperationException>(() => drive.Folders(drive.Top, default));
        await drive.Unlock(Sample, default);
        Require(server.Lists == 0, "auto scan");
        await Fails<InvalidOperationException>(() => drive.Folders(new("0", ""), default));
        var folders = await drive.Folders(drive.Top, default);
        Require(folders.Media == MediaKind.Photo && folders.Folders.Single().Path == "album/", "directory pagination");
        var selection = new PrivateGalleryViewModel(drive);
        await selection.Scan(folders.Folders.Single(), false, default);
        Require(selection.Photos.Single().IsVideo, "folder selection");
        var catalog = new PrivateGalleryViewModel(drive);
        await catalog.Scan(drive.Top, true, default);
        Require(catalog.Photos.Count == 2 && catalog.Photos[1].Path == "album/clip.avi" && drive.Cache == null, "recursion");
        var photo = catalog.Photos[0];
        Require((await drive.Read(photo, true, default)).SequenceEqual(png) && server.Originals == 0, "thumbnail");
        Require((await drive.Read(photo, false, default)).SequenceEqual(png) && server.Originals == 1, "full image");
        using var stream = await drive.OpenVideo(catalog.Photos[1], default);
        Require(!stream.Progressive && stream.ReadByte() == 1 && server.Ranges == 1, "memory video");
        server.Mode = "expired";
        await Fails<PrivateSpaceException>(() => drive.Folders(drive.Top, default));
        await Fails<OperationCanceledException>(() => drive.Read(photo, true, default));
        await Fails<OperationCanceledException>(() => Task.FromResult(stream.ReadByte()));
        using var foreign = new Server(baidu, png) { Mode = "foreign" }.Open();
        await foreign.Unlock(Sample, default);
        await Fails<PrivateSpaceException>(() => foreign.Folders(foreign.Top, default));
        using var account = new CancellationTokenSource();
        using var cloud = new CancellationTokenSource();
        using var slow = new Server(baidu, png) { Mode = "slow" }.Open(account.Token, cloud.Token);
        await slow.Unlock(Sample, default);
        var pending = new PrivateGalleryViewModel(slow);
        using var cancel = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        pending.Appended += _ => cancel.Cancel();
        await pending.Scan(slow.Top, true, cancel.Token);
        Require(pending.Photos.Count == 1 && !slow.Lifetime.IsCancellationRequested, "cancel retains results");
        (baidu ? account : cloud).Cancel();
        Require(slow.Lifetime.IsCancellationRequested, "cloud/account lock");
    }

    public static void Verify(string folder, string imagePath)
    {
        var png = File.ReadAllBytes(imagePath);
        foreach (bool baidu in new[] { true, false })
            Task.Run(() => Protocol(baidu, png)).WaitAsync(TimeSpan.FromSeconds(12)).GetAwaiter().GetResult();
        Console.WriteLine("Both synthetic providers passed.");
        var auth = new Server(true, png) { Mode = "interactive" };
        using var login = new PrivateUnlockDialog("百度隐藏空间", () => auth.Open(), default);
        using var challenge = new System.Windows.Forms.Timer { Interval = 100 };
        challenge.Tick += (_, _) =>
        {
            var dialog = Application.OpenForms.OfType<BaiduCaptchaDialog>().FirstOrDefault();
            if (dialog?.Controls.OfType<PictureBox>().Single().Image == null) return;
            if (auth.Challenges == 1)
            {
                dialog.Controls.OfType<AntdUI.Button>().Single(b => b.Text == "换一张").PerformClick();
                return;
            }
            challenge.Stop();
            Program.Capture(dialog, "private-challenge");
            dialog.Controls.OfType<AntdUI.Input>().Single().Text = "demo";
            dialog.Controls.OfType<AntdUI.Button>().Single(b => b.Text == "提交验证").PerformClick();
        };
        challenge.Start();
        login.Shown += (_, _) => login.BeginInvoke(() =>
        {
            Program.Capture(login, "private-unlock");
            var password = login.Controls.OfType<AntdUI.Input>().Single();
            Require(password.UseSystemPasswordChar, "masked input");
            password.Text = Sample;
            login.Controls.OfType<AntdUI.Button>().Single(b => b.Text == "验证并选择目录").PerformClick();
            Require(string.IsNullOrEmpty(password.Text), "password field not cleared");
        });
        using var watchdog = new System.Windows.Forms.Timer { Interval = 10000 };
        watchdog.Tick += (_, _) =>
        {
            foreach (var f in Application.OpenForms.Cast<Form>().Reverse().ToArray()) f.Close();
        };
        watchdog.Start();
        Require(login.ShowDialog() == DialogResult.OK && login.Session != null, "unlock dialog");
        Require(auth.Logins == 2 && auth.Challenges == 2, "challenge refresh");
        using var session = login.Session!;
        using var browser = new PrivateGallery(session, true);
        browser.Show();
        Pump(() => browser.Visible);
        using var confirm = new System.Windows.Forms.Timer { Interval = 100 };
        confirm.Tick += (_, _) =>
        {
            var picker = Application.OpenForms.OfType<ScanPicker>().FirstOrDefault();
            if (picker == null) return;
            confirm.Stop();
            picker.Controls.OfType<AntdUI.Button>().Single(b => b.Text == "开始扫描").PerformClick();
        };
        confirm.Start();
        browser.Choose();
        var wall = browser.Controls.OfType<Wall>().Single();
        Pump(() => wall.Index(new Point(310, 40)) == 1 && !wall.LoadingTiles);
        Program.Capture(browser, "private-gallery");
        AntdUI.Button FindButton(string caption) =>
            browser.Controls.OfType<AntdUI.Button>().Single(b => b.Text == caption);
        var privateTree = browser.Controls.OfType<AntdUI.Tree>().Single();
        Pump(() => privateTree.Items.Count == 1 && privateTree.Items[0].Sub.Count == 1);
        privateTree.Select(privateTree.Items[0].Sub[0]);
        Pump(() => wall.Index(new Point(310, 40)) < 0 && wall.Index(new Point(20, 40)) == 0);
        privateTree.Select(privateTree.Items[0]);
        var tabs = browser.Controls.OfType<AntdUI.Panel>().Single();
        tabs.Controls.OfType<AntdUI.Button>().Single(b => b.Text == "视频").PerformClick();
        Pump(() => wall.Index(new Point(310, 40)) < 0);
        tabs.Controls.OfType<AntdUI.Button>().Single(b => b.Text == "全部").PerformClick();
        Pump(() => wall.Index(new Point(310, 40)) == 1);
        FindButton("批量选择").PerformClick();
        FindButton("全选当前").PerformClick();
        Require(wall.Selection?.Count == 2, "select all private media");
        using var remove = new System.Windows.Forms.Timer { Interval = 100 };
        remove.Tick += (_, _) =>
        {
            var dialog = Application.OpenForms.OfType<PrivateDeleteDialog>().FirstOrDefault();
            if (dialog == null) return;
            remove.Stop();
            var sync = dialog.Controls.OfType<AntdUI.Checkbox>().Single();
            Require(!sync.Checked, "destructive action selected by default");
            Program.Capture(dialog, "private-delete");
            sync.Checked = true;
            Require(dialog.Controls.OfType<AntdUI.Label>().Any(l => l.Text?.Contains("永久删除") == true), "warning");
            sync.Checked = false;
            dialog.Controls.OfType<AntdUI.Button>().Single(b => b.Text == "从本次照片墙移除").PerformClick();
        };
        remove.Start();
        FindButton("删除 (2)").PerformClick();
        Pump(() => wall.Index(new Point(20, 40)) < 0 && FindButton("撤销移除").Visible);
        Require(auth.Deletes == 0, "local remove touched remote");
        FindButton("撤销移除").PerformClick();
        Pump(() => wall.Index(new Point(310, 40)) == 1);
        Console.WriteLine("PASS manual challenge refresh, filtered private gallery, batch remove and undo.");
        bool previewed = false;
        using var expire = new System.Windows.Forms.Timer { Interval = 100 };
        expire.Tick += (_, _) =>
        {
            var preview = Application.OpenForms.OfType<Preview>().FirstOrDefault();
            if (preview?.Controls.OfType<PictureBox>().FirstOrDefault()?.Image == null) return;
            expire.Stop();
            previewed = !preview.Controls.OfType<AntdUI.Button>().Any(button => button.Visible && button.Text == "下载原图");
            session.Lock();
        };
        expire.Start();
        browser.OpenMedia(0);
        Pump(() => !browser.Visible);
        watchdog.Stop();
        Require(previewed && !Application.OpenForms.OfType<Preview>().Any(), "locked in preview");
        var videoServer = new Server(true, png) { Video = VideoTests.Clip(300) };
        using var videoSession = videoServer.Open();
        Task.Run(() => videoSession.Unlock(Sample, default)).GetAwaiter().GetResult();
        using var second = new PrivateGallery(videoSession, true);
        second.Show();
        watchdog.Interval = 18000;
        watchdog.Start();
        confirm.Start();
        second.Choose();
        var videoWall = second.Controls.OfType<Wall>().Single();
        Pump(() => videoWall.Index(new Point(310, 40)) == 1);
        using var lockPlayer = new System.Windows.Forms.Timer { Interval = 100 };
        bool playing = false;
        lockPlayer.Tick += (_, _) =>
        {
            var player = Application.OpenForms.OfType<VideoPreview>().FirstOrDefault();
            if (player == null) return;
            var controls = player.Bar.Controls;
            if (controls.OfType<AntdUI.Slider>().Single(c => c.AccessibleName == "播放进度").Value == 0) return;
            playing = !controls.OfType<AntdUI.Button>().Any(b => b.Visible && b.AccessibleName == "另存为");
            lockPlayer.Stop();
            videoSession.Lock();
        };
        lockPlayer.Start();
        second.OpenMedia(1);
        Pump(() => !second.Visible);
        watchdog.Stop();
        Require(playing && !Application.OpenForms.OfType<VideoPreview>().Any(), "private streaming / lock during playback");
        Require(videoServer.VideoBytes > 0 && videoServer.VideoBytes < videoServer.Video.Length, "full download before playback");
        Console.WriteLine($"Private video started and locked after {videoServer.VideoBytes}/{videoServer.Video.Length} bytes.");
        using var main = new MainWindow(folder);
        main.Show();
        Pump(() => main.Ready.IsCompleted);
        main.Navigate(2);
        main.AttachDrive(OnlineTests.Create(2, png));
        main.ToggleFolders();
        Pump(() => main.FolderTree.Items.Any(item => item.Tag is MainWindow.PrivateBranch { Provider: 2 }));
        Application.DoEvents();
        Program.Capture(main, "private-entry");
        var entry = main.Controls.OfType<AntdUI.Panel>().SelectMany(c => c.Controls.OfType<AntdUI.Button>())
            .Single(b => b.Text == "百度隐藏空间");
        Require(entry.Visible, "missing entry");
        main.Navigate(0);
        Require(!entry.Visible, "entry on local gallery");
        main.Close();
        Console.WriteLine("Private window, directory selection, gallery and lock passed.");
    }

    static void Pump(Func<bool> until)
    {
        long end = Environment.TickCount64 + 5000;
        do
        {
            Application.DoEvents();
            Thread.Sleep(20);
            if (until()) return;
        } while (Environment.TickCount64 < end);
        throw new TimeoutException("Private gallery UI did not settle");
    }
}
