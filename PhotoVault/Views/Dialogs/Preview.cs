namespace PhotoVault;

sealed class Preview : AppWindow
{
    readonly PictureBox image = new ZoomImage();
    readonly AntdUI.Label info;
    readonly AntdUI.Button save;
    CancellationTokenSource current = new();
    byte[]? data;
    int index;
    readonly List<Photo> list;
    readonly Func<Photo, CancellationToken, Task<byte[]>> read;
    readonly Func<Photo, Bitmap?>? thumbnail;
    readonly bool canSave;
    public Preview(List<Photo> photos, int start, Func<Photo, CancellationToken, Task<byte[]>> loader, Func<Photo, Bitmap?>? thumbnail = null, bool canSave = true)
    {
        this.canSave = canSave;
        list = photos; index = start; read = loader; this.thumbnail = thumbnail;
        StartPosition = FormStartPosition.CenterParent; SetContentSize(1000, 700); MinimumSize = new(710, 480);
        BackColor = Color.FromArgb(20, 21, 24); KeyPreview = true;
        image.Bounds = new(0, 0, 1000, 630); image.Anchor = AnchorStyles.Left | AnchorStyles.Top | AnchorStyles.Bottom | AnchorStyles.Right; Controls.Add(image);
        var prev = Ui.Btn(this, "", "LeftOutlined", 15, 644, 46, () => MoveBy(-1));
        var next = Ui.Btn(this, "", "RightOutlined", 68, 644, 46, () => MoveBy(1));
        prev.Anchor = next.Anchor = AnchorStyles.Bottom | AnchorStyles.Left;
        info = Ui.Label(this, "", 130, 637, 707, 52, 9); info.ForeColor = Ui.Ink; info.Anchor = AnchorStyles.Left | AnchorStyles.Bottom | AnchorStyles.Right;
        save = Ui.Btn(this, photos[start].Blob == null ? "另存为" : "下载原图", "DownloadOutlined", 841, 644, 144, Save, true);
        save.Anchor = AnchorStyles.Bottom | AnchorStyles.Right;
        save.Visible = canSave;
        KeyDown += (_, e) => { if (e.KeyCode == Keys.Escape) Close(); if (e.KeyCode == Keys.Left) MoveBy(-1); if (e.KeyCode == Keys.Right) MoveBy(1); };
        Shown += (_, _) => MoveBy(0);
        FormClosed += (_, _) => { current.Cancel(); image.Image?.Dispose(); data = null; };
    }
    async void MoveBy(int step)
    {
        current.Cancel(); current.Dispose(); current = new();
        var ct = current.Token;
        index = (index + step + list.Count) % list.Count;
        var p = list[index]; Text = $"{p.Name}   ·   {index + 1} / {list.Count}";
        save.Enabled = false; data = null; image.Image?.Dispose(); image.Image = thumbnail?.Invoke(p); info.Text = "正在载入原图…";
        try
        {
            using var operation = Work.Start("载入原图");
            var bytes = await read(p, ct);
            var (bitmap, details, _) = await Task.Run(() => Images.Decode(bytes, 6000, p.Date), ct);
            if (ct.IsCancellationRequested) { bitmap.Dispose(); return; }
            data = canSave ? bytes : null; image.Image?.Dispose(); image.Image = bitmap; info.Text = details; save.Enabled = canSave;
        }
        catch (Exception ex) { if (!ct.IsCancellationRequested) info.Text = "预览失败，请检查图片格式和连接。" + (canSave ? ex.Message : ""); }
    }
    async void Save()
    {
        var bytes = data; if (bytes == null) return;
        using var dialog = new SaveFileDialog { FileName = string.Concat(list[index].Name.Split(Path.GetInvalidFileNameChars())), OverwritePrompt = true };
        if (dialog.ShowDialog(this) != DialogResult.OK) return;
        using var operation = Work.Start("保存原图");
        try { await File.WriteAllBytesAsync(dialog.FileName, bytes); if (!IsDisposed) info.Text = "已保存  " + dialog.FileName; }
        catch (Exception e) { if (!IsDisposed) Ui.Prompt(this, e.Message); }
    }
}
