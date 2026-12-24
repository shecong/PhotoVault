namespace PhotoVault;

sealed class ZoomImage : PictureBox
{
    float zoom = 1;
    PointF offset;
    Point? drag;
    Image? last;
    public ZoomImage()
    {
        DoubleBuffered = true;
        MouseEnter += (_, _) => Focus();
        MouseWheel += (_, e) =>
        {
            float before = zoom;
            zoom = Math.Clamp(zoom * (e.Delta > 0 ? 1.25f : 0.8f), 1, 12);
            offset = new((offset.X + Width / 2 - e.X) * zoom / before - Width / 2 + e.X, (offset.Y + Height / 2 - e.Y) * zoom / before - Height / 2 + e.Y);
            Invalidate();
        };
        MouseDown += (_, e) => drag = e.Location;
        MouseUp += (_, _) => drag = null;
        MouseMove += (_, e) =>
        {
            if (drag is Point p && e.Button == MouseButtons.Left)
            {
                offset = new(offset.X + e.X - p.X, offset.Y + e.Y - p.Y); drag = e.Location; Invalidate();
            }
        };
        DoubleClick += (_, _) => { zoom = 1; offset = default; Invalidate(); };
    }
    protected override void OnPaint(PaintEventArgs e)
    {
        if (Image == null) return;
        if (last != Image) { zoom = 1; offset = default; last = Image; }
        float scale = Math.Min((float)Width / Image.Width, (float)Height / Image.Height) * zoom;
        float w = Image.Width * scale, h = Image.Height * scale;
        float dx = Math.Max(0, (w - Width) / 2), dy = Math.Max(0, (h - Height) / 2);
        offset = new(Math.Clamp(offset.X, -dx, dx), Math.Clamp(offset.Y, -dy, dy));
        Cursor = zoom > 1 ? Cursors.Hand : Cursors.Default;
        e.Graphics.DrawImage(Image, (Width - w) / 2 + offset.X, (Height - h) / 2 + offset.Y, w, h);
    }
}
