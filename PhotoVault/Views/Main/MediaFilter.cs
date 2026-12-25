namespace PhotoVault;

sealed partial class MainWindow
{
    MediaKind filter => gallery.Filter;
    readonly List<AntdUI.Button> filterButtons = [];

    AntdUI.Button localFilter = null!;

    internal async Task ApplyLocalFilter(GeneralSettings options)
    {
        await Task.Run(() => options.Save(settingsDirectory));
        if (IsDisposed) return;
        Options = options;
        gallery.LocalPredicate = options.LocalPredicate();
        PaintFilter();
        if (source != 0) return;
        if (wall.Selection != null) EndSelection();
        Filter();
    }

    void AddMediaFilter(int right)
    {
        localFilter = Ui.Btn(content, "筛选", "FilterOutlined", right - 590, 72, 88, () =>
        {
            using var dialog = new LocalFilterDialog(this);
            dialog.ShowDialog(this);
        });
        localFilter.Anchor = AnchorStyles.Top | AnchorStyles.Right;
        localFilter.Height = 32;
        localFilter.Font = Ui.Font(9);
        var panel = new AntdUI.Panel { Radius = 8, Bounds = new(right - 499, 72, 186, 32), Back = Color.FromArgb(242, 244, 247),
            Anchor = AnchorStyles.Top | AnchorStyles.Right };
        content.Controls.Add(panel);
        string[] names = ["全部", "照片", "视频"];
        for (int i = 0; i < names.Length; i++)
        {
            var kind = (MediaKind)i;
            var b = Ui.Btn(panel, names[i], "", i * 62, 0, 62, () => SelectMedia(kind));
            b.IconSvg = null; b.Height = 32; b.Radius = 7; b.Font = Ui.Font(9);
            filterButtons.Add(b);
        }
        PaintFilter();
    }
    internal void SelectMedia(MediaKind kind)
    {
        gallery.Filter = kind;
        PaintFilter();
        Filter();
    }
    void PaintFilter()
    {
        localFilter.ForeColor = Options.HideSmall || Options.HideVideoTypes || Options.HideUnreadable ? Ui.Blue : Ui.Ink;
        if (filterButtons[0].Parent is AntdUI.Panel group) group.Back = Ui.Pill;
        for (int i = 0; i < filterButtons.Count; i++)
        {
            bool active = (int)filter == i;
            filterButtons[i].DefaultBack = active ? Ui.Active : Ui.Pill;
            filterButtons[i].ForeColor = active ? Ui.Blue : Ui.Ink;
        }
    }

    void OpenMedia(int i)
    {
        if (i < 0 || i >= visible.Count) return;
        var item = visible[i];
        if (!item.IsVideo)
        {
            var photos = visible.Where(p => !p.IsVideo).ToList();
            using var view = new Preview(photos, photos.IndexOf(item), (p, ct) => Bytes(p, false, ct), wall.CopyPreview);
            view.ShowDialog(this);
            return;
        }
        var queue = new VideoPlaylist(visible, i);
        var providers = drives.ToArray();
        var repo = library;
        var github = cloud;
        using var video = new VideoPreview(queue, file =>
        {
            if (providers[file.Origin] is PanDrive drive)
                return new VideoSource((output, progress, ct) => drive.DownloadOriginal(file, output, progress, ct), drive);
            var access = cloudLife.Token;
            Action<Stream>? recover = file.Blob != null && file.Thumb == null && !wall.Ready(file)
                ? data => _ = RecoverVideoCover(github!, repo!, file, data, access) : null;
            return new VideoSource(async (output, progress, ct) =>
            {
                var data = await github!.Read(repo!, file.Blob!, ct, progress);
                await output.WriteAsync(data, ct);
                recover?.Invoke(new MemoryStream(data, false));
            }, OpenStream: file.Blob == null ? null : (ct, received) => github!.OpenVideo(repo!, file, ct, received),
                OnCompleteFile: recover);
        });
        video.ShowDialog(this);
    }

    async Task RecoverVideoCover(Cloud client, Library repo, Photo video, Stream data, CancellationToken ct)
    {
        try
        {
            using (data) await client.CachePlayedVideo(repo, video, data, ct).ConfigureAwait(false);
            await wall.InvokeAsync(() =>
            {
                if (client == cloud && library == repo && !CloudLocked) wall.RefreshMissingCover(video);
            }, ct);
        }
        catch (Exception) { /* A missing preview must never interrupt playback or saving the original. */ }
    }
}
