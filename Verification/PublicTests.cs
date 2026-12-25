using LibVLCSharp.Shared;
using System.Net;
using System.Net.Http.Json;
using PhotoVault;

static class PublicTests
{
    const string revision = "abcdef0123456789abcdef0123456789abcdef01";
    sealed class Fixture : HttpMessageHandler
    {
        internal int Calls, Media;
        internal bool Limited, Authenticated;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage req, CancellationToken ct)
        {
            if (req.Headers.Authorization?.Parameter != (Authenticated && req.RequestUri!.Host == "api.github.com" ? "fixture" : null) ||
                 req.Headers.Contains("Cookie") || req.Method != HttpMethod.Get)
                throw new Exception("anonymous isolation");
            var uri = req.RequestUri!;
            if (uri.Host == "raw.githubusercontent.com")
            {
                Media++;
                string path = Uri.UnescapeDataString(uri.AbsolutePath);
                if (uri.Fragment != "" || uri.Query != "" || !path.StartsWith("/u/photos/" + revision + "/") ||
                    !(path.EndsWith("/旅行/a #1.jpg") || path.EndsWith("/b.mp4"))) throw new Exception("unsafe path " + path);
                return Task.FromResult(new HttpResponseMessage { Content = new ByteArrayContent([11,22,33]) });
            }
            if (uri.Host != "api.github.com") throw new Exception("wrong host");
            Calls++;
            HttpResponseMessage response = new();
            if (Limited) response.StatusCode = HttpStatusCode.Forbidden;
            else response.Content = uri.PathAndQuery switch
            {
                "/user/repos?per_page=100&sort=updated&page=1" when Authenticated => JsonContent.Create(Array.Empty<object>()),
                "/repos/u/photos" => JsonContent.Create(new { full_name = "u/photos", default_branch = "master", @private = false }),
                "/repos/u/photos/commits/master" => JsonContent.Create(new { sha = revision, commit = new { tree = new { sha = "root" } } }),
                "/repos/u/photos/git/trees/root?recursive=1" => JsonContent.Create(new { truncated = false, tree = new[]
                {
                    new { type="blob", mode="100644", path="旅行/a #1.jpg", size=3, sha="1" },
                    new { type="blob", mode="100644", path="b.mp4", size=3, sha="2" },
                    new { type="blob", mode="120000", path="alias.jpg", size=6, sha="3" },
                    new { type="blob", mode="100644", path="readme.md", size=6, sha="4" }
                }}),
                _ => throw new Exception("unexpected API " + uri)
            };
            response.Headers.Add("X-RateLimit-Limit", "60");
            response.Headers.Add("X-RateLimit-Remaining", Limited ? "0" : (60 - Calls).ToString());
            response.Headers.Add("X-RateLimit-Reset", DateTimeOffset.Now.AddMinutes(5).ToUnixTimeSeconds().ToString());
            return Task.FromResult(response);
        }
    }

    public static void Verify(string folder)
    {
        var store = new GitHubSession(folder);
        try
        {
            var handler = new Fixture();
            using var guest = Cloud.Public(handler);
            foreach (var bad in new[] {"https://github.com.bad.com/u/photos", "x/..", "https://github.com/a/b/tree/main", "", "a/b?token=bad"})
            {
                try { Cloud.RepositoryName(bad); throw new Exception("bad address accepted"); }
                catch (FormatException) { }
            }
            var repo = SessionTests.Read(guest.OpenPublic("https://github.com/u/photos.git", default));
            var files = SessionTests.Read(guest.Scan(repo, default));
            if (files.Count != 2 || !files[1].IsVideo || !guest.GuestStatus.Contains("57/60")) throw new Exception("scan/quota");
            foreach (var file in files)
                if (!SessionTests.Read(guest.Read(repo, file.Blob!, default)).SequenceEqual(new byte[] {11,22,33})) throw new Exception("read");
            try { SessionTests.Finish(guest.Create("private", default)); throw new Exception("guest write"); }
            catch (InvalidOperationException) { }
            if (handler.Calls != 3 || handler.Media != 2) throw new Exception("API budget");
            handler.Limited = true;
            try { SessionTests.Finish(guest.Scan(repo, default)); throw new Exception("no limit"); }
            catch (Exception e) when (e.Message.Contains("额度已用完") && e.Message.Contains("恢复")) { }
            store.Save("fixture", "u", new("u/private", "main", true));
            guest.Remember(store, "", repo);
            var saved = store.Load()!.Value;
            using (saved.Client)
                if (!saved.Client.Anonymous || saved.Repository != repo) throw new Exception("guest restore");
            using (var main = new MainWindow(folder))
            {
                main.Show(); SessionTests.Finish(main.Ready);
                SessionTests.Finish(main.Logout());
                main.Close();
            }
            var prior = store.Load()!.Value;
            using (prior.Client)
                if (prior.Client.Anonymous || prior.Repository?.Name != "u/private") throw new Exception("lost login");
            using var dialog = new Connect(null, "");
            dialog.Show(); Application.DoEvents(); Program.Capture(dialog, "connect");
            var buttons = dialog.Controls.OfType<AntdUI.Panel>().Single().Controls.OfType<AntdUI.Button>();
            buttons.Single(b => b.Text == "我的仓库").PerformClick(); Application.DoEvents();
            if (!buttons.Single(b => b.Text == "令牌登录").Visible) throw new Exception("member view");
            Program.Capture(dialog, "connect-login");
            buttons.Single(b => b.Text == "公开仓库").PerformClick(); Application.DoEvents();
            if (!buttons.Single(b => b.Text == "打开公开图库").Visible) throw new Exception("public view");
            dialog.Close();
            var authenticated = new Fixture { Authenticated = true };
            using var member = new Cloud("fixture", authenticated);
            using var signed = new Connect(member, "u", "u/photos");
            signed.Show(); Application.DoEvents();
            var panel = signed.Controls.OfType<AntdUI.Panel>().Single();
            var tabs = panel.Controls.OfType<AntdUI.Button>();
            tabs.Single(b => b.Text == "公开仓库").PerformClick(); Application.DoEvents();
            var check = panel.Controls.OfType<AntdUI.Checkbox>().Single();
            if (!check.Visible || check.Checked) throw new Exception("public login opt-in");
            check.Checked = true;
            Application.DoEvents(); Program.Capture(signed, "connect-public-account");
            tabs.Single(b => b.Text == "打开公开图库").PerformClick();
            var stop = DateTime.UtcNow.AddSeconds(10);
            while (!panel.Enabled && DateTime.UtcNow < stop) { Application.DoEvents(); Thread.Sleep(10); }
            if (signed.Session != member || signed.Account != "u" || signed.Selected != repo || signed.PublicFiles?.Count != 2)
                throw new Exception("signed-in public repository");
            using (var stream = SessionTests.Read(member.OpenVideo(repo, signed.PublicFiles[1], default, _ => { })))
                if (stream.ReadByte() != 11 || authenticated.Media != 1) throw new Exception("signed public streaming");
            signed.Close();
            Console.WriteLine("PASS anonymous photo/video, raw paths, quota/reset, login isolation, signed public access and UI");
        }
        finally { store.Forget(); }
    }

    // Opt-in network test. Decode the OpenCV sample without a video window or sound.
    public static void LiveVideo(string folder)
    {
        using var guest = Cloud.Public();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(90));
        var ct = timeout.Token;
        var repo = guest.OpenPublic("opencv/opencv", ct).GetAwaiter().GetResult();
        var files = guest.Scan(repo, ct).GetAwaiter().GetResult();
        var sample = files.Single(p => p.Path == "samples/data/vtest.avi" && p.IsVideo && p.Size < 16 * 1024 * 1024);
        int playbackBytes = 0;
        using (var stream = guest.OpenVideo(repo, sample, ct, n => playbackBytes += n).GetAwaiter().GetResult())
        {
            var head = new byte[256];
            stream.ReadExactly(head);
            if (playbackBytes == 0 || playbackBytes >= sample.Size) throw new Exception("non-streaming playback");
            Console.WriteLine($"PASS live streaming, started at {playbackBytes}/{sample.Size}, progressive={stream.Progressive}");
            if (!stream.Progressive) { stream.Seek(-256, SeekOrigin.End); stream.ReadExactly(head); }
        }
        var cover = guest.VideoThumbnail(repo, sample, ct).GetAwaiter().GetResult();
        using var thumb = Images.Thumbnail(cover);
        if (thumb.Width < 20 || thumb.Height < 20) throw new Exception("no video cover");
        if (guest.VideoThumbnail(repo, sample, ct).GetAwaiter().GetResult() != cover) throw new Exception("cover cache");
        Console.WriteLine($"PASS GitHub video thumbnail {thumb.Width}x{thumb.Height} and cache");
        RuntimeAssets.InitializeVideo();
        using var engine = new LibVLC("--quiet", "--vout=dummy", "--no-audio", "--no-metadata-network-access");
        int downloaded = 0;
        using var remote = guest.OpenVideo(repo, sample, ct, n => Interlocked.Add(ref downloaded, n)).GetAwaiter().GetResult();
        using var input = new PlaybackInput(remote);
        using var media = new Media(engine, input);
        using var player = new MediaPlayer(engine);
        try
        {
            if (!player.Play(media)) throw new Exception("cannot start playback");
            var until = DateTime.UtcNow.AddSeconds(30);
            while (media.Statistics.DecodedVideo < 5 && DateTime.UtcNow < until && !input.Failed) Thread.Sleep(40);
            var frames = media.Statistics.DecodedVideo;
            int bytes = Volatile.Read(ref downloaded);
            Console.WriteLine($"Live {repo.Name} {sample.Path}: {frames} frames decoded using {bytes}/{sample.Size} bytes");
            if (frames < 5 || bytes <= 0 || bytes >= sample.Size || input.Failed) throw new Exception("VLC playback did not stream");
            Console.WriteLine("PASS VLC decoded remote video before download completed");
        }
        finally { timeout.Cancel(); player.Stop(); }
    }

    public static void Live()
    {
        using var guest = Cloud.Public();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(80));
        var ct = timeout.Token;
        var repository = guest.OpenPublic("github/explore", ct).GetAwaiter().GetResult();
        var photos = guest.Scan(repository, ct).GetAwaiter().GetResult();
        var image = photos.First(p => p.Size > 1024 && p.Size < 102400 && p.Path.EndsWith(".png"));
        var bytes = guest.Read(repository, image.Blob!, ct).GetAwaiter().GetResult();
        using var bitmap = Images.Thumbnail(bytes);
        Console.WriteLine($"PASS live {repository.Name} {photos.Count} items + PNG {bitmap.Width}x{bitmap.Height} {guest.GuestStatus}");
    }
}
