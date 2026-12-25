using System.Drawing.Drawing2D;
namespace PhotoVault;

sealed partial class Wall : ScrollableControl
{
    // Only reuse the exact same catalog entry. Equal identifiers can belong to different accounts.
    readonly Dictionary<Photo, Bitmap?> cache = new(ReferenceEqualityComparer.Instance);
    readonly Dictionary<Photo, (int Index, CancellationTokenSource Request)> pending = new(ReferenceEqualityComparer.Instance);
    readonly Dictionary<Photo, LinkedListNode<Photo>> positions = new(ReferenceEqualityComparer.Instance);
    readonly LinkedList<Photo> recent = new();
    readonly SemaphoreSlim slots = new(8), githubFrames = new(Math.Clamp(Environment.ProcessorCount / 2, 2, 4));
    readonly SemaphoreSlim decoders = new(Math.Clamp(Environment.ProcessorCount / 2, 1, 3));
    List<Photo> photos = [];
    int previousStart = -1, previousEnd = -1;
    long pixels;
    public Bitmap? CopyPreview(Photo p) => cache.TryGetValue(p, out var image) ? image?.Clone() as Bitmap : null;
    public Func<Photo, CancellationToken, Task<byte[]>> LoadBytes = null!;
    internal (GitHubPreviews Store, string Scope)? GitHubCache;
    public Action<int>? Open;
    internal bool ShowSource;
    internal Action<Graphics, Rectangle, Photo>? DrawCaption;
    readonly Dictionary<(int Origin, bool Light), Bitmap> watermarks = new();

    void DrawWatermark(Graphics g, Rectangle tile, Bitmap? image, int origin)
    {
        // Sample the displayed square crop underneath the text, including on portrait photos.
        bool light = true;
        if (image != null)
        {
            int side = Math.Min(image.Width, image.Height);
            int sum = 0;
            for (int offset = 10; offset <= 26; offset += 8)
            {
                int x = (image.Width - side) / 2 + Math.Min(side - 1, offset * side / tile.Width);
                int y = (image.Height - side) / 2 + Math.Min(side - 1, 12 * side / tile.Width);
                var c = image.GetPixel(x, y);
                sum += 3 * c.R + 6 * c.G + c.B;
            }
            light = sum >= 3 * 10 * 155;
        }
        if (!watermarks.TryGetValue((origin, light), out var mark))
        {
            mark = new Bitmap(30, 20, System.Drawing.Imaging.PixelFormat.Format32bppPArgb);
            using var canvas = Graphics.FromImage(mark);
            canvas.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
            using var font = new Font("Microsoft YaHei UI", 12, FontStyle.Regular, GraphicsUnit.Pixel);
            using var brush = new SolidBrush(light ? Color.FromArgb(109, 27, 31, 38) : Color.FromArgb(154, Color.White));
            using var shadow = new SolidBrush(Color.FromArgb(45, light ? Color.White : Color.Black));
            string text = origin == 2 ? "百度" : "夸克";
            canvas.DrawString(text, font, shadow, 0, 1);
            canvas.DrawString(text, font, brush, 0, 0);
            watermarks.Add((origin, light), mark);
        }
        g.DrawImageUnscaled(mark, tile.Left + 5, tile.Top + 4);
    }
    internal Action<Photo, Point>? ContextRequested;
    internal HashSet<Photo>? Selection;
    internal event Action? SelectionChanged;
    public Action? EmptyAction;
    public string EmptyText = "添加照片，开始浏览";
    public string EmptyHint = "选择图片或文件夹，也可以直接拖到这里";
    internal bool Ready(Photo p) => cache.TryGetValue(p, out var bitmap) && bitmap != null;
    public int Target = 170;
    int cols, side;
    public Wall()
    {
        SetupCaptions();
        AutoScroll = true; DoubleBuffered = true; BackColor = Color.White;
        Resize += (_, _) => Arrange();
        MouseDoubleClick += (_, e) => { int i = Index(e.Location); if (Selection == null && i >= 0) Open?.Invoke(i); };
        MouseClick += (_, e) =>
        {
            if (e.Button == MouseButtons.Right)
            {
                var hit = Index(e.Location);
                if (hit >= 0) ContextRequested?.Invoke(photos[hit], e.Location);
                return;
            }
            if (Selection == null) { if (photos.Count == 0) EmptyAction?.Invoke(); return; }
            int i = Index(e.Location);
            if (i < 0 || e.Button != MouseButtons.Left) return;
            if (!Selection.Add(photos[i])) Selection.Remove(photos[i]);
            SelectionChanged?.Invoke();
        };
        MouseMove += (_, e) => Cursor = photos.Count == 0 || Index(e.Location) >= 0 ? Cursors.Hand : Cursors.Default;
    }
    internal int Index(Point point)
    {
        if (side < 1 || point.X >= cols * side) return -1;
        int i = (point.Y - AutoScrollPosition.Y) / side * cols + point.X / side;
        return i >= 0 && i < photos.Count ? i : -1;
    }
    void Cancel(Photo photo)
    {
        if (pending.Remove(photo, out var item)) item.Request.Cancel();
    }
    void Drop(Photo photo)
    {
        recent.Remove(positions[photo]);
        positions.Remove(photo);
        if (cache.Remove(photo, out var bitmap) && bitmap != null)
        {
            pixels -= bitmap.Width * bitmap.Height;
            bitmap.Dispose();
        }
    }
    internal void RefreshMissingCover(Photo item)
    {
        if (cache.TryGetValue(item, out var current) && current == null)
        {
            Drop(item);
            Invalidate();
        }
    }
    public void ClearCloudCache()
    {
        HideFilename();
        static bool Online(Photo p) => p.Blob != null || p.Origin != 0;
        foreach (var p in pending.Keys.Where(Online).ToArray()) Cancel(p);
        foreach (var p in recent.Where(Online).ToArray()) Drop(p);
        Invalidate();
    }

    public void ClearCache()
    {
        HideFilename();
        foreach (var p in pending.Keys.ToArray()) Cancel(p);
        while (recent.First != null) Drop(recent.First.Value);
    }
    long lastTileRequest;
    internal bool LoadingTiles => Environment.TickCount64 - Interlocked.Read(ref lastTileRequest) < 800;

    internal bool HideFailures(HashSet<Photo> failures)
    {
        int scroll = -AutoScrollPosition.Y;
        int first = side > 0 ? Math.Min(photos.Count, scroll / side * cols) : 0;
        int before = 0, index = 0;
        int removed = photos.RemoveAll(p =>
        {
            bool failed = failures.Contains(p) && LocalMediaProbe.Get(p) == ProbeResult.Unreadable;
            if (failed && index < first) before++;
            index++;
            if (failed) Selection?.Remove(p);
            return failed;
        });
        if (removed == 0) return false;
        previousStart = previousEnd = -1;
        if (Selection != null) SelectionChanged?.Invoke();
        Arrange();
        if (side > 0) AutoScrollPosition = new(0, (first - before) / cols * side + scroll % side);
        return true;
    }

    public void Reset(List<Photo> list)
    {
        foreach (var p in pending.Keys.ToArray()) Cancel(p);
        foreach (var p in cache.Where(pair => pair.Value == null).Select(pair => pair.Key).ToArray()) Drop(p);
        wheelRemainder = 0;
        previousStart = previousEnd = -1;
        photos = list;
        if (Selection != null) { Selection.IntersectWith(list); SelectionChanged?.Invoke(); }
        AutoScrollPosition = Point.Empty;
        Arrange();
    }
    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            ClearCache();
            foreach (var mark in watermarks.Values) mark.Dispose();
            watermarks.Clear();
            hoverDelay.Dispose(); filenameTip.Dispose(); captionFont.Dispose(); captionFormat.Dispose();
        }
        base.Dispose(disposing);
    }
    public void Appended(int previousCount)
    {
        if (Selection != null) SelectionChanged?.Invoke();
        if (previousCount == 0 || side < 1) { Arrange(); return; }
        int firstChangedRow = previousCount / cols * side + AutoScrollPosition.Y;
        AutoScrollMinSize = new(0, (photos.Count + cols - 1) / cols * side);
        if (firstChangedRow < Height)
            Invalidate(new Rectangle(0, Math.Max(0, firstChangedRow), Width, Height - Math.Max(0, firstChangedRow)));
    }
    public void Arrange()
    {
        HideFilename();
        int width = GridWidth;
        cols = ColumnsFor(Target); side = Math.Max(1, width / cols);
        AutoScrollMinSize = new(0, (photos.Count + cols - 1) / cols * side);
        LayoutChanged?.Invoke();
        Invalidate();
    }
    Rectangle Tile(int index) => new(index % cols * side, index / cols * side + AutoScrollPosition.Y, side - 4, side - 4);
    async void Fetch(Photo p, int index)
    {
        if (pending.ContainsKey(p)) return;
        using var request = new CancellationTokenSource();
        Interlocked.Exchange(ref lastTileRequest, Environment.TickCount64);
        pending.Add(p, (index, request));
        var ct = request.Token;
        Bitmap? image = null;
        try
        {
            var persistent = p.Origin == 0 && p.Blob != null ? GitHubCache : null;
            byte[]? key = persistent is { } disk ? GitHubPreviews.Key(disk.Scope, p) : null;
            int epoch = persistent?.Store.Generation ?? 0;
            if (persistent is { } hit)
            {
                // Disk hits have their own fast path. Don't queue cached tiles behind slow video requests.
                if (await Task.Run(() => hit.Store.Read(key!), ct) is { } saved)
                {
                    await decoders.WaitAsync(ct);
                    try { image = await Task.Run(() => Images.Thumbnail(saved), ct); }
                    catch (Exception) when (!ct.IsCancellationRequested) { }
                    finally { decoders.Release(); }
                }
            }
            if (image == null)
            {
                var workers = p.IsVideo && p.Origin == 0 && p.Blob != null && p.Thumb == null ? githubFrames : slots;
                await workers.WaitAsync(ct);
                byte[] bytes;
                try
                {
                    ct.ThrowIfCancellationRequested();
                    bytes = await LoadBytes(p, ct);
                    await decoders.WaitAsync(ct);
                }
                finally { workers.Release(); }
                try
                {
                    image = await Task.Run(() =>
                    {
                        var decoded = Images.Thumbnail(bytes);
                        if (persistent is { } target)
                            target.Store.Write(key!, decoded, p.IsVideo || bytes is [255, 216, ..], epoch, ct);
                        return decoded;
                    }, ct);
                }
                finally { decoders.Release(); }
            }
        }
        catch (Exception) { /* Failed tiles can be retried by opening the original or refreshing. */ }
        if (ct.IsCancellationRequested) { image?.Dispose(); return; }
        pending.Remove(p);
        if (image != null && p.Origin == 0 && p.Blob == null && !p.IsVideo)
            LocalMediaProbe.Mark(p, ProbeResult.Readable);
        cache[p] = image;
        positions[p] = recent.AddLast(p);
        if (image != null) pixels += image.Width * image.Height;
        // Keep the viewport resident even on large displays. Otherwise cap decoded pixels at 96 MiB.
        int minimum = cols * (Height / side + 3);
        int attempts = cache.Count;
        while (attempts-- > 0 && cache.Count > minimum && (cache.Count > 320 || pixels > 24L * 1024 * 1024))
        {
            var first = recent.First!;
            if (previousStart >= 0 && photos.IndexOf(first.Value, previousStart, previousEnd - previousStart) >= 0)
            {
                recent.RemoveFirst();
                recent.AddLast(first);
                continue;
            }
            Drop(first.Value);
        }
        if (index < photos.Count && ReferenceEquals(photos[index], p)) Invalidate(Tile(index));
        else Invalidate();
    }
    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        if (photos.Count == 0)
        {
            int y = Height / 2 - 65;
            Ui.DrawLogo(e.Graphics, Width / 2, y, 38);
            using var font = Ui.Font(14, true);
            TextRenderer.DrawText(e.Graphics, EmptyText, font, new Rectangle(0, y + 56, Width, 34), Ui.Ink, TextFormatFlags.HorizontalCenter);
            TextRenderer.DrawText(e.Graphics, EmptyHint, Font, new Rectangle(0, y + 96, Width, 56), Ui.Muted, TextFormatFlags.HorizontalCenter | TextFormatFlags.WordBreak);
            return;
        }
        if (side == 0) return;
        int scroll = -AutoScrollPosition.Y;
        int start = scroll / side * cols;
        int end = Math.Min(photos.Count, ((scroll + Height) / side + 1) * cols);
        if (start != previousStart || end != previousEnd)
        {
            if (previousStart >= 0 && previousStart != start) HideFilename();
            previousStart = start; previousEnd = end;
            foreach (var pair in pending.ToArray())
                if (pair.Value.Index < start || pair.Value.Index >= end) Cancel(pair.Key);
            for (int j = start; j < end; j++)
                if (positions.TryGetValue(photos[j], out var node)) { recent.Remove(node); recent.AddLast(node); }
        }
        for (int i = start; i < end; i++)
        {
            var rect = Tile(i);
            if (rect.Width <= 0 || !rect.IntersectsWith(e.ClipRectangle)) continue;
            var p = photos[i];
            bool broken = DrawCaption == null && LocalMediaProbe.Get(p) == ProbeResult.Unreadable;
            if (cache.TryGetValue(p, out var bmp) && bmp != null)
            {
                int s = Math.Min(bmp.Width, bmp.Height);
                e.Graphics.DrawImage(bmp, rect, new Rectangle((bmp.Width - s) / 2, (bmp.Height - s) / 2, s, s), GraphicsUnit.Pixel);
            }
            else
            {
                using var placeholder = new SolidBrush(Ui.Pill);
                e.Graphics.FillRectangle(placeholder, rect);
                if (!cache.ContainsKey(p)) Fetch(p, i);
                else TextRenderer.DrawText(e.Graphics, p.IsVideo ? "暂无封面" : "无法预览", Font, rect, Ui.Muted, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis);
            }
            if (ShowSource && p.Origin is 2 or 3)
                DrawWatermark(e.Graphics, rect, bmp, p.Origin);
            if (DrawCaption != null) DrawCaption(e.Graphics, rect, p);
            else if (broken)
            {
                var error = new Rectangle(rect.Left + 4, rect.Bottom - 28, Math.Min(rect.Width - 8, 82), 23);
                using var background = new SolidBrush(Color.FromArgb(190, 120, 36, 36));
                e.Graphics.FillRectangle(background, error);
                TextRenderer.DrawText(e.Graphics, p.IsVideo ? "无法播放" : "无法加载", Font, error, Color.White,
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
            }
            PaintFilename(e.Graphics, rect, p, DrawCaption != null || broken);
            if (Selection != null)
            {
                bool selected = Selection.Contains(p);
                var tick = new Rectangle(rect.Right - 31, rect.Y + 7, 23, 23);
                using var fill = new SolidBrush(selected ? Ui.Blue : Color.FromArgb(90, 20, 20, 20));
                e.Graphics.FillEllipse(fill, tick);
                using var outline = new Pen(Color.White, 2);
                e.Graphics.DrawEllipse(outline, tick);
                if (selected)
                {
                    using var border = new Pen(Ui.Blue, 3);
                    e.Graphics.DrawRectangle(border, Rectangle.Inflate(rect, -2, -2));
                    e.Graphics.DrawLines(outline, new Point[] { new(tick.X + 5, tick.Y + 11), new(tick.X + 10, tick.Y + 16), new(tick.X + 18, tick.Y + 7) });
                }
            }
        }
    }
}
