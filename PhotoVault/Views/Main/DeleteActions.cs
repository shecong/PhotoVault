namespace PhotoVault;

sealed partial class MainWindow
{
    void ShowFileMenu(Photo p, Point point)
    {
        int n = source;
        if (n >= 2 && p.Origin is not (2 or 3)) return;
        var menu = new Ui.Popup();
        menu.Add(sources[n < 2 ? n : p.Origin] + "   /   " + p.Name).Enabled = false;
        if (n == 0) menu.Add("打开文件所在位置", () => RevealLocalFile(p));
        if (n == 1 && library?.Private == false) menu.Add("选择下载", BeginSelection);
        else menu.Add("删除…", () => { if (source == n) ConfirmDelete([p]); });
        
        menu.Show(wall, point);
    }

    internal static System.Diagnostics.ProcessStartInfo LocateFile(string path)
    {
        var fullPath = Path.GetFullPath(path);
        if (!File.Exists(fullPath)) throw new FileNotFoundException();
        return new(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe"),
            $"/select,\"{fullPath}\"") { UseShellExecute = false };
    }

    async void RevealLocalFile(Photo photo)
    {
        try
        {
            await Task.Run(() =>
            {
                using var explorer = System.Diagnostics.Process.Start(LocateFile(photo.Path));
            });
        }
        catch (Exception ex)
        {
            if (!IsDisposed) Ui.Prompt(this, ex is FileNotFoundException
                ? "文件已移动、已删除或当前无法访问，请刷新本地照片。" : "无法打开文件所在位置。");
        }
    }

    void ConfirmGalleryDelete(Photo[] files)
    {
        int n = source;
        if (indexing != null || n == 0 && diskJob != null)
        {
            Ui.Prompt(this, "请先停止本地扫描或手动识别，再删除文件。");
            return;
        }
        var repo = n == 1 ? library : null;
        if (n == 1 && repo?.Private != true) return;
        using var dialog = new GalleryDeleteDialog(files, repo);
        if (dialog.ShowDialog(this) != DialogResult.OK || source != n || busy) return;
        var original = dialog.DeleteOriginal;
        var scope = Scope;
        Run(async progress =>
        {
            var ct = n == 0 ? lifetime.Token : cloudLife.Token;
            var client = cloud;
            var snapshot = catalogs[n].ToArray();
            var result = await Task.Run(async () =>
            {
                var valid = snapshot.ToHashSet(ReferenceEqualityComparer.Instance);
                if (!files.All(valid.Contains)) throw new IOException("列表已更新，请重新选择。");
                var removed = original && n == 0 ? LocalFiles.Recycle(files, ct, progress: progress.Report) : files.ToList();
                var set = removed.ToHashSet(ReferenceEqualityComparer.Instance);
                var kept = original && n == 1 ? await client!.Delete(repo!, files, ct) :
                    snapshot.Where(p => !set.Contains(p)).ToList();
                bool clean = true;
                try
                {
                    if (File.Exists(indexPath)) { using var db = new SearchIndex(indexPath); db.Remove(scope, removed); }
                }
                catch { clean = false; }
                return (kept, removed.Count, clean);
            }, ct);
            ct.ThrowIfCancellationRequested();
            catalogs[n] = result.kept;
            if (n == 0) RequestChecks();
            if (source == n)
            {
                EndSelection();
                searching?.Cancel();
                featureCache = new();
                wall.ClearCache();
                Filter();
            }
            return $"{(original ? "已删除" : "已移除")} {result.Count} / {files.Length} 项" +
                (result.clean ? "" : "，索引清理失败");
        }, original ? "删除原件" : "移除列表记录");
    }

    void ConfirmDelete(Photo[] files)
    {
        if (files.Length == 0 || busy) return;
        if (source < 2) { ConfirmGalleryDelete(files); return; }
        if (binBusy || indexing != null || files.Any(p => scans[p.Origin] != null || restoring[p.Origin]))
        {
            Ui.Prompt(this, "请等待回收站处理、扫描、恢复或手动识别任务结束，再核对要删除的文件。", "文件正在使用");
            return;
        }
        using var dialog = new DeleteDialog(files, recycle, cloudLife.Token);
        if (dialog.ShowDialog(this) != DialogResult.OK) return;
        EndSelection();
        searching?.Cancel(); featureCache = new();
        wall.ClearCache();
        Filter();
        status.Text =  $"已移入回收站 {dialog.Removed} / {files.Length} 项 · 保留 {recycle.Days} 天";
        if (dialog.Removed < files.Length || dialog.CacheError)
            Ui.Prompt(this, status.Text + (dialog.Removed < files.Length ?
                "\n未移入回收站的文件仍保留在照片墙。" : "") +
                (dialog.CacheError ? "\n请检查本地存储和回收站记录。" : ""), "操作结果");
    }
}
