using PhotoVault;
using System.Diagnostics;

static class LoadTests
{
    public static void Benchmark(byte[] png)
    {
        using var recent = new RecentImages();
        int downloads = 0;
        async Task<byte[]> Load(CancellationToken ct) { Interlocked.Increment(ref downloads); await Task.Delay(40, ct).ConfigureAwait(false); return png; }
        Task.WhenAll(recent.Get("same", Load, default), recent.Get("same", Load, default)).GetAwaiter().GetResult();
        if (downloads != 1) throw new Exception("duplicate originals");
        using var host = new Form { ClientSize = new Size(900, 620) };
        using var wall = new Wall { Dock = DockStyle.Fill, Target = 140 };
        host.Controls.Add(wall);
        int reads = 0;
        wall.LoadBytes = async (_, ct) =>
        {
            Interlocked.Increment(ref reads);
            await Task.Delay(80, ct);
            return png;
        };
        var photos = Enumerable.Range(0, 24).Select(i => new Photo(i + ".png", png.Length, default)).ToList();
        host.Show();
        Application.DoEvents();
        foreach (var list in new[] { photos, photos.Take(8).ToList(), photos })
        {
            int before = reads;
            var timer = Stopwatch.StartNew();
            wall.Reset(list);
            do
            {
                Application.DoEvents();
                Thread.Sleep(1);
                if (timer.ElapsedMilliseconds > 8000) throw new TimeoutException("Wall loading");
            } while (!list.All(wall.Ready));
            wall.Update();
            Console.WriteLine($"tiles={list.Count} reads={reads - before} elapsed={timer.ElapsedMilliseconds}ms");
        }
        if (reads != 24) throw new Exception("Photos were loaded twice");
        using var snapshot = wall.CopyPreview(photos[0]) ?? throw new Exception("preview missing");
        wall.ClearCache();
        if (wall.Ready(photos[0]) || snapshot.Width == 0) throw new Exception("cache isolation");
        var starts = 0;
        var canceled = 0;
        wall.LoadBytes = async (p, ct) =>
        {
            if (p.Name.StartsWith("slow"))
            {
                starts++;
                try { await Task.Delay(5000, ct); }
                catch (OperationCanceledException) { canceled++; throw; }
            }
            return png;
        };
        var rows = Enumerable.Range(0, 120).Select(i => new Photo((i < 30 ? "slow" : "fast") + i + ".png", png.Length, default)).ToList();
        wall.Reset(rows);
        wall.Update();
        wall.AutoScrollPosition = new Point(0, 10000);
        wall.Invalidate();
        var deadline = Stopwatch.StartNew();
        while (!wall.Ready(rows[^1]))
        {
            Application.DoEvents();
            Thread.Sleep(2);
            if (deadline.ElapsedMilliseconds > 3000) throw new Exception("stale requests blocked scroll");
        }
        if (starts == 0 || canceled != starts) throw new Exception("offscreen cancellation");
        Console.WriteLine($"Fast scroll: {canceled} obsolete reads canceled");
        host.Close();
        using var source = new Bitmap(4000, 3000);
        using (var g = Graphics.FromImage(source)) Ui.DrawLogo(g, 2000, 1500, 1400);
        using var stream = new MemoryStream();
        source.Save(stream, System.Drawing.Imaging.ImageFormat.Jpeg);
        var jpeg = stream.ToArray();
        var decode = Stopwatch.StartNew();
        for (int i = 0; i < 8; i++)
        {
            using var thumb = Images.Thumbnail(jpeg);
            if (thumb.Width != 384 || thumb.Height != 288) throw new Exception("jpeg");
        }
        Console.WriteLine($"8x 12MP JPEG: {decode.ElapsedMilliseconds} ms");
    }
}
