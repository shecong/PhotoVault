namespace PhotoVault;

sealed partial class MainWindow
{
    readonly AntdUI.Panel selectionBar = new() { Visible = false, BackColor = Color.White, Anchor = AnchorStyles.Top | AnchorStyles.Right };
    AntdUI.Button deleteSelected = null!;
    AntdUI.Button batch = null!, saveSelection = null!, selectAll = null!;

    void SetupBatch(int right)
    {
        wall.ContextRequested = ShowFileMenu;
        batch = Ui.Btn(sidebar, "批量下载", "DownloadOutlined", 12, sidebar.Height - 158, 191, BeginSelection);
        batch.Anchor = AnchorStyles.Bottom | AnchorStyles.Left;
        selectionBar.Bounds = new(right - 465, 22, 465, 46);
        content.Controls.Add(selectionBar);
        selectionBar.BringToFront();
        Ui.Btn(selectionBar, "取消", "", 1, 2, 70, EndSelection);
        selectAll = Ui.Btn(selectionBar, "全选当前", "", 72, 2, 106, () =>
        {
            if (wall.Selection is not { } selected) return;
            if (selected.Count == visible.Count) selected.Clear();
            else selected.UnionWith(visible);
            UpdateSelection();
        });
        deleteSelected = Ui.Btn(selectionBar, "删除", "DeleteOutlined", 181, 2, 93, () =>
        {
            if (wall.Selection is { } selected) ConfirmDelete(visible.Where(selected.Contains).ToArray());
        });
        deleteSelected.ForeColor = Ui.Danger;
        saveSelection = Ui.Btn(selectionBar, "下载原件", "DownloadOutlined", 277, 2, 188, SaveSelection, true);
        wall.SelectionChanged += UpdateSelection;
    }

    internal void BeginSelection()
    {
        if (wall.Selection != null) { EndSelection(); return; }
        if (visible.Count == 0) { status.Text = "请先加载要操作的照片或视频"; return; }
        wall.Selection = new();
        search.Visible = refresh.Visible = import.Visible = false;
        selectionBar.Visible = true;
        deleteSelected.Visible = source != 1 || library?.Private != false;
        saveSelection.Visible = source != 0;
        deleteSelected.Width = source == 0 ? 260 : 93;
        SideText(batch, "退出选择");
        batch.Enabled = true;
        UpdateSelection();
    }

    void EndSelection()
    {
        wall.Selection = null;
        SideText(batch, source == 0 ? "批量删除" : source == 1 && library?.Private == false ? "批量下载" : "批量下载 / 删除");
        selectionBar.Visible = false;
        search.Visible = refresh.Visible = import.Visible = true;
        batch.Enabled = true;
        wall.Invalidate();
    }

    void UpdateSelection()
    {
        if (wall.Selection is not { } selected) return;
        selectAll.Text = selected.Count == visible.Count && visible.Count != 0 ? "取消全选" : "全选当前";
        deleteSelected.Enabled = saveSelection.Enabled = selected.Count > 0;
        deleteSelected.Text = source == 0 ? $"删除 ({selected.Count:N0})" : "删除";
        saveSelection.Text = $"下载原件 ({selected.Count:N0})";
        wall.Invalidate();
    }

    void SaveSelection()
    {
        if (source == 0 || wall.Selection is not { Count: > 0 } selected) return;
        var files = visible.Where(selected.Contains).ToArray();
        if (files.Length == 0) return;
        var providers = drives.ToArray();
        var repo = library;
        var github = cloud;
        using var picker = new FolderBrowserDialog
        {
            UseDescriptionForTitle = true,
            Description = $"下载 {files.Length} 个原文件，共 {files.Sum(p => (double)p.Size) / 1048576:N1} MiB。同名自动编号。"
        };
        if (picker.ShowDialog(this) != DialogResult.OK) return;
        var model = new DownloadViewModel(files, async (p, stream, progress, ct) =>
        {
            if (providers[p.Origin] is PanDrive drive) await drive.DownloadOriginal(p, stream, progress, ct);
            else await stream.WriteAsync(await github!.Read(repo!, p.Blob!, ct), ct);
        });
        var session = cloudLife.Token;
        var dialog = new DownloadDialog(model, picker.SelectedPath, Work, session);
        dialog.FormClosed += (_, _) =>
        {
            if (!IsDisposed && !session.IsCancellationRequested)
                status.Text = $"已下载 {model.Saved} / {files.Length} 个原文件";
        };
        EndSelection();
        dialog.Show(this);
    }
}
