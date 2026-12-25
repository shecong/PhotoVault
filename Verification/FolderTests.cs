using System.Net;
using PhotoVault;

static class FolderTests
{
    sealed class MediaServer(byte[] clip, byte[] picture) : HttpMessageHandler
    {
        public int Starts, ImageRequests, Links, Raw;
        public long Traffic;
        public bool IgnoreRange, ExpireLink;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var uri = request.RequestUri!;
            if (uri.Host == "raw.githubusercontent.com")
            {
                if (request.Headers.Authorization != null || uri.AbsolutePath != "/demo/memories/main/video.avi")
                    throw new Exception("unexpected media credential or URL");
                if (ExpireLink)
                {
                    ExpireLink = false;
                    return Task.FromResult(new HttpResponseMessage(HttpStatusCode.Forbidden));
                }
                Raw++;
            }
            else
            {
                if (request.Headers.Authorization?.Parameter != "fixture" || uri.Host != "api.github.com")
                    throw new Exception("untrusted GitHub request");
                if (uri.AbsolutePath.StartsWith("/repos/demo/memories/contents/"))
                {
                    Links++;
                    return Task.FromResult(new HttpResponseMessage { Content = System.Net.Http.Json.JsonContent.Create(new {
                        sha = "clip", download_url = "https://raw.githubusercontent.com/demo/memories/main/video.avi?token=short"
                    }) });
                }
                if (!uri.AbsolutePath.StartsWith("/repos/demo/memories/git/blobs/"))
                    throw new Exception("unexpected request");
            }
            if (uri.AbsolutePath.EndsWith("picture"))
            {
                ImageRequests++;
                return Task.FromResult(new HttpResponseMessage { Content = new ByteArrayContent(picture) });
            }
            var range = request.Headers.Range?.Ranges.Single() ?? throw new Exception("cover needs byte ranges");
            Starts++;
            if (IgnoreRange) return Task.FromResult(new HttpResponseMessage { Content = new ByteArrayContent(clip) });
            long start = range.From!.Value, end = range.To!.Value;
            var bytes = checked((int)(end - start + 1));
            Interlocked.Add(ref Traffic, bytes);
            var content = new ByteArrayContent(clip, (int)start, bytes);
            content.Headers.ContentRange = new(start, end, clip.LongLength);
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.PartialContent) { Content = content });
        }
    }

    static void WaitFor(Func<bool> ready, [System.Runtime.CompilerServices.CallerArgumentExpression("ready")] string? action = null)
    {
        var end = DateTime.UtcNow.AddSeconds(7);
        while (!ready() && DateTime.UtcNow < end) { Application.DoEvents(); Thread.Sleep(15); }
        if (!ready()) throw new Exception("Timed out waiting for " + action);
    }

    static void PaintWall(Wall wall)
    {
        // WM_PAINT may be deferred when the test window is fully covered.
        using var frame = new Bitmap(wall.Width, wall.Height);
        wall.DrawToBitmap(frame, wall.ClientRectangle);
    }

    internal static void VerifyStreamingPlayer(byte[] clip)
    {
        var server = new MediaServer(clip, []);
        using var client = new Cloud("fixture", server);
        var repo = new Library("demo/memories", "main", true);
        var file = new Photo("video.avi", clip.Length, default, "clip");
        using var player = new VideoPreview(new VideoPlaylist([file], 0), item => new VideoSource(
            (_, _, _) => throw new Exception("player requested the entire file"),
            OpenStream: (ct, received) => client.OpenVideo(repo, item, ct, received)));
        player.Show();
        var slider = player.Bar.Controls.OfType<AntdUI.Slider>().Single(c => c.AccessibleName == "播放进度");
        WaitFor(() => slider.Enabled && slider.Value > 0);
        var initial = Interlocked.Read(ref server.Traffic);
        if (initial <= 0 || initial >= clip.Length) throw new Exception("GitHub downloaded the whole file first");
        slider.Value = 800;
        player.SeekToSlider();
        WaitFor(() => slider.Value > 805);
        player.BeginInvoke(player.Close);
        WaitFor(() => player.IsDisposed);
        if (server.Traffic >= clip.Length || server.Links != 1 || server.Raw != server.Starts) throw new Exception("GitHub seek");
        Console.WriteLine($"PASS GitHub player started after {initial}/{clip.Length} bytes, seek to 80%, closed at {server.Traffic} bytes");
    }

    public static void Verify(string folder, string imagePath)
    {
        var clip = VideoTests.Clip(120);
        // Put a color bar test card in the first raw AVI frames to check the decoded picture.
        var frame = clip.AsSpan().IndexOf("00db"u8) + 8;
        for (int i = 0; i < 6; i++, frame += 160 * 120 * 3 + 8)
            for (int y = 0; y < 120; y++)
                for (int x = 0; x < 160; x++)
                {
                    int offset = frame + (y * 160 + x) * 3;
                    clip[offset] = (byte)(x < 80 ? 220 : 40);
                    clip[offset + 1] = (byte)(x % 80 < 40 ? 150 : 210);
                    clip[offset + 2] = (byte)(x < 80 ? 25 : 240);
                }
        var photo = File.ReadAllBytes(imagePath);
        var server = new MediaServer(clip, photo);
        var repo = new Library("demo/memories", "main", true);
        var video = new Photo("旅行/杭州/湖畔傍晚 · 沿着湖边散步看落日 & 远山的倒影 2026.avi", clip.Length, default, "clip");
        var still = new Photo("旅行/杭州/西湖.png", photo.Length, default, "picture");
        var withCover = video with { Path = "旅行/成都/街景.avi", Thumb = "picture" };
        var files = new List<Photo> { video, still, withCover, still with { Path = "旅行计划/地图.png" }, still with { Path = "日常.png" } };
        var index = FolderIndex.Build(files, 1, default);
        var trip = index.Root.Children["旅行"];
        if (index.Root.Count != 5 || trip.Count != 3 || trip.Children.Count != 2) throw new Exception("counts");
        var gallery = new GalleryViewModel { Source = 1, Folder = trip.Scope, Filter = MediaKind.Video };
        gallery.Catalogs[1] = files;
        gallery.Apply("湖");
        if (gallery.Results.Single() != video || gallery.CaptureFilter()(files[3])) throw new Exception("folder+query+kind");
        var local = new FolderScope(0, 0, "C:/Users/Demo/");
        if (!local.Contains(still with {Path = @"c:\users\DEMO\test.png"}) ||
            local.Contains(still with {Path = @"C:\Users\demo2\a.png"})) throw new Exception("local path");
        index = FolderIndex.Build([still with {Origin=2}, still with {Origin=3}], 4, default);
        var sub = index.Root.Children["百度网盘"].Children["旅行"].Scope!;
        if (!sub.Contains(still with {Origin=2}) || sub.Contains(still with {Origin=3})) throw new Exception("all drives mix");
        var hash = "photovault/originals/20260402/" + new string('a',64) + "/foo.avi";
        index = FolderIndex.Build([video with { Path=hash }], 1, default);
        if (index.Root.Children["photovault"].Children["originals"].Children["20260402"].Children.Count != 0)
            throw new Exception("internal hash folder");

        using var main = new MainWindow(folder);
        main.Show(); SessionTests.Finish(main.Ready);
        var client = new Cloud("fixture", server);
        var builtIn = SessionTests.Read(client.VideoThumbnail(repo, withCover, default));
        if (!builtIn.SequenceEqual(photo) || server.Starts != 0) throw new Exception("did not prefer thumbnail");
        var bytes = SessionTests.Read(client.VideoThumbnail(repo, video, default));
        using var cover = Images.Thumbnail(bytes);
        if (cover.Width != 160 || cover.Height != 120 || server.Starts == 0 || server.Traffic >= clip.Length)
            throw new Exception($"video cover dimensions or traffic: {cover.Size}, {server.Traffic}/{clip.Length}");
        if (server.Links != 1 || server.Raw != server.Starts) throw new Exception("temporary video link");
        int downloaded = 0;
        using (var live = SessionTests.Read(client.OpenVideo(repo, video, default, n => downloaded += n)))
        {
            server.ExpireLink = true;
            live.Seek(-128, SeekOrigin.End);
            var last = new byte[128];
            live.ReadExactly(last);
            if (!last.SequenceEqual(clip.TakeLast(128)) || downloaded >= clip.Length || server.Links != 3 || server.Raw != server.Starts)
                throw new Exception("private seek downloaded unwanted blocks");
        }
        int originalCalls = server.Starts;
        main.AttachGitHub(client, "demo", repo, files);
        main.Navigate(1);
        WaitFor(() => main.Results.Count == 5);
        main.ToggleFolders();
        WaitFor(() => main.FolderTree.Items.Count > 0 && main.FolderTree.Items[0].Sub.Any(x => x.Name == "旅行"));
        // AntdUI attaches the child items when it finishes laying out the expanded root.
        SessionTests.Finish(Task.Delay(350));
        main.FolderTree.Refresh();
        var root = main.FolderTree.Items[0];
        var node = root.Sub.Single(x => x.Name == "旅行");
        node.Expand = true;
        WaitFor(() => node.Sub.Count == 2);
        main.FolderTree.Select(node);
        WaitFor(() => main.Results.Count == 3);
        SessionTests.Finish(Task.Delay(500));
        var wall = main.FolderTree.Parent!.Controls.OfType<Wall>().Single();
        PaintWall(wall);
        WaitFor(() => main.Results.All(wall.Ready));
        int tile = wall.GridWidth / wall.Columns, pos = main.Results.ToList().IndexOf(video);
        wall.TrackFilename(new Point((pos % wall.Columns) * tile + 10, (pos / wall.Columns) * tile + 10));
        if (wall.HoveredFilename != video.Name) throw new Exception("hover name");
        Program.Capture(main, "github-folders");
        SessionTests.Finish(main.ToggleSidebar());
        SessionTests.Finish(Task.Delay(220));
        if (main.SidebarWidth != 68 || !main.FolderTree.Visible || wall.HoveredFilename != null) throw new Exception("compact sidebar");
        Program.Capture(main, "sidebar-narrow");
        main.Size = main.MinimumSize;
        SessionTests.Finish(Task.Delay(200));
        Program.Capture(main, "github-folders-compact");
        main.FolderTree.Select(node.Sub.Single(x => x.Name == "杭州"));
        main.SelectMedia(MediaKind.Video);
        if (main.Results.Single() != video) throw new Exception("folder selection");
        main.FolderTree.Select(root);
        if (main.Results.Count != 2 || server.Starts != originalCalls) throw new Exception("filter reset or repeated cover fetch");
        main.ToggleFolders();
        main.SelectMedia(MediaKind.None);
        main.Navigate(0);
        if (main.FolderTree.Items.Count != 0 || main.FolderTree.Visible) throw new Exception("retained folder names");
        main.Close();
        using (var reopened = new MainWindow(folder))
        {
            reopened.Show(); SessionTests.Finish(reopened.Ready);
            if (reopened.SidebarWidth != 68) throw new Exception("remember compact sidebar");
            var noRequests = new MediaServer(clip, photo);
            reopened.AttachGitHub(new Cloud("fixture", noRequests), "demo", repo, files);
            var warm = System.Diagnostics.Stopwatch.StartNew();
            reopened.Navigate(1);
            var restored = reopened.FolderTree.Parent!.Controls.OfType<Wall>().Single();
            PaintWall(restored);
            WaitFor(() => restored.Ready(video) && restored.Ready(still) && restored.Ready(withCover));
            if (noRequests.Starts != 0 || noRequests.ImageRequests != 0) throw new Exception("unexpected cache miss");
            Console.WriteLine($"PASS disk thumbnails, {warm.ElapsedMilliseconds}ms without network, filename hover, persistent sidebar");
            SessionTests.Finish(reopened.ToggleSidebar());
            SessionTests.Finish(reopened.Logout());
            if (File.Exists(Path.Combine(folder, "github-previews.sqlite"))) throw new Exception("logout left previews");
            reopened.Close();
        }
        File.Delete(Path.Combine(folder, "general.json"));
        Console.WriteLine($"PASS folder tree, source isolation, recursive filtering, prebuilt and extracted covers, {server.Traffic}/{clip.Length} bytes");
        var sequential = new MediaServer(clip, photo) { IgnoreRange = true };
        using var other = new Cloud("fixture", sequential);
        var sequentialBytes = SessionTests.Read(other.VideoThumbnail(repo, video, default));
        if (sequentialBytes.Length == 0 || sequential.Starts != 1) throw new Exception("sequential video");
        int received = 0;
        Stream? saved;
        using (var stream = SessionTests.Read(other.OpenVideo(repo, video, default, n => received += n)))
        {
            var bytesRead = new byte[1024]; stream.ReadExactly(bytesRead);
            if (received >= clip.Length || !stream.Progressive) throw new Exception("full fallback");
            stream.Seek(400000, SeekOrigin.Begin); stream.ReadExactly(bytesRead);
            if (!bytesRead.SequenceEqual(clip.Skip(400000).Take(1024))) throw new Exception("sequential seek");
            int before = received;
            stream.Seek(0, SeekOrigin.Begin); stream.ReadExactly(bytesRead);
            if (received != before || !bytesRead.SequenceEqual(clip.Take(1024))) throw new Exception("sequential rewind");
            if (stream.TakeCompletedFile() != null) throw new Exception("incomplete file exposed");
            stream.Seek(-1, SeekOrigin.End);
            stream.ReadByte();
            saved = stream.TakeCompletedFile() ?? throw new Exception("lost completed file");
        }
        using var completed = saved;
        var played = video with { Blob = "another-clip" };
        var recovered = SessionTests.Read(other.CachePlayedVideo(repo, played, completed, default));
        if (SessionTests.Read(other.VideoThumbnail(repo, played, default)) != recovered || sequential.Starts != 2)
            throw new Exception("played original should not download again");
        Console.WriteLine("PASS GitHub sequential response and cover recovered from playback without additional requests");
    }
}
