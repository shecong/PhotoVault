namespace PhotoVault;

sealed class LocalFilterDialog : AppWindow
{
    public LocalFilterDialog(MainWindow main)
    {
        Text = "本地照片筛选";
        Font = Ui.Font();
        StartPosition = FormStartPosition.CenterParent;
        MaximizeBox = MinimizeBox = false;
        SetContentSize(480, 450);
        var settings = main.Options;
        var small = new AntdUI.Checkbox { Text = "隐藏小图和图标", Checked = settings.HideSmall, Bounds = new(22, 18, 204, 38) };
        var size = new AntdUI.InputNumber { Bounds = new(266, 16, 120, 42), Minimum = 1, Maximum = 8192,
            Value = Math.Clamp(settings.SmallLimit, 1, 8192), AlwaysShowControl = true, WheelModifyEnabled = false };
        Ui.Label(this, "像素", 393, 18, 65, 38);
        Ui.Label(this, "宽和高都不超过此值时隐藏。无法读取尺寸的图片会保留。", 26, 60, 432, 34, 9).ForeColor = Ui.Muted;
        var videos = new AntdUI.Checkbox { Text = "隐藏指定格式的视频", Checked = settings.HideVideoTypes, Bounds = new(22, 108, 390, 36) };
        var types = new AntdUI.Input { Text = settings.VideoTypes, PlaceholderText = "例如 ts, mts, m2ts", Bounds = new(21, 150, 437, 44), MaxLength = 128 };
        Controls.AddRange([small, size, videos, types]);
        void UpdateInputs()
        {
            size.Enabled = small.Checked;
            types.Enabled = videos.Checked;
        }
        small.CheckedChanged += (_, _) => UpdateInputs();
        videos.CheckedChanged += (_, _) => UpdateInputs();
        UpdateInputs();
        Ui.Label(this, "多个后缀用逗号分开。筛选不会删除文件，关闭后无需重扫。", 26, 198, 433, 40, 9).ForeColor = Ui.Muted;
        var broken = new AntdUI.Checkbox { Text = "隐藏无法加载的图片和无法播放的视频", Checked = settings.HideUnreadable,
            Bounds = new(22, 242, 430, 38) };
        Controls.Add(broken);
        Ui.Label(this, $"已发现 {main.UnreadableCount:N0} 项异常。未检测和暂时无法判断的文件会保留。", 26, 284, 435, 38, 9).ForeColor = Ui.Muted;
        var note = Ui.Label(this, "", 26, 333, 430, 34, 9);
        note.ForeColor = Ui.Danger;
        bool saving = false;
        FormClosing += (_, e) => e.Cancel = saving;
        Ui.Btn(this, "全部显示", "", 19, 382, 115, () => { small.Checked = videos.Checked = broken.Checked = false; });
        Ui.Btn(this, "取消", "", 240, 382, 90, Close);
        Ui.Btn(this, "应用", "CheckOutlined", 334, 382, 124, async () =>
        {
            if (saving) return;
            var suffixes = GeneralSettings.Extensions(types.Text);
            if (videos.Checked && (suffixes.Length == 0 || suffixes.Any(x => !Photo.VideoFile("a." + x) || x.Contains('.'))))
            {
                note.Text = "请填写有效的视频后缀，例如 ts, mts, m2ts";
                return;
            }
            saving = true;
            try
            {
                await main.ApplyLocalFilter(settings with { HideUnreadable = broken.Checked, HideSmall = small.Checked, SmallLimit = (int)size.Value,
                    HideVideoTypes = videos.Checked, VideoTypes = videos.Checked ? string.Join(", ", suffixes) : settings.VideoTypes });
                saving = false;
                DialogResult = DialogResult.OK;
            }
            catch { note.Text = "无法保存筛选设置，请检查本地写入权限。"; }
            finally { saving = false; }
        }, true);
    }
}
