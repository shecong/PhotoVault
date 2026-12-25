using Appearance = PhotoVault.Appearance;
using PhotoVault;
using System.Text;

static class VideoTests
{
    [System.Runtime.InteropServices.DllImport("user32.dll")]
    static extern nint ChildWindowFromPointEx(nint parent, Point point, uint flags);

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    static extern nint SendMessageW(nint handle, uint message, nint wParam, nint lParam);

    // Keep physical pointer motion on the desktop out of this idle-time assertion.
    // SendMessageW still delivers the test's simulated mouse moves synchronously.
    sealed class IdleTestFilter : IMessageFilter
    {
        public bool PreFilterMessage(ref Message m) => m.Msg == 0x200;
    }

    static void VerifyControls(Panel screen, PlaybackBar bar)
    {
        var clock = System.Diagnostics.Stopwatch.StartNew();
        void Wait(Func<bool> ready, string action)
        {
            clock.Restart();
            while (!ready() && clock.ElapsedMilliseconds < 5500) { Application.DoEvents(); Thread.Sleep(15); }
            if (!ready()) throw new Exception(action);
        }
        var button = bar.Controls.OfType<AntdUI.Button>().Single(b => b.AccessibleName == "暂停");
        int point = (120 << 16) | 200;
        void Click(bool second = false)
        {
            // Hit-test only this player, independent of other windows covering the test desktop.
            var target = ChildWindowFromPointEx(screen.Handle, new Point(200, 120), 1 | 2 | 4);
            if (target != screen.Handle) throw new Exception("renderer intercepts video input");
            SendMessageW(target, second ? 0x203u : 0x201u, 1, point);
            SendMessageW(target, 0x202, 0, point);
        }
        SendMessageW(screen.Handle, 0x200, 0, point);
        var idleFilter = new IdleTestFilter();
        Application.AddMessageFilter(idleFilter);
        try { Wait(() => !bar.Visible, "idle controls did not hide"); }
        finally { Application.RemoveMessageFilter(idleFilter); }
        if (clock.ElapsedMilliseconds < 2950) throw new Exception("controls hidden too early");
        SendMessageW(screen.Handle, 0x200, 0, point + 1);
        if (!bar.Visible) throw new Exception("mouse movement did not reveal controls");
        var host = (VideoPreview)screen.FindForm()!;
        var header = host.Controls.OfType<AntdUI.PageHeader>().Single();
        var level = bar.Controls.OfType<AntdUI.Slider>().Single(x => x.AccessibleName == "播放音量");
        var timeline = bar.Controls.OfType<AntdUI.Slider>().Single(x => x.AccessibleName == "播放进度");
        void Wheel(Control c, int delta) => SendMessageW(c.Handle, 0x20A, delta << 16, point);
        Wheel(screen, -120);
        if (level.Value != 95) throw new Exception("wheel step " + level.Value);
        Wheel(level, -60); Wheel(level, -60);
        if (level.Value != 90) throw new Exception("partial wheel " + level.Value);
        Wheel(bar, 480);
        if (level.Value != 100) throw new Exception("volume cap");
        Wheel(screen, -3000);
        if (level.Value != 0) throw new Exception("volume floor");
        level.Value = 65;
        if (!bar.Controls.OfType<PlaybackCaption>().Any(x => x.Text == "音量 65%")) throw new Exception("volume label");
        var buttons = bar.Controls.OfType<AntdUI.Button>().ToList();
        if (buttons.Count != 6 || buttons.Any(b => !string.IsNullOrEmpty(b.Text) || string.IsNullOrEmpty(b.IconSvg))) throw new Exception("icon buttons");
        var speaker = buttons.Single(b => b.AccessibleName == "静音");
        if (!bar.ForwardIconClick(speaker.PointToScreen(new(6, 23)))) throw new Exception("transparent click area");
        if (level.Value != 0 || speaker.AccessibleName != "取消静音") throw new Exception("mute");
        speaker.PerformClick();
        if (level.Value != 65) throw new Exception("restore volume");
        SendMessageW(host.Handle, 0x100, (int)Keys.Space, 0);
        Wait(() => button.AccessibleName == "播放", "space pause");
        SendMessageW(bar.Handle, 0x100, (int)Keys.Space, 0);
        Wait(() => button.AccessibleName == "暂停", "space resume");
        int before = timeline.Value;
        SendMessageW(host.Handle, 0x100, (int)Keys.Right, 0);
        Wait(() => timeline.Value >= before + 180, "right seek");
        int after = timeline.Value;
        SendMessageW(bar.Handle, 0x100, (int)Keys.Left, 0);
        Wait(() => timeline.Value <= after - 150, "left seek");
        Console.WriteLine("PASS: wheel, volume limits, slider label, space, right and left");
        var original = host.Bounds;
        var viewport = screen.Bounds;
        var monitor = Screen.FromControl(host).Bounds;
        void CheckFull(bool full)
        {
            Application.DoEvents();
            if (header.Visible == full || host.Bounds != (full ? monitor : original) ||
                screen.Bounds != (full ? host.ClientRectangle : viewport) ||
                bar.Bottom != screen.PointToScreen(new Point(0, screen.Height)).Y || bar.Width != screen.Width)
                throw new Exception($"fullscreen={full} header={header.Visible}, window={host.Bounds}, expected={(full ? monitor : original)}, panel={screen.Bounds}, normal={viewport}, bar={bar.Bounds}");
        }
        Click(); Click(true);
        CheckFull(true);
        Click(); Click(true);
        CheckFull(false);
        Click();
        Wait(() => button.AccessibleName == "播放", "single click pause");
        Click(); Click();
        CheckFull(true);
        SendMessageW(bar.Handle, 0x100, (int)Keys.Escape, 0);
        CheckFull(false);
        clock.Restart();
        while (clock.ElapsedMilliseconds < SystemInformation.DoubleClickTime + 250) { Application.DoEvents(); Thread.Sleep(10); }
        if (button.AccessibleName != "播放") throw new Exception("fullscreen changed paused state");
        Click();
        Wait(() => button.AccessibleName == "暂停", "single click resume");
        host.Max();
        Application.DoEvents();
        var maximized = host.Bounds;
        Click(); Click(true);
        CheckFull(true);
        SendMessageW(host.Handle, 0x100, (int)Keys.Escape, 0);
        Application.DoEvents();
        if (!header.Visible || host.Bounds != maximized || host.IsDisposed)
            throw new Exception($"restore maximized, expected {maximized}, actual {host.Bounds}");
        Console.WriteLine("PASS: restore maximized, video hit test, 3 second idle, move to reveal, single click pause / resume, fullscreen double click and Esc");
    }

    // Small silent AVI fixture with uncompressed 24-bit frames, no external files or codecs.
    internal static byte[] Clip(int frames = 20)
    {
        using var data = new MemoryStream();
        using var w = new BinaryWriter(data);
        void Four(string name) => w.Write(Encoding.ASCII.GetBytes(name));
        void Chunk(string name, Action body)
        {
            Four(name);
            long pos = data.Position;
            w.Write(0); body();
            long end = data.Position;
            data.Position = pos; w.Write((int)(end - pos - 4)); data.Position = end;
        }
        const int width = 160, height = 120, size = width * height * 3;
        void Ints(params int[] values) { foreach (int v in values) w.Write(v); }
        Chunk("RIFF", () =>
        {
            Four("AVI ");
            Chunk("LIST", () =>
            {
                Four("hdrl");
                Chunk("avih", () => Ints(100000, size * 10, 0, 16, frames, 0, 1, size, width, height, 0, 0, 0, 0));
                Chunk("LIST", () =>
                {
                    Four("strl");
                    Chunk("strh", () =>
                    {
                        Four("vids"); Four("DIB ");
                        Ints(0, 0, 0, 1, 10, 0, frames, size, -1, 0, 0, width | (height << 16));
                    });
                    Chunk("strf", () => Ints(40, width, height, 1 | (24 << 16), 0, size, 0, 0, 0, 0));
                });
            });
            Chunk("LIST", () =>
            {
                Four("movi");
                for (int i = 0; i < frames; i++)
                    Chunk("00db", () => w.Write(Enumerable.Repeat((byte)(30 + 8 * i), size).ToArray()));
            });
            Chunk("idx1", () =>
            {
                for (int i = 0; i < frames; i++) { Four("00db"); Ints(16, 4 + (size + 8) * i, size); }
            });
        });
        return data.ToArray();
    }

    public static void Verify(string directory)
    {
        Appearance.Initialize(directory);
        var path = Path.Combine(directory, "fixture.avi");
        var bytes = Clip(220);
        File.WriteAllBytes(path, bytes);
        try
        {
            var local = new Photo(path, bytes.Length, DateTime.Now);
            var cover = Task.Run(() => VideoCover.Read(path)).Result;
            Console.WriteLine("Local cover: " + cover?.Length);
            foreach (var p in new[] { local, local with { Blob = "fixture" } })
            {
                Appearance.Save(p.Blob == null ? AppearanceMode.Light : AppearanceMode.Dark);
                using var video = new VideoPreview(p, async (output, _, ct) => await output.WriteAsync(bytes, ct));
                video.Show();
                var clock = System.Diagnostics.Stopwatch.StartNew();
                var seek = video.Bar.Controls.OfType<AntdUI.Slider>().Single(c => c.AccessibleName == "播放进度");
                while (seek.Value == 0 && clock.Elapsed.TotalSeconds < 10)
                {
                    Application.DoEvents(); Thread.Sleep(20);
                }
                if (seek.Value == 0) throw new Exception("Video playback did not advance " + video.Bar.Controls.OfType<PlaybackCaption>().First(c => c.AccessibleName == null).Text);
                video.Width -= 114;
                video.Left += 15;
                Application.DoEvents();
                var bar = video.Bar;
                var screen = video.Controls.OfType<Panel>().Single();
                if (!bar.Visible || bar.Owner != video || bar.Width != screen.Width ||
                    bar.Bottom != screen.PointToScreen(new Point(0, screen.Height)).Y ||
                    bar.TransparencyKey != bar.BackColor || seek.BackColor.A != 0)
                    throw new Exception("overlay position or transparent background");
                using var pixels = new Bitmap(bar.Width, bar.Height);
                bar.DrawToBitmap(pixels, bar.ClientRectangle);
                foreach (var icon in bar.Controls.OfType<AntdUI.Button>())
                {
                    int key = bar.TransparencyKey.ToArgb();
                    if (pixels.GetPixel(icon.Left + 6, icon.Top + 23).ToArgb() != key ||
                        pixels.GetPixel(icon.Left + 23, icon.Top + 6).ToArgb() != key)
                        throw new Exception("opaque button " + icon.AccessibleName);
                    bool visible = false;
                    for (int x = icon.Left + 10; x < icon.Right - 10; x++)
                        for (int y = icon.Top + 10; y < icon.Bottom - 10; y++)
                            visible |= pixels.GetPixel(x, y).ToArgb() != key;
                    if (!visible) throw new Exception("missing icon " + icon.AccessibleName);
                }
                Console.WriteLine("PASS: all six transparent icons, dark=" + Appearance.IsDark);
                if (pixels.GetPixel(seek.Left + 30, seek.Top + 1).ToArgb() != bar.TransparencyKey.ToArgb())
                    throw new Exception("opaque slider");
                Program.Capture(bar, Appearance.IsDark ? "video-bar-dark" : "video-bar-light");
                if (p.Blob == null) VerifyControls(screen, bar);
                video.BeginInvoke(video.Close);
                clock.Restart();
                while (!video.IsDisposed && clock.Elapsed.TotalSeconds < 8) { Application.DoEvents(); Thread.Sleep(15); }
                if (!video.IsDisposed) throw new Exception("video close timeout");
            }
            TransferTests.VerifyQueue(Clip(45));
            var streaming = Clip(320);
            FolderTests.VerifyStreamingPlayer(streaming);
            TransferTests.Verify(directory, streaming);
            Console.WriteLine("PASS: local and buffered video playback advanced");
        }
        finally { File.Delete(path); File.Delete(Path.Combine(directory, "appearance.txt")); }
    }
}
