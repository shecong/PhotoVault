namespace PhotoVault;

sealed class PurgeDialog : AppWindow
{
    public bool IncludeLocal { get; private set; }

    public PurgeDialog(Recycled[] rows)
    {
        Text = "确认彻底删除"; SetContentSize(670, 461); BackColor = Color.White;
        Font = Ui.Font(); StartPosition = FormStartPosition.CenterParent;
        Resizable = false; MaximizeBox = MinimizeBox = false;
        var title = Ui.Label(this, "", 22, 10, 630, 44, 13, true);
        var list = Ui.FileTable(new Rectangle(24, 62, 622, 204), true);
        var include = new AntdUI.Checkbox { Text = "同时删除标为“本机”的项目对应的网盘原件", Bounds = new(25, 274, 613, 34),
            Visible = rows.Any(r => !r.Sync && !r.Unconfirmed) };
        Controls.AddRange([list, include]);
        var hint = Ui.Label(this, "", 24, 311, 621, 74, 10);
        var cancel = Ui.Btn(this, "取消", "", 306, 398, 123, Close);
        var submit = Ui.Btn(this, "", "", 436, 398, 210, () => DialogResult = DialogResult.OK);
        submit.Type = AntdUI.TTypeMini.Error;
        Shown += (_, _) => cancel.Focus();
        include.CheckedChanged += (_, _) => { IncludeLocal = include.Checked; UpdateSummary(); };
        UpdateSummary();

        bool WillDelete(Recycled row) => !row.Unconfirmed && (row.Sync || IncludeLocal);
        void UpdateSummary()
        {
            int baidu = rows.Count(r => r.File.Origin == 2 && WillDelete(r));
            int quark = rows.Count(r => r.File.Origin == 3 && WillDelete(r));
            int cloud = baidu + quark;
            title.Text = $"网盘原件 {cloud} 项    ·    仅清除记录 {rows.Length - cloud} 项";
            hint.ForeColor = cloud > 0 ? Ui.Danger : Ui.Muted;
            hint.Text = cloud > 0
                ? $"立即删除百度 {baidu} 项、夸克 {quark} 项原件，影响所有设备。删除后无法从本软件还原。待核实项仅清除记录。"
                : "只清除所选回收站记录，网盘原件不受影响。刷新图库后文件可能重新出现。";
            submit.Text = cloud > 0 ? $"确认删除 {cloud} 项原件" : "确认清除记录";
            list.DataSource = rows.Select(row => new
            {
                Provider = row.File.Origin == 2 ? "百度" : "夸克", Path = "/" + row.File.Path,
                Operation = WillDelete(row) ? "删除网盘原件" : "仅清除记录"
            }).ToArray();
        }
    }
}
