using System.Net;
using System.Collections.Concurrent;
using Pandre.Core;
using PhotoVault;

static class TransferTests
{
    sealed class Server(byte[] file) : HttpMessageHandler
    {
        public readonly ConcurrentQueue<long> Starts = new();
        public bool IgnoreRange;
        public int Full;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            if (request.RequestUri!.AbsolutePath != "/original") throw new Exception("not the original link");
            var range = request.Headers.Range?.Ranges.Single();
            if (range == null || IgnoreRange)
            {
                Interlocked.Increment(ref Full);
                return Task.FromResult(new HttpResponseMessage { Content = new ByteArrayContent(file) });
            }
            long start = range.From!.Value, end = range.To!.Value;
            Starts.Enqueue(start);
            var content = new ByteArrayContent(file, (int)start, (int)(end - start + 1));
            content.Headers.ContentRange = new(start, end, file.LongLength);
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.PartialContent) { Content = content });
        }
    }

    static void Pump(Func<bool> condition, string stage)
    {
        var timer = System.Diagnostics.Stopwatch.StartNew();
        while (!condition())
        {
            Application.DoEvents(); Thread.Sleep(15);
            if (timer.Elapsed.TotalSeconds > 12) throw new Exception("timeout " + stage);
        }
    }
    public static void VerifyQueue(byte[] clip)
    {
        PanDrive Provider(PanProvider provider, Server server) => new(new OnlineTests.Client(provider)
        {
            BinFile = new("vid", "/remote.avi", "remote.avi", clip.Length, false, null, null, provider)
        }, server);
        var firstHttp = new Server(clip);
        var nextHttp = new Server(clip);
        using var baidu = Provider(PanProvider.Baidu, firstHttp);
        using var quark = Provider(PanProvider.Quark, nextHttp);
        var a = new Photo("remote.avi", clip.Length, default, "vid", Origin: 2);
        var b = a with { Origin = 3 };
        var image = new Photo("image.jpg", 1, DateTime.Today);
        var displayed = new List<Photo> { image, b, image, a, image, b };
        var queue = new VideoPlaylist(displayed, 3);
        displayed.Clear();
        if (queue.Count != 3 || queue.Position != 1 || queue.Current != a) throw new Exception("wall order");
        using var video = new VideoPreview(queue, file =>
        {
            var provider = file.Origin == 2 ? baidu : quark;
            var reader = new PanDrive.BinReader(provider, default);
            return new VideoSource(provider.DownloadDelegate(file), provider, ct => reader.Verify(file, ct));
        });
        video.Show();
        var controls = video.Bar.Controls;
        var back = controls.OfType<AntdUI.Button>().Single(x => x.AccessibleName == "上一个视频");
        var next = controls.OfType<AntdUI.Button>().Single(x => x.AccessibleName == "下一个视频");
        var toggle = controls.OfType<AntdUI.Switch>().Single();
        var seek = controls.OfType<AntdUI.Slider>().Single(x => x.AccessibleName == "播放进度");
        var volume = controls.OfType<AntdUI.Slider>().Single(x => x.AccessibleName == "播放音量");
        bool Ended() => controls.OfType<AntdUI.Button>().Any(x => x.AccessibleName == "重播");
        Pump(Ended, "default stop");
        if (toggle.Checked || !next.Enabled || !back.Enabled || queue.Position != 1 ||
            firstHttp.Starts.IsEmpty || !nextHttp.Starts.IsEmpty) throw new Exception("unrequested playback");
        volume.Value = 40;
        video.BeginInvoke(back.PerformClick);
        Pump(() => queue.Position == 0 && seek.Enabled && seek.Value > 0, "previous video");
        if (back.Enabled || queue.Position != 0 || nextHttp.Starts.IsEmpty) throw new Exception("first boundary");
        video.BeginInvoke(next.PerformClick);
        Pump(() => queue.Position == 1 && seek.Enabled && seek.Value > 0, "next video");
        if (!back.Enabled || !next.Enabled || queue.Position != 1 || volume.Value != 40) throw new Exception("manual navigation");
        toggle.Checked = true;
        Pump(() => seek.Value > 750, "autoplay snapshot");
        Program.Capture(video.Bar, "video-playlist");
        video.Width = video.MinimumSize.Width;
        Application.DoEvents();
        Program.Capture(video.Bar, "video-compact");
        Pump(() => queue.Position == 2 && seek.Enabled && seek.Value > 0, "automatic next");
        if (next.Enabled || !toggle.Checked || volume.Value != 40) throw new Exception("last boundary");
        Pump(Ended, "stop after last");
        video.BeginInvoke(() => { back.PerformClick(); back.PerformClick(); next.PerformClick(); });
        Pump(() => seek.Enabled && seek.Value > 0, "rapid navigation");
        if (queue.Position != 1) throw new Exception("stale request");
        video.BeginInvoke(video.Close);
        Pump(() => video.IsDisposed, "close queue");
        Console.WriteLine("PASS: filtered order / same names / Baidu and Quark / manual navigation / autoplay / last item / rapid switches");
    }

    public static void Verify(string directory, byte[] clip)
    {
        foreach (var provider in new[] { PanProvider.Baidu, PanProvider.Quark })
        {
            var http = new Server(clip);
            var client = new OnlineTests.Client(provider) { BinFile = new("vid", "/remote.avi", "remote.avi", clip.Length, false, null, null, provider) };
            using var drive = new PanDrive(client, http);
            var remote = new Photo("remote.avi", clip.Length, default, "vid", Origin: provider == PanProvider.Baidu ? 2 : 3);
            new PanDrive.BinReader(drive, default).Verify(remote, default).GetAwaiter().GetResult();
            long received = 0;
            using (var stream = drive.OpenVideo(remote, default, n => Interlocked.Add(ref received, n)).GetAwaiter().GetResult())
            {
                if (!stream.CanSeek || http.Starts.Count != 1) throw new Exception("eager download");
                stream.Seek(-150, SeekOrigin.End);
                var last = new byte[150];
                stream.ReadExactly(last);
                stream.Position = 0;
                if (!last.SequenceEqual(clip.TakeLast(150)) || stream.ReadByte() != clip[0] || http.Starts.Count != 2)
                    throw new Exception("range bytes or cache");
                if (received != RangeVideoStream.BlockSize + clip.Length % RangeVideoStream.BlockSize) throw new Exception("cache counted as network");
            }
            http.Starts.Clear();
            using (var video = new VideoPreview(remote, drive.DownloadDelegate(remote), drive))
            {
                video.Show();
                var slider = video.Bar.Controls.OfType<AntdUI.Slider>().Single(c => c.AccessibleName == "播放进度");
                Pump(() => slider.Enabled && slider.Value > 0, "remote playback");
                var speed = video.Bar.Controls.OfType<PlaybackCaption>().Single(c => c.AccessibleName == "加载网速");
                Pump(() => speed.Visible && speed.Text != "↓ 0 KB/s", "network rate");
                Console.WriteLine("Network " + speed.Text);
                Program.Capture(video.Bar, "video-streaming");
                var first = http.Starts.Count;
                Console.WriteLine("initial blocks: " + string.Join(",", http.Starts.Select(b => b / RangeVideoStream.BlockSize)));
                if (first * RangeVideoStream.BlockSize >= clip.Length || http.Full != 0) throw new Exception("full first download");
                slider.Value = 800;
                video.SeekToSlider();
                Pump(() => slider.Value > 805 && http.Starts.Any(pos => pos > clip.Length * .70 && pos < clip.Length * .90), "seek");
                Console.WriteLine($"PASS {provider}: playing after {first} blocks, jumped to 80%, {http.Starts.Count} requests / {clip.Length} bytes total file");
                video.BeginInvoke(video.Close);
                Pump(() => video.IsDisposed, "close streaming player");
            }
            http.IgnoreRange = true;
            received = 0;
            using var sequential = drive.OpenVideo(remote, default, n => Interlocked.Add(ref received, n)).GetAwaiter().GetResult();
            if (sequential.CanSeek || sequential.ReadByte() != clip[0] || received != 1) throw new Exception("sequential");
        }
        VerifyOriginals(directory).GetAwaiter().GetResult();
    }

    static Func<Stream,IProgress<long>,CancellationToken,Task> DownloadDelegate(this PanDrive drive, Photo p) =>
        (output, progress, ct) => drive.DownloadOriginal(p, output, progress, ct);

    static async Task VerifyOriginals(string directory)
    {
        byte[] original = File.ReadAllBytes("screenshots/main.png");
        var server = new Server(original);
        using var drive = new PanDrive(new OnlineTests.Client(PanProvider.Quark), server);
        var photo = new Photo("a/example.png", original.Length, DateTime.Now, "1", "https://pan.quark.cn/thumbnail");
        Photo[] files = [photo, photo with { Path = "b/example.png", Blob = "2" }];
        foreach (var item in files) drive.Restore(item);
        var existing = Path.Combine(directory, "example.png");
        File.WriteAllText(existing, "existing");
        var batch = new DownloadViewModel(files, drive.DownloadOriginal);
        await batch.Run(directory, default).ConfigureAwait(false);
        if (batch.Saved != 2 || batch.Failed != 0 || server.Full != 2 || File.ReadAllText(existing) != "existing")
            throw new Exception("batch counts or collision");
        foreach (int n in new[] { 1, 2 })
        {
            var path = Path.Combine(directory, $"example ({n}).png");
            if (!File.ReadAllBytes(path).SequenceEqual(original)) throw new Exception("original mismatch");
            File.Delete(path);
        }
        File.Delete(existing);
        using var cancel = new CancellationTokenSource();
        var interrupted = new DownloadViewModel([photo], async (_, output, _, ct) =>
        {
            await output.WriteAsync(original.AsMemory(0, 20), ct);
            cancel.Cancel();
        });
        try { await interrupted.Run(directory, cancel.Token).ConfigureAwait(false); }
        catch (OperationCanceledException) { }
        if (File.Exists(existing) || Directory.GetFiles(directory, "*.part").Length > 0) throw new Exception("partial file");
        Console.WriteLine("PASS: original bytes / duplicate names / cancellation cleanup");
    }
}
