using System.Drawing.Drawing2D;
namespace PhotoVault;

static class Ui
{
    static readonly (Color Light, Color Dark)[] tones =
    [
        (Color.FromArgb(31, 33, 39), Color.FromArgb(239, 241, 246)),
        (Color.FromArgb(102, 110, 124), Color.FromArgb(167, 175, 190)),
        (Color.FromArgb(0, 112, 235), Color.FromArgb(105, 174, 255)),
        (Color.Firebrick, Color.FromArgb(255, 119, 120)),
        (Color.FromArgb(123, 65, 190), Color.FromArgb(193, 155, 255)),
        (Color.FromArgb(0, 125, 112), Color.FromArgb(78, 207, 185))
    ];
    static Color Tone(int i) => Appearance.IsDark ? tones[i].Dark : tones[i].Light;
    public static Color Ink => Tone(0);
    public static Color Muted => Tone(1);
    public static Color Blue => Tone(2);
    public static Color Danger => Tone(3);
    public static Color Video => Tone(4);
    public static Color Mixed => Tone(5);
    public static Color Surface => Appearance.IsDark ? Color.FromArgb(28, 29, 33) : Color.White;
    public static Color Sidebar => Appearance.IsDark ? Color.FromArgb(36, 38, 43) : Color.FromArgb(245, 246, 249);
    public static Color Pill => Appearance.IsDark ? Color.FromArgb(47, 50, 57) : Color.FromArgb(242, 244, 247);
    public static Color Active => Appearance.IsDark ? Color.FromArgb(67, 72, 82) : Color.White;
    public static Color Selected => Appearance.IsDark ? Color.FromArgb(36, 66, 103) : Color.FromArgb(220, 233, 252);
    public static Color Line => Appearance.IsDark ? Color.FromArgb(66, 70, 78) : Color.FromArgb(224, 227, 232);

    public static Color? Refresh(Color? value)
    {
        for (int i = 0; i < tones.Length; i++)
            if (value == tones[i].Light || value == tones[i].Dark) return Tone(i);
        return value;
    }
    public static Font Font(float size = 10, bool bold = false) => new("Microsoft YaHei UI", size, bold ? FontStyle.Bold : FontStyle.Regular);
    public static AntdUI.Label Label(Control host, string text, int x, int y, int w, int h, float size = 10, bool bold = false)
    {
        var label = new AntdUI.Label { Text = text, Font = Font(size, bold), ForeColor = Ink, Bounds = new(x, y, w, h), TextAlign = ContentAlignment.MiddleLeft, AutoEllipsis = true, TextMultiLine = h >= 48 && size <= 10 };
        host.Controls.Add(label); return label;
    }
    public static AntdUI.Button Btn(Control host, string title, string icon, int x, int y, int w, Action action, bool primary = false)
    {
        var b = new AntdUI.Button { Text = title, Bounds = new(x, y, w, 40), Radius = 10, IconSvg = icon, Font = Font(), BorderWidth = 0, WaveSize = 2, Type = primary ? AntdUI.TTypeMini.Primary : AntdUI.TTypeMini.Default };
        b.Click += (_, _) => action(); host.Controls.Add(b); return b;
    }
    public static DialogResult Prompt(Form owner, string message, string title = "光屿相册",
        MessageBoxButtons buttons = MessageBoxButtons.OK, MessageBoxIcon icon = MessageBoxIcon.Information)
    {
        bool confirm = buttons == MessageBoxButtons.OKCancel;
        return AntdUI.Modal.open(new AntdUI.Modal.Config(owner, title, message)
        {
            OkText = confirm ? "确定" : "知道了", CancelText = confirm ? "取消" : null,
            Font = owner.Font, DefaultAcceptButton = !confirm, MaskClosable = false,
            Icon = icon == MessageBoxIcon.Question ? AntdUI.TType.Warn : AntdUI.TType.Info
        });
    }

    internal sealed class Popup
    {
        readonly List<AntdUI.ContextMenuStripItem> items = [];
        public AntdUI.ContextMenuStripItem Add(string title, Action? run = null)
        {
            var item = new AntdUI.ContextMenuStripItem(title) { Tag = run };
            items.Add(item);
            return item;
        }

        public Form? Show(Control host, Point offset)
        {
            var config = new AntdUI.ContextMenuStrip.Config(host,
                item => { if (item.Enabled && item.Tag is Action run) run(); }, items.ToArray(), 8)
            {
                Location = host.PointToScreen(offset), Align = AntdUI.TAlign.BL, Font = host.Font
            };
            return AntdUI.ContextMenuStrip.open(config);
        }
    }

    public static AntdUI.Table FileTable(Rectangle bounds, bool confirm)
    {
        var table = new AntdUI.Table { Bounds = bounds, Radius = 9, VirtualMode = true, ShowTip = true,
            Bordered = false, RowHeight = 34, RowHeightHeader = 34, ColumnBack = Color.FromArgb(244, 246, 250) };
        table.Columns.Add(new AntdUI.Column("Provider", "来源") { Width = "17%" });
        table.Columns.Add(new AntdUI.Column("Path", "文件路径") { Width = confirm ? "51%" : "79%", Ellipsis = true });
        if (confirm) table.Columns.Add(new AntdUI.Column("Operation", "立即执行") { Width = "28%" });
        return table;
    }

    public static Icon LoadIcon(int size)
    {
        using var source = typeof(Ui).Assembly.GetManifestResourceStream("PhotoVault.ico")!;
        return new Icon(source, size, size);
    }
    public static AntdUI.Avatar Brand() => new() { Bounds = new(19, 24, 38, 38), Image = logo, BackColor = Color.Transparent, Radius = 0, Round = false, TabStop = false };
    static readonly Bitmap logo = LoadBitmap();
    static Bitmap LoadBitmap()
    {
        using var icon = LoadIcon(256);
        return icon.ToBitmap();
    }
    public static void DrawLogo(Graphics g, int x, int y, int radius)
    {
        var state = g.Save();
        g.InterpolationMode = InterpolationMode.HighQualityBicubic;
        g.PixelOffsetMode = PixelOffsetMode.HighQuality;
        g.DrawImage(logo, x - radius, y - radius, radius * 2, radius * 2);
        g.Restore(state);
    }
    public static void Browser(string url) => System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(url) { UseShellExecute = true });
}
