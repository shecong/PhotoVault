namespace PhotoVault;

sealed partial class PrivateGallery
{
    readonly Stack<(int Position, Photo File)[]> undo = new();
    AntdUI.Button batch = null!, all = null!, delete = null!, restore = null!;
    bool deleting;

    void SetupDeletion()
    {
        batch = Ui.Btn(this, "批量选择", "CheckSquareOutlined", 692, 12, 131, () =>
        {
            wall.Selection = wall.Selection == null ? new() : null;
            UpdateSelection();
        });
        all = Ui.Btn(this, "全选当前", "", 698, 55, 126, () =>
        {
            if (wall.Selection is not { } selected) return;
            if (selected.Count == view.Results.Count) selected.Clear();
            else selected.UnionWith(view.Results);
            UpdateSelection();
        });
        delete = Ui.Btn(this, "删除", "DeleteOutlined", 825, 55, 132, () =>
        {
            if (wall.Selection is { } selected) ConfirmDelete(view.Results.Where(selected.Contains).ToArray());
        });
        delete.ForeColor = Ui.Danger;
        batch.Anchor = all.Anchor = delete.Anchor = AnchorStyles.Top | AnchorStyles.Right;
        restore = Ui.Btn(this, "撤销移除", "UndoOutlined", 821, 574, 136, Restore);
        restore.Anchor = AnchorStyles.Bottom | AnchorStyles.Right;
        wall.SelectionChanged += UpdateSelection;
        wall.ContextRequested = (p, point) =>
        {
            if (deleting || drive.Lifetime.IsCancellationRequested) return;
            var menu = new Ui.Popup();
            menu.Add(p.IsVideo ? "播放视频" : "预览照片", () => OpenMedia(view.Results.IndexOf(p)));
            menu.Add("删除…", () => ConfirmDelete([p])).Enabled = scanning == null;
            menu.Show(wall, point);
        };
        UpdateSelection();
    }

    void UpdateSelection()
    {
        bool ready = !deleting && scanning == null;
        batch.Enabled = ready && (view.Results.Count > 0 || wall.Selection != null);
        batch.Text = wall.Selection == null ? "批量选择" : "退出选择";
        all.Visible = delete.Visible = wall.Selection != null;
        all.Enabled = ready && view.Results.Count > 0;
        all.Text = wall.Selection?.Count == view.Results.Count ? "取消全选" : "全选当前";
        delete.Text = wall.Selection is { Count: > 0 } s ? $"删除 ({s.Count})" : "删除";
        delete.Enabled = ready && wall.Selection is { Count: > 0 };
        restore.Visible = undo.Count != 0;
        restore.Enabled = ready;
        scan.Enabled = !deleting && scanning?.IsCancellationRequested != true;
        wall.Invalidate();
    }

    void Restore()
    {
        if (deleting || scanning != null || drive.Lifetime.IsCancellationRequested || !undo.TryPop(out var items)) return;
        foreach (var item in items) gallery.Photos.Insert(Math.Min(item.Position, gallery.Photos.Count), item.File);
        wall.Selection = null;
        Filter();
        BuildTree();
        UpdateSelection();
        status.Text = $"已还原 {items.Length:N0} 项";
    }

    internal async void ConfirmDelete(Photo[] files)
    {
        var ct = drive.Lifetime;
        if (deleting || ct.IsCancellationRequested || scanning != null || files.Length == 0) return;
        var requested = files.ToHashSet();
        var exact = gallery.Photos.Select((p, i) => (Position: i, File: p)).Where(x => requested.Contains(x.File)).ToArray();
        if (exact.Length != files.Length) return;
        using var dialog = new PrivateDeleteDialog(drive, files);
        if (ShowChild(dialog) != DialogResult.OK || ct.IsCancellationRequested) return;
        deleting = true;
        wall.Selection = null;
        UpdateSelection();
        using var job = Work.Start(dialog.DeleteRemote ? "核对并删除网盘原件" : "移除项目");
        try
        {
            if (dialog.DeleteRemote)
            {
                status.Text = "正在核对网盘文件身份和删除结果…";
                var confirmed = await Task.Run(() => drive.DeleteVerified(files, ct), ct);
                if (ct.IsCancellationRequested) return;
                requested = confirmed.ToHashSet();
            }
            else undo.Push(exact);
            gallery.Photos.RemoveAll(requested.Contains);
            wall.ClearCache();
            Filter();
            BuildTree();
            status.Text = !dialog.DeleteRemote ? $"已移除 {files.Length:N0} 项，网盘原件保留"
                : requested.Count == files.Length ? $"已确认删除 {requested.Count:N0} 个网盘原件"
                : $"网盘确认删除 {requested.Count:N0} / {files.Length:N0} 项。其余未确认，已保留显示，请到网盘核对。";
        }
        catch (Exception)
        {
            if (!ct.IsCancellationRequested) status.Text = "网盘未确认删除结果，请到官方客户端核对。";
        }
        finally
        {
            deleting = false;
            if (!ct.IsCancellationRequested) UpdateSelection();
        }
    }
}
