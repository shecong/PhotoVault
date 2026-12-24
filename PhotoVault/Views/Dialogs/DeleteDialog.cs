namespace PhotoVault;

sealed class DeleteDialog : AppWindow
{
    public int Removed { get; private set; }
    public bool CacheError { get; private set; }
    public bool Synced { get; private set; }

    public DeleteDialog(Photo[] files, DeletionViewModel model, CancellationToken ct)
    {
        Text = $"移入回收站 · 保留 {model.Days} 天"; SetContentSize(595, 425);
        Font = Ui.Font(); BackColor = Color.White; StartPosition = FormStartPosition.CenterParent;
        Resizable = false; MaximizeBox = MinimizeBox = false;
        string NameOf(int n) => n == 2 ? "百度网盘" : "夸克网盘";
        var summary = string.Join("    ·    ", files.GroupBy(x => x.Origin).Select(g => $"{NameOf(g.Key)} {g.Count()} 项"));
        Ui.Label(this, summary, 21, 10, 550, 43, 13, true);
        var list = Ui.FileTable(new Rectangle(24, 60, 545, 179), false);
        list.DataSource = files.Select(p => new { Provider = NameOf(p.Origin), Path = "/" + p.Path }).ToArray();
        var sync = new AntdUI.Checkbox { Text = $"{model.Days} 天后同步删除对应网盘中的原文件", Bounds = new(25, 251, 520, 32) };
        Controls.AddRange([list, sync]);
        var hint = Ui.Label(this, $"可在回收站还原，{model.Days} 天后清除本机记录。网盘原件保留，之后刷新可重新显示。", 24, 284, 548, 57, 10);
        var cancel = Ui.Btn(this, "取消", "", 260, 360, 115, Close);
        bool running = false;
        AntdUI.Button submit = null!;
        submit = Ui.Btn(this, "移入回收站", "", 381, 360, 190, async () =>
        {
            if (running) return;
            Synced = sync.Checked;
            running = true; submit.Enabled = sync.Enabled = cancel.Enabled = false;
            hint.Text = Synced ? "正在保存回收站记录…" : "正在清理本机记录…";
            try
            {
                using var operation = Work.Start("移入回收站");
                var result = await model.Execute(files, Synced, ct, progress: operation.Report);
                Removed = result.Removed; CacheError = result.CacheError;
                running = false; DialogResult = DialogResult.OK;
            }
            catch
            {
                running = false;
                hint.Text = "操作中断，请关闭窗口并刷新网盘核对结果。";
                cancel.Enabled = true;
            }
        }, true);
        sync.CheckedChanged += (_, _) =>
        {
            if (running) return;
            submit.Text = sync.Checked ? "移入并预约删除" : "移入回收站";
            submit.Type = sync.Checked ? AntdUI.TTypeMini.Error : AntdUI.TTypeMini.Primary;
            hint.ForeColor = sync.Checked ? Ui.Danger : Ui.Ink;
            hint.Text = sync.Checked ? $"还原可取消预约。{model.Days} 天后软件运行且原登录有效时，将核对并删除网盘原件，影响所有设备。"
                : $"可在回收站还原，{model.Days} 天后清除本机记录。网盘原件保留，之后刷新可重新显示。";
        };
        FormClosing += (_, e) => { if (running) e.Cancel = true; };
    }
}
