namespace PhotoVault;

sealed class DiskPicker : AppWindow
{
    readonly List<AntdUI.Checkbox> choices = [];
    public string[] Selected => choices.Where(c => c.Checked).Select(c => (string)c.Tag!).ToArray();
    public DiskPicker(string[] roots)
    {
        Text = "全盘扫描"; StartPosition = FormStartPosition.CenterParent;
        MaximizeBox = MinimizeBox = false; Font = Ui.Font();
        SetContentSize(494, 386);
        Ui.Label(this, "选择要扫描的磁盘", 24, 12, 410, 45, 15, true);
        Ui.Label(this, "查找照片和视频，追加到本地图库。跳过系统属性、链接、离线占位文件及无权读取的目录。不会自动上传。", 25, 57, 445, 66, 9).ForeColor = Ui.Muted;
        var panel = new AntdUI.Panel { Bounds = new(23, 133, 444, 161), AutoScroll = true };
        Controls.Add(panel);
        foreach (string path in roots)
        {
            var box = new AntdUI.Checkbox { Bounds = new(8 + choices.Count % 3 * 135, 6 + choices.Count / 3 * 38, 128, 34),
                Text = path, Tag = path, Checked = true };
            choices.Add(box);
            panel.Controls.Add(box);
        }
        Ui.Btn(this, "全选 / 取消", "", 20, 317, 135, () =>
        {
            bool check = choices.Any(c => !c.Checked);
            foreach (var choice in choices) choice.Checked = check;
        });
        Ui.Btn(this, "取消", "", 219, 317, 96, Close);
        Ui.Btn(this, "开始扫描", "", 322, 317, 144, () =>
        {
            if (Selected.Length > 0) DialogResult = DialogResult.OK;
            else Ui.Prompt(this, "请选择至少一个磁盘。");
        }, true);
    }
}
