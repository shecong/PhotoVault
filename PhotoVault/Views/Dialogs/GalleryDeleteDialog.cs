namespace PhotoVault;

sealed class GalleryDeleteDialog : AppWindow
{
    public bool DeleteOriginal { get; private set; }

    public GalleryDeleteDialog(Photo[] files, Library? repo)
    {
        bool github = repo != null;
        Text = github ? "从 GitHub 图库移除" : "从本地图库移除";
        Font = Ui.Font(); StartPosition = FormStartPosition.CenterParent;
        MaximizeBox = MinimizeBox = false;
        SetContentSize(620, 447);
        Ui.Label(this, $"移除 {files.Length:N0} 项   ·   {repo?.Name ?? "本地照片"}", 23, 10, 570, 42, 14, true);
        var table = Ui.FileTable(new(22, 61, 576, 182), false);
        table.DataSource = files.Select(p => new { Provider = github ? "GitHub" : "本地", p.Path }).ToArray();
        var check = new AntdUI.Checkbox
        {
            Bounds = new(19, 252, 580, 38), Enabled = repo?.Private != false,
            Text = github ? repo!.Private ? "同时从私有仓库删除原件及配套缩略图" : "公开仓库只读，只能移除列表记录" :
                "同时将本地原文件送到 Windows 回收站"
        };
        Controls.AddRange([table, check]);
        var hint = Ui.Label(this, "", 24, 294, 574, 75, 9);
        Ui.Btn(this, "取消", "", 282, 383, 103, Close);
        var confirm = Ui.Btn(this, "仅从列表移除", "", 392, 383, 205, () =>
        {
            DeleteOriginal = check.Checked;
            DialogResult = DialogResult.OK;
        }, true);
        void Describe()
        {
            hint.ForeColor = check.Checked ? Ui.Danger : Ui.Muted;
            hint.Text = !check.Checked ? "保留原件，仅从当前列表移除。重新扫描或刷新后可能再次出现。" : github
                ? $"将在 {repo!.Branch} 分支提交删除，影响其他设备。Git 历史仍保留文件，不进入软件回收站。"
                : "文件将交由 Windows 处理，不进入软件回收站。若系统提示永久删除，请确认无误后再继续。";
            confirm.Text = !check.Checked ? "仅从列表移除" : github ? "确认提交删除" : "送到系统回收站";
            confirm.Type = check.Checked ? AntdUI.TTypeMini.Error : AntdUI.TTypeMini.Primary;
        }
        check.CheckedChanged += (_, _) => Describe();
        Describe();
    }
}
