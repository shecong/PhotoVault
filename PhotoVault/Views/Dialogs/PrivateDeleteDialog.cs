namespace PhotoVault;

sealed class PrivateDeleteDialog : AppWindow
{
    internal bool DeleteRemote { get; private set; }

    internal PrivateDeleteDialog(PrivateDrive drive, Photo[] files)
    {
        Text = drive.Title + " · 确认删除";
        StartPosition = FormStartPosition.CenterParent;
        MaximizeBox = MinimizeBox = false;
        Font = Ui.Font();
        SetContentSize(590, 412);
        Ui.Label(this, $"已选择 {files.Length:N0} 个项目", 24, 8, 535, 46, 15, true);
        var list = Ui.FileTable(new(24, 56, 540, 162), false);
        list.DataSource = files.Select(f => new { Provider = f.IsVideo ? "视频" : "照片", Path = "/" + f.Path }).ToArray();
        var sync = new AntdUI.Checkbox { Text = "同时删除" + drive.Title + "中的原件", Bounds = new(24, 230, 545, 36) };
        Controls.AddRange([list, sync]);
        var hint = Ui.Label(this, "", 25, 265, 540, 66, 10);
        Ui.Btn(this, "取消", "", 218, 346, 118, Close);
        var submit = Ui.Btn(this, "从本次照片墙移除", "DeleteOutlined", 342, 346, 225, () =>
        {
            DeleteRemote = sync.Checked;
            DialogResult = DialogResult.OK;
        }, true);
        void Explain()
        {
            hint.ForeColor = sync.Checked ? Ui.Danger : Ui.Muted;
            hint.Text = !sync.Checked ? "网盘原件保留。本次解锁期间可以撤销移除，重新扫描也会恢复显示。"
                : drive is BaiduPrivateDrive
                    ? "百度隐藏空间原件将被永久删除，无法从百度或光屿回收站恢复。请仔细核对文件。"
                    : "将向夸克提交删除原件的请求。光屿不保留副本，原件可能无法恢复。";
            submit.Text = sync.Checked ? "确认删除网盘原件" : "从本次照片墙移除";
            submit.Type = sync.Checked ? AntdUI.TTypeMini.Error : AntdUI.TTypeMini.Primary;
        }
        sync.CheckedChanged += (_, _) => Explain();
        Explain();
    }
}
