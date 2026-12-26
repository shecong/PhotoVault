using LibVLCSharp.Shared;

namespace PhotoVault;

sealed partial class VideoPreview
{
    readonly VideoPlaylist playlist;
    readonly Func<Photo, VideoSource> resolve;
    readonly AntdUI.Button previous, next, save;
    readonly AntdUI.Switch autoplay = new()
    {
        AccessibleName = "自动连续播放", Bounds = new(763, 32, 56, 27), Checked = false
    };
    readonly PlaybackCaption autoLabel = new() { Text = "连播关", Bounds = new(759, 4, 66, 25) };
    Task loading = Task.CompletedTask;
    int generation;
    Action<Stream>? onCompleteFile;
    bool saving, stopped;

    void UpdateNavigation()
    {
        previous.Enabled = !saving && playlist.HasPrevious;
        next.Enabled = !saving && playlist.HasNext;
    }

    void MoveVideo(int step)
    {
        if (closing || saving || !playlist.Move(step)) return;
        RequestVideo();
    }

    void RequestVideo()
    {
        timer.Stop();
        singleClick.Stop();
        model?.Cancel();
        Text = playlist.Count > 1 ? $"{playlist.Position + 1} / {playlist.Count}   ·   {item.Name}" : item.Name;
        duration = elapsed = TimeSpan.Zero;
        LayoutCaption();
        note.Text = "正在加载视频…";
        speed.Text = "↓ 0 KB/s";
        speed.Visible = item.Blob != null;
        seek.Value = 0;
        save.Enabled = play.Enabled = seek.Enabled = false;
        Bar.SetIcon(play, "暂停", "PauseOutlined");
        UpdateNavigation();
        ShowControls();
        loading = LoadTrack(loading, ++generation);
    }

    // Wait for VLC's old callbacks to stop before reusing the render window.
    // A newer request cancels pending reads and supersedes queued selections.
    async Task LoadTrack(Task preceding, int version)
    {
        await Task.Yield();
        await preceding;
        if (version != generation) return;
        using var operation = Work.Start("准备播放");
        try
        {
            await ReleaseTrack();
            if (version != generation) return;
            var file = item;
            var source = resolve(file);
            drive = source.Drive;
            onCompleteFile = source.OnCompleteFile;
            var current = model = new VideoViewModel(file, source.Download);
            var ct = current.Token;
            current.PropertyChanged += (_, _) =>
            {
                if (version == generation) note.Text = current.Status;
            };
            speed.Visible = drive != null || file.Blob != null;
            LayoutCaption();
            timer.Start();
            if (source.Verify != null) await source.Verify(ct);
            ct.ThrowIfCancellationRequested();
            if (source.OpenStream != null || drive != null)
            {
                stream = await Task.Run(() => source.OpenStream != null
                    ? source.OpenStream(ct, current.AddReceived)
                    : drive!.OpenVideo(file, ct, current.AddReceived), ct);
                ct.ThrowIfCancellationRequested();
                input = new PlaybackInput(stream);
            }
            else await current.Prepare();
            ct.ThrowIfCancellationRequested();
            save.Enabled = canSave;
            engine ??= await Task.Run(() =>
            {
                RuntimeAssets.InitializeVideo();
                return new LibVLC("--avi-index=2", "--no-video-title-show", "--no-metadata-network-access",
                    "--no-sub-autodetect-file", "--no-snapshot-preview");
            }, ct);
            ct.ThrowIfCancellationRequested();
            media = input == null ? new Media(engine, current.FilePath, FromType.FromPath) : new Media(engine, input);
            player = new MediaPlayer(engine) { Hwnd = renderer.Handle, EnableMouseInput = false, EnableKeyInput = false };
            if (!player.Play(media)) throw new IOException();
            player.Volume = volume.Value;
            ShowControls();
        }
        catch (Exception)
        {
            if (version != generation) return;
            timer.Stop();
            note.Text = "视频打开失败，请检查文件或连接。";
            ShowControls();
        }
    }

    async Task ReleaseTrack()
    {
        var oldModel = model;
        if (oldModel == null) return;
        oldModel.Cancel();
        var oldPlayer = player;
        var oldMedia = media;
        var oldInput = input;
        var oldStream = stream;
        var completeFile = onCompleteFile;
        onCompleteFile = null;
        model = null;
        player = null;
        media = null;
        input = null;
        stream = null;
        await Task.Run(async () =>
        {
            try { oldPlayer?.Stop(); }
            finally
            {
                oldPlayer?.Dispose();
                oldMedia?.Dispose();
                oldInput?.Dispose();
                if (completeFile != null && oldStream?.TakeCompletedFile() is { } file)
                    completeFile(file);
                oldStream?.Dispose();
                await oldModel.Cleanup();
            }
        });
    }

    async void ClosePlayback(object? sender, FormClosingEventArgs e)
    {
        if (stopped) return;
        e.Cancel = true;
        if (closing) return;
        closing = true;
        generation++;
        timer.Stop();
        singleClick.Stop();
        model?.Cancel();
        Enabled = Bar.Enabled = false;
        using var operation = Work.Start("停止播放");
        try
        {
            await Task.Yield();
            await loading;
            await ReleaseTrack();
            if (engine != null) await Task.Run(engine.Dispose);
        }
        catch (ObjectDisposedException) { }
        finally { stopped = true; if (!IsDisposed) Close(); }
    }

    async void SaveCurrent()
    {
        if (!canSave || closing || saving || model == null) return;
        saving = true;
        save.Enabled = false;
        UpdateNavigation();
        try
        {
            using var picker = new SaveFileDialog { FileName = OriginalFiles.FileName(item) };
            if (picker.ShowDialog(this) != DialogResult.OK) return;
            using var operation = Work.Start("保存视频");
            await model.Save(picker.FileName, stream != null);
            if (!closing) Ui.Prompt(this, "视频已保存");
        }
        catch { if (!closing) Ui.Prompt(this, "无法保存视频"); }
        finally
        {
            saving = false;
            if (!closing) { save.Enabled = true; UpdateNavigation(); }
        }
    }
}
