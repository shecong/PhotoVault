namespace PhotoVault;

sealed partial class MainWindow
{
    internal readonly DeletionViewModel recycle;
    readonly System.Windows.Forms.Timer binTimer = new() { Interval = 60000 };
    bool binBusy;
    bool BinBlocked => binBusy || indexing != null || Providers.Any(n => restoring[n] || scans[n] != null);

    void SetupRecycle()
    {
        var bin = Ui.Btn(sidebar, "回收站", "DeleteOutlined", 12, 512, 191, OpenRecycle);
        sidebar.SizeChanged += (_, _) =>
        {
            bin.Top = Math.Min(512, sidebar.Height - 204);
            indexNote.Visible = bin.Top >= indexNote.Bottom;
        };
        binTimer.Tick += (_, _) => CheckExpiry();
        Shown += (_, _) => { binTimer.Start(); CheckExpiry(); };
        FormClosed += (_, _) => binTimer.Dispose();
    }

    async void CheckExpiry()
    {
        if (CloudLocked || !Ready.IsCompleted || BinBlocked || !Enabled || IsDisposed) return;
        var ct = cloudLife.Token;
        binBusy = true;
        try
        {
            foreach (int n in Providers)
            {
                if (ct.IsCancellationRequested || IsDisposed || drives[n] == null || !recycle.Store(n).Exists || scans[n] != null || restoring[n]) continue;
                using var task = Work.Start(sources[n] + "清理到期项");
                if (await recycle.Purge(n, DateTimeOffset.UtcNow, ct) > 0 && !ct.IsCancellationRequested && !IsDisposed)
                    status.Text = sources[n] + "有到期删除未确认，请查看回收站";
            }
        }
        catch { if (!ct.IsCancellationRequested && !IsDisposed) status.Text = "回收站处理未完成，请检查回收站及网盘状态"; }
        finally { binBusy = false; }
    }

    async void OpenRecycle()
    {
        if (!await EnsureCloudAccess()) return;
        var ct = cloudLife.Token;
        await wallRestores;
        if (ct.IsCancellationRequested) return;
        if (BinBlocked)
        {
            Ui.Prompt(this, "扫描、识别或回收站处理正在进行，请稍后再试。"); return;
        }
        binBusy = true;
        using var task = Work.Start("回收站");
        try
        {
            var stores = Providers.Where(n => drives[n] != null).Select(recycle.Store).ToArray();
            var items = await Task.Run(() => stores.SelectMany(s => s.Read()).ToList());
            if (ct.IsCancellationRequested || IsDisposed) return;
            using var dialog = new RecycleDialog(items, recycle);
            var result = dialog.ShowDialog(this);
            if (result is not (DialogResult.OK or DialogResult.Yes)) return;
            var selected = dialog.Selected;
            int count = 0;
            task.Report(result == DialogResult.Yes ? "彻底删除" : "还原文件");
            foreach (var group in selected.GroupBy(r => r.File.Origin))
            {
                if (ct.IsCancellationRequested) return;
                int n = group.Key;
                task.Report($"{sources[n]} · {count} / {selected.Length}");
                var ids = group.Select(r => r.Id).ToHashSet();
                if (result == DialogResult.Yes)
                    count += await recycle.DeleteNow(n, ids, dialog.IncludeLocal, ct);
                else
                {
                    int before = catalogs[n].Count;
                    count += await recycle.Restore(n, ids);
                    if (!ct.IsCancellationRequested && !IsDisposed && drives[n] is Drive drive && catalogs[n].Count > before && warming[n] == null)
                        WarmThumbnails(n, drive, catalogs[n].Skip(before).ToArray());
                }
            }
            if (ct.IsCancellationRequested || IsDisposed) return;
            EndSelection();
            Filter();
            status.Text = result == DialogResult.OK ? $"已还原 {count} 项，跳过 {selected.Length - count} 项" : $"已从回收站清除 {count} / {selected.Length} 项";
            if (count < selected.Length)
                Ui.Prompt(this, status.Text + "。部分项目未完成，请打开回收站或刷新网盘核对。", "操作结果");
        }
        catch { if (!ct.IsCancellationRequested && !IsDisposed) Ui.Prompt(this, "无法完成操作，请检查本地存储并重新打开回收站。"); }
        finally
        {
            binBusy = false;

        }
    }
}
