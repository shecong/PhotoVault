namespace PhotoVault;

// VLC renders to a separate native window. An owned, color-keyed overlay lets the
// actual frames show through, even when the WinForms parent has a solid background.
sealed class PlaybackBar : Form
{
    readonly ToolTip tips = new() { ShowAlways = true, InitialDelay = 350, ReshowDelay = 100 };

    public AntdUI.Button AddButton(int x, string name, string icon, Action action)
    {
        var button = new PlaybackIcon
        {
            Text = "", Bounds = new(x, 15, 46, 46), BackColor = Color.Transparent,
            Ghost = true, BorderWidth = 0, WaveSize = 0, Cursor = Cursors.Hand
        };
        button.Click += (_, _) => action();
        Controls.Add(button);
        button.Anchor = AnchorStyles.Bottom | AnchorStyles.Right;
        SetIcon(button, name, icon);
        return button;
    }

    // Color-keyed pixels pass mouse input to the video beneath the overlay.
    // Retain the entire button hit box, including the space between strokes.
    public bool ForwardIconClick(Point screenPosition)
    {
        if (!Visible || !Enabled) return false;
        var point = PointToClient(screenPosition);
        foreach (var button in Controls.OfType<PlaybackIcon>())
        {
            if (!button.Visible || !button.Bounds.Contains(point)) continue;
            if (button.Enabled) button.PerformClick();
            return true;
        }
        return false;
    }

    public void SetIcon(AntdUI.Button button, string name, string icon)
    {
        if (button.AccessibleName == name) return;
        button.AccessibleName = name;
        button.IconSvg = icon;
        tips.SetToolTip(button, name);
    }

    public PlaybackBar()
    {
        Disposed += (_, _) => tips.Dispose();
        AutoScaleMode = AutoScaleMode.None;
        FormBorderStyle = FormBorderStyle.None;
        StartPosition = FormStartPosition.Manual;
        ShowInTaskbar = false;
        BackColor = TransparencyKey = Color.FromArgb(1, 2, 3);
        ClientSize = new(960, 76);
        KeyPreview = true;
        FormClosing += (_, e) =>
        {
            if (e.CloseReason != CloseReason.UserClosing || Owner is not VideoPreview host) return;
            e.Cancel = true;
            host.BeginInvoke(host.Close);
        };
        KeyDown += (_, e) => { if (Owner is VideoPreview host) host.HandlePlaybackKey(e); };
    }

    protected override bool ProcessCmdKey(ref Message msg, Keys keyData) =>
        Owner is VideoPreview host && host.PlaybackCommand(keyData, msg.LParam) || base.ProcessCmdKey(ref msg, keyData);

    protected override bool ShowWithoutActivation => true;

    public void Follow(Form host, Control screen)
    {
        void Place()
        {
            if (IsDisposed || host.IsDisposed || screen.IsDisposed) return;
            if (!host.Visible || host.WindowState == FormWindowState.Minimized) { Hide(); return; }
            Point origin = screen.PointToScreen(new(0, screen.ClientSize.Height - Height));
            Bounds = new(origin, new Size(screen.ClientSize.Width, Height));
            if (!Visible) Show(host);
        }
        host.LocationChanged += (_, _) => Place();
        host.Resize += (_, _) => Place();
        host.VisibleChanged += (_, _) => Place();
        screen.LocationChanged += (_, _) => Place();
        screen.SizeChanged += (_, _) => Place();
        host.Disposed += (_, _) => Dispose();
        Place();
    }
}

sealed class PlaybackIcon : AntdUI.Button
{
    Bitmap? glyph;
    string? lastIcon;
    Color lastColor;

    protected override void OnPaint(PaintEventArgs e)
    {
        e.Graphics.Clear(Parent?.BackColor ?? Color.FromArgb(1, 2, 3));
        if (string.IsNullOrEmpty(IconSvg)) return;
        Color color = !Enabled ? Color.FromArgb(148, 151, 159) :
            ClientRectangle.Contains(PointToClient(Cursor.Position)) ? Color.FromArgb(112, 194, 255) : Color.White;
        if (glyph == null || IconSvg != lastIcon || color != lastColor)
        {
            glyph?.Dispose();
            lastIcon = IconSvg;
            lastColor = color;
            glyph = new Bitmap(30, 30);
            using var canvas = Graphics.FromImage(glyph);
            using var edge = AntdUI.SvgExtend.SvgToBmp(lastIcon, 26, 26, Color.Black);
            using var face = AntdUI.SvgExtend.SvgToBmp(lastIcon, 26, 26, color);
            if (edge != null && face != null)
            {
                for (int x = 1; x <= 3; x++)
                    for (int y = 1; y <= 3; y++)
                        canvas.DrawImageUnscaled(edge, x, y);
                canvas.DrawImageUnscaled(face, 2, 2);
            }
        }
        e.Graphics.DrawImageUnscaled(glyph, (Width - 30) / 2, (Height - 30) / 2);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) glyph?.Dispose();
        base.Dispose(disposing);
    }
}

sealed class PlaybackCaption : Control
{
    public PlaybackCaption()
    {
        DoubleBuffered = true;
        Font = Ui.Font(9);
    }

    protected override void OnTextChanged(EventArgs e) { base.OnTextChanged(e); Invalidate(); }

    protected override void OnPaint(PaintEventArgs e)
    {
        const TextFormatFlags format = TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine |
            TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix;
        var bounds = ClientRectangle;
        bounds.Inflate(-2, -2);
        for (int x = -1; x <= 1; x++)
            for (int y = -1; y <= 1; y++)
            {
                if (x == 0 && y == 0) continue;
                var edge = bounds;
                edge.Offset(x, y);
                TextRenderer.DrawText(e.Graphics, Text, Font, edge, Color.Black, format);
            }
        TextRenderer.DrawText(e.Graphics, Text, Font, bounds, Color.White, format);
    }
}
