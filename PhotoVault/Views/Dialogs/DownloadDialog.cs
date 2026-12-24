namespace PhotoVault;

sealed class DownloadDialog : AppWindow
{
    public DownloadDialog(DownloadViewModel model, string folder, WorkBoard? board = null, CancellationToken lifetime = default)
    {
        Text = "批量下载原件";
        StartPosition = FormStartPosition.CenterParent; Resizable = false;
        MaximizeBox = MinimizeBox = false; BackColor = Color.White; Font = Ui.Font();
        SetContentSize(505, 238);
        var title = Ui.Label(this, "正在下载原件", 23, 14, 455, 38, 15, true);
        var status = Ui.Label(this, "", 24, 56, 456, 30);
        var bar = new AntdUI.Progress { Bounds = new(26, 98, 450, 12), Radius = 6, Fill = Ui.Blue };
        Controls.Add(bar);
        Ui.Label(this, folder, 24, 118, 455, 36, 9).ForeColor = Ui.Muted;
        var stop = CancellationTokenSource.CreateLinkedTokenSource(lifetime);
        WorkBoard.Job? job = null, local = null;
        bool running = true;
        var button = Ui.Btn(this, "取消下载", "", 343, 176, 138, Close);
        var timer = new System.Windows.Forms.Timer { Interval = 200 };
        void Render()
        {
            var done = model.Saved + model.Failed;
            var detail = $"{done} / {model.Total} 项 · {model.Written / 1048576d:N1} MiB";
            job?.Report(detail);
            local?.Report(detail);
            bar.Value = Math.Clamp((float)model.Written / Math.Max(model.Size, 1), 0f, 1f);
            status.Text = $"{done} / {model.Total} 项    ·    {model.Written / 1048576d:N1} / {model.Size / 1048576d:N1} MiB    ·    失败 {model.Failed}";
        }
        timer.Tick += (_, _) => Render();
        FormClosing += (_, e) =>
        {
            if (!running) return;
            if (lifetime.IsCancellationRequested || e.CloseReason != CloseReason.UserClosing) { stop.Cancel(); return; }
            e.Cancel = true;
            stop.Cancel();
            button.Enabled = false;
            title.Text = "正在停止，保留已完成的文件…";
        };
        FormClosed += (_, _) => { timer.Dispose(); job?.Dispose(); if (!running) stop.Dispose(); };
        Shown += async (_, _) =>
        {
            job = board?.Start("下载原件");
            local = Work.Start("进度");
            timer.Start(); Render();
            try { await Task.Run(() => model.Run(folder, stop.Token)); }
            catch (OperationCanceledException) { }
            catch (Exception) { if (!IsDisposed) status.Text = "下载中断，请检查保存目录"; }
            job?.Dispose(); local.Dispose();
            if (IsDisposed) { stop.Dispose(); return; }
            {
                timer.Stop(); Render(); running = false;
                title.Text = (stop.IsCancellationRequested ? "下载已取消" : "下载结束") + $"   ·   已保存 {model.Saved} 项";
                button.Text = "完成"; button.Enabled = true;
                if (model.Failed > 0)
                    Ui.Btn(this, "查看失败项", "", 19, 176, 151, () => Ui.Prompt(this, model.FailureSummary, "未下载的文件（最多显示 8 项）"));
            }
        };
    }
}
