using System.Drawing.Drawing2D;

namespace PhotoVault;

sealed partial class Wall
{
    readonly Font captionFont = new("Microsoft YaHei UI", 12f, FontStyle.Regular, GraphicsUnit.Pixel);
    readonly StringFormat captionFormat = new(StringFormat.GenericDefault)
    {
        Trimming = StringTrimming.EllipsisCharacter,
        FormatFlags = StringFormatFlags.NoWrap,
        LineAlignment = StringAlignment.Center
    };
    readonly ToolTip filenameTip = new() { ShowAlways = false, StripAmpersands = false, UseAnimation = false };
    readonly System.Windows.Forms.Timer hoverDelay = new() { Interval = 420 };
    Photo? hovered;
    internal string? HoveredFilename => hovered?.Name;

    void SetupCaptions()
    {
        MouseMove += (_, e) => TrackFilename(e.Location);
        MouseLeave += (_, _) => HideFilename();
        MouseDown += (_, _) => HideFilename();
        Scroll += (_, _) => HideFilename();
        VisibleChanged += (_, _) => { if (!Visible) HideFilename(); };
        hoverDelay.Tick += (_, _) =>
        {
            hoverDelay.Stop();
            var pt = PointToClient(Cursor.Position);
            if (!Visible || hovered == null || !ReferenceEquals(hovered, AtPoint(pt))) return;
            filenameTip.Show(hovered.Name, this, pt.X + 12, pt.Y + 20, 20000);
        };
    }

    Photo? AtPoint(Point point)
    {
        int n = Index(point);
        return n >= 0 && ClientRectangle.Contains(point) && Tile(n).Contains(point) ? photos[n] : null;
    }

    internal void TrackFilename(Point point)
    {
        var item = AtPoint(point);
        if (ReferenceEquals(item, hovered)) return;
        HideFilename();
        if ((hovered = item) != null) hoverDelay.Start();
    }

    void HideFilename()
    {
        if (hovered == null) return;
        hovered = null;
        hoverDelay.Stop();
        if (IsHandleCreated && !IsDisposed) filenameTip.Hide(this);
    }

    void PaintFilename(Graphics g, Rectangle tile, Photo item, bool extra)
    {
        int bottom = tile.Bottom - (extra ? 24 : 0);
        var strip = new Rectangle(tile.X, Math.Max(tile.Top, bottom - 38), tile.Width, Math.Min(tile.Height, 38));
        if (strip.Width < 16 || strip.Height < 16) return;
        using var fade = new LinearGradientBrush(Rectangle.Inflate(strip, 0, 1), Color.FromArgb(0, 8, 12, 18), Color.FromArgb(153, 8, 12, 18), 90f);
        g.FillRectangle(fade, strip);
        int left = tile.Left + 7;
        using var ink = new SolidBrush(Color.FromArgb(229, 255, 255, 255));
        if (item.IsVideo && DrawCaption == null)
        {
            int y = bottom - 14;
            var prior = g.SmoothingMode;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.FillPolygon(ink, new Point[] { new(left, y - 5), new(left + 8, y), new(left, y + 5) });
            g.SmoothingMode = prior;
            left += 14;
        }
        var box = new RectangleF(left, bottom - 26, tile.Right - left - 5, 24);
        if (box.Width <= 0) return;
        var hint = g.TextRenderingHint;
        g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
        using var shadow = new SolidBrush(Color.FromArgb(110, 0, 0, 0));
        var name = item.Name;
        g.DrawString(name, captionFont, shadow, box, captionFormat);
        box.Y--;
        g.DrawString(name, captionFont, ink, box, captionFormat);
        g.TextRenderingHint = hint;
    }
}
