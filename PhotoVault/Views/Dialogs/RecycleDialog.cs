using System.Drawing.Drawing2D;

namespace PhotoVault;

sealed class RecycleDialog : AppWindow
{
    readonly Wall wall = new() { ShowSource = true, EmptyText = "回收站为空", EmptyHint = "移除的照片和视频会显示在这里" };
    readonly System.Windows.Forms.Timer tick = new() { Interval = 15000 };
    readonly CancellationTokenSource life = new();
    readonly Font caption = Ui.Font(9);
    readonly DeletionViewModel model;
    readonly List<Photo> photos;
    readonly Dictionary<Photo, Recycled> records;
    readonly Dictionary<int, PanDrive.BinReader> readers = new();
    readonly AntdUI.Button choose, all, restore, remove;
    readonly AntdUI.Label summary, info;
    public Recycled[] Selected => photos.Where(p => wall.Selection?.Contains(p) == true).Select(p => records[p]).ToArray();
    public bool IncludeLocal { get; private set; }

    public RecycleDialog(List<Recycled> rows, DeletionViewModel model)
    {
        this.model = model;
        
        Text = "光屿相册 · 回收站"; Font = Ui.Font(); BackColor = Color.White;
        StartPosition = FormStartPosition.CenterParent;
        SetContentSize(950, 636); MinimumSize = new(870, 520);
        records = new(ReferenceEqualityComparer.Instance);
        foreach (var row in rows.OrderBy(r => r.Due))
        {
            records.Add(row.File, row);
            if (!readers.ContainsKey(row.File.Origin))
                readers.Add(row.File.Origin, new(model.Provider(row.File), life.Token));
        }
        photos = records.Keys.ToList();
        Ui.Label(this, "回收站", 22, 10, 160, 45, 20, true);
        summary = Ui.Label(this, "", 24, 54, 480, 30, 9);
        summary.ForeColor = Ui.Muted;
        Ui.Label(this, "新移入项目保留", 502, 15, 137, 36, 9).Anchor = AnchorStyles.Top | AnchorStyles.Right;
        var days = new AntdUI.InputNumber { Minimum = 1, Maximum = 365, Value = model.Days,
            AlwaysShowControl = true, WheelModifyEnabled = false, Radius = 9, Bounds = new(630, 12, 80, 42), Anchor = AnchorStyles.Top | AnchorStyles.Right };
        Controls.Add(days);
        Ui.Label(this, "天", 712, 15, 34, 36, 9).Anchor = AnchorStyles.Top | AnchorStyles.Right;
        info = Ui.Label(this, "", 122, 578, 476, 42, 9);
        var save = Ui.Btn(this, "保存", "", 742, 12, 74, () =>
        {
            try
            {
                model.SaveDays((int)days.Value);
                info.Text = $"已保存 · 新移入项目保留 {model.Days} 天，当前项目到期时间不变";
            }
            catch { Ui.Prompt(this, "设置保存失败，请检查文件权限。"); }
        });
        save.Anchor = AnchorStyles.Top | AnchorStyles.Right;
        choose = Ui.Btn(this, "选择", "", 825, 12, 100, () =>
        {
            wall.Selection = wall.Selection == null ? new(ReferenceEqualityComparer.Instance) : null;
            UpdateSelection();
        }, true);
        choose.Anchor = AnchorStyles.Top | AnchorStyles.Right;
        all = Ui.Btn(this, "全选", "", 19, 578, 96, () =>
        {
            wall.Selection ??= new(ReferenceEqualityComparer.Instance);
            if (wall.Selection.Count == photos.Count) wall.Selection.Clear();
            else wall.Selection.UnionWith(photos);
            UpdateSelection();
        });
        all.Anchor = AnchorStyles.Bottom | AnchorStyles.Left;
        info.ForeColor = Ui.Muted;
        info.Anchor = AnchorStyles.Left | AnchorStyles.Right | AnchorStyles.Bottom;
        restore = Ui.Btn(this, "还原所选", "UndoOutlined", 610, 578, 151, () => DialogResult = DialogResult.OK, true);
        remove = Ui.Btn(this, "彻底删除", "DeleteOutlined", 772, 578, 154, Confirm);
        remove.ForeColor = Ui.Danger;
        restore.Anchor = remove.Anchor = AnchorStyles.Bottom | AnchorStyles.Right;
        wall.Bounds = new(24, 91, 902, 472);
        wall.Anchor = AnchorStyles.Top | AnchorStyles.Bottom | AnchorStyles.Left | AnchorStyles.Right;
        wall.DrawCaption = PaintCaption;
        wall.LoadBytes = (p, ct) => Task.Run(() => readers[p.Origin].Thumbnail(p, ct), ct);
        wall.Open = Open;
        wall.SelectionChanged += UpdateSelection;
        var tip = new ToolTip { InitialDelay = 400, ReshowDelay = 120, AutoPopDelay = 12000, ShowAlways = true };
        int hover = -1;
        wall.MouseMove += (_, e) =>
        {
            int i = wall.Index(e.Location);
            if (i == hover) return;
            hover = i;
            if (i < 0) { tip.SetToolTip(wall, null); return; }
            var row = records[photos[i]];
            string action = row.Unconfirmed ? "待核实，请检查网盘" : row.Sync ? "到期删除网盘原件" : "到期仅清除记录";
            tip.SetToolTip(wall, $"/{row.File.Path}\n{row.Due.LocalDateTime:yyyy-MM-dd HH:mm:ss}   ·   {action}");
        };
        wall.Scroll += (_, _) => { hover = -1; tip.Hide(wall); };
        Controls.Add(wall);
        wall.Reset(photos);
        UpdateSelection();
        tick.Tick += (_, _) => wall.Invalidate();
        tick.Start();
        FormClosed += (_, _) => { tick.Dispose(); tip.Dispose(); life.Cancel(); caption.Dispose(); };
    }

    void UpdateSelection()
    {
        var count = wall.Selection?.Count ?? 0;
        summary.Text = wall.Selection == null ? $"{photos.Count:N0} 项   ·   双击预览   ·   按到期时间排列" : $"已选择 {count:N0} / {photos.Count:N0} 项";
        choose.Text = wall.Selection == null ? "选择" : "取消";
        choose.Enabled = all.Enabled = photos.Count > 0;
        all.Text = count > 0 && count == photos.Count ? "取消全选" : "全选";
        remove.Enabled = count > 0;
        bool failed = count > 0 && wall.Selection!.Any(p => records[p].Unconfirmed);
        restore.Enabled = count > 0 && !failed;
        info.Text = failed ? "待核实项仅能移除记录，请先核对网盘。" :
            count > 0 ? $"含 {wall.Selection!.Count(p => records[p].Sync)} 项预约删除网盘原件" : "还原会取消预约删除";
        wall.Invalidate();
    }

    internal static string Remaining(Recycled row, DateTimeOffset now)
    {
        var left = row.Due - now;
        if (row.Unconfirmed) return "待核实";
        if (left <= TimeSpan.Zero) return "已到期";
        if (left.TotalHours >= 24) return $"{left.Days}天{left.Hours}小时";
        if (left.TotalMinutes >= 60) return $"{left.Hours}小时{left.Minutes}分";
        return left.TotalMinutes >= 1 ? $"{left.Minutes}分钟" : "不足1分钟";
    }

    void PaintCaption(Graphics g, Rectangle r, Photo p)
    {
        var row = records[p];
        var strip = new Rectangle(r.Left, r.Bottom - 55, r.Width, 55);
        using var fade = new LinearGradientBrush(new Point(r.X, strip.Top - 1), new Point(r.X, strip.Bottom + 1), Color.FromArgb(0, 0, 0, 0), Color.FromArgb(175, 0, 0, 0));
        g.FillRectangle(fade, strip);
        string action = row.Unconfirmed ? "待核实" : row.Sync ? "同步" : "本机";
        string time = Remaining(row, DateTimeOffset.UtcNow);
        string label = (p.IsVideo ? "▶ " : "") + (r.Width >= 156 && !row.Unconfirmed ? action + " · " : "")
            + (r.Width >= 150 && row.Due > DateTimeOffset.UtcNow && !row.Unconfirmed ? "剩" : "") + time;
        if (r.Width < 130 && !row.Unconfirmed && row.Due > DateTimeOffset.UtcNow)
        {
            var left = row.Due - DateTimeOffset.UtcNow;
            label = (p.IsVideo ? "▶ " : "") + (left.TotalHours >= 1 ? $"{(int)left.TotalHours}小时" : $"{Math.Max(1, (int)left.TotalMinutes)}分");
        }
        TextRenderer.DrawText(g, label, caption, new Rectangle(r.X + 4, r.Bottom - 30, r.Width - 8, 26), Color.White,
            TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.SingleLine);
    }

    void Open(int i)
    {
        var item = photos[i];
        if (!item.IsVideo)
        {
            var images = photos.Where(p => !p.IsVideo).ToList();
            using var preview = new Preview(images, images.IndexOf(item), (p, ct) => readers[p.Origin].Original(p, ct), wall.CopyPreview);
            preview.ShowDialog(this);
            return;
        }
        try
        {
            choose.Enabled = all.Enabled = wall.Enabled = false;
            using var video = new VideoPreview(new VideoPlaylist(photos, i), file =>
            {
                var drive = model.Provider(file);
                return new VideoSource((output, progress, ct) => drive.DownloadOriginal(file, output, progress, ct),
                    drive, ct => readers[file.Origin].Verify(file, ct));
            });
            video.ShowDialog(this);
        }
        catch { if (!IsDisposed) Ui.Prompt(this, "视频不可用，请检查登录和文件状态。"); }
        finally { if (!IsDisposed) { wall.Enabled = true; UpdateSelection(); } }
    }

    void Confirm()
    {
        var files = Selected;
        if (files.Length == 0) return;
        using var confirm = new PurgeDialog(files);
        if (confirm.ShowDialog(this) != DialogResult.OK) return;
        IncludeLocal = confirm.IncludeLocal;
        DialogResult = DialogResult.Yes;
    }
}
