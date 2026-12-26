using LibVLCSharp.Shared;

namespace PhotoVault;

sealed partial class VideoPreview : AppWindow
{
    readonly System.Windows.Forms.Timer timer = new() { Interval = 200 };
    readonly AntdUI.Slider seek = new() { AccessibleName = "播放进度", MaxValue = 1000, Fill = Ui.Blue, BackColor = Color.Transparent, TrackColor = Color.FromArgb(214, 219, 227), ShowValue = false, KeyboardModifyEnabled = false, WheelModifyEnabled = false, Enabled = false };
    readonly AntdUI.Slider volume = new()
    {
        AccessibleName = "播放音量", MaxValue = 100, Value = 100,
        BackColor = Color.Transparent, TrackColor = Color.FromArgb(214, 219, 227),
        KeyboardModifyEnabled = false, WheelModifyEnabled = false, ShowValue = false,
        Bounds = new(635, 30, 113, 32)
    };
    readonly PlaybackCaption volumeText = new() { Text = "音量 100%", Bounds = new(633, 4, 115, 25) };
    readonly PlaybackCaption speed = new() { AccessibleName = "加载网速", Text = "↓ 0 KB/s", Bounds = new(458, 4, 115, 25) };
    int wheelDelta;
    readonly Panel screen = new() { BackColor = Color.Black };
    // Route pointer input to the outer panel instead of VLC's native child.
    readonly Panel renderer = new() { BackColor = Color.Black, Enabled = false, Dock = DockStyle.Fill };
    long lastActivity;
    Point? lastPointer;
    internal PlaybackBar Bar { get; } = new();
    readonly PlaybackCaption note;
    readonly AntdUI.Button play, speaker, fullscreenButton;
    int audibleLevel = 100;
    const string MutedIcon = "<svg viewBox='0 0 24 24' xmlns='http://www.w3.org/2000/svg'><path fill='none' stroke='currentColor' stroke-width='2' stroke-linejoin='round' stroke-linecap='round' d='M3 9h4l5-5v16l-5-5H3z M16 10l5 5 M21 10l-5 5'/></svg>";
    VideoViewModel? model;
    Photo item => playlist.Current;
    PanDrive? drive;
    LibVLC? engine;
    MediaPlayer? player;
    Media? media;
    PlaybackInput? input;
    RangeVideoStream? stream;
    bool closing, fullScreen, wasMaximized;
    readonly System.Windows.Forms.Timer singleClick = new();
    Point clickPosition;
    long clickStarted;

    public VideoPreview(Photo p, Func<Stream, IProgress<long>, CancellationToken, Task> download, PanDrive? drive = null)
        : this(new VideoPlaylist([p], 0), _ => new VideoSource(download, drive)) { }

    readonly bool canSave;
    internal VideoPreview(VideoPlaylist playlist, Func<Photo, VideoSource> resolve, bool canSave = true)
    {
        this.canSave = canSave;
        this.playlist = playlist;
        this.resolve = resolve;
        Text = item.Name; BackColor = Color.FromArgb(22, 23, 26); SetContentSize(960, 620);
        MinimumSize = new Size(670, 420); StartPosition = FormStartPosition.CenterParent;
        screen.Dock = DockStyle.Fill;
        screen.Controls.Add(renderer);
        Controls.Add(screen);
        previous = Bar.AddButton(10, "上一个视频", "StepBackwardOutlined", () => MoveVideo(-1));
        next = Bar.AddButton(104, "下一个视频", "StepForwardOutlined", () => MoveVideo(1));
        previous.Anchor = next.Anchor = AnchorStyles.Bottom | AnchorStyles.Left;
        play = Bar.AddButton(57, "暂停", "PauseOutlined", Toggle);
        speaker = Bar.AddButton(580, "静音", "SoundOutlined", () =>
            volume.Value = volume.Value == 0 ? audibleLevel : 0);
        fullscreenButton = Bar.AddButton(897, "全屏", "FullscreenOutlined", ToggleFullScreen);
        play.Enabled = false; play.Anchor = AnchorStyles.Bottom | AnchorStyles.Left;
        seek.Bounds = new(155, 30, 418, 32);
        seek.Anchor = AnchorStyles.Left | AnchorStyles.Bottom | AnchorStyles.Right;
        Bar.Controls.Add(seek);
        Bar.Controls.AddRange([volume, volumeText, speed, autoplay, autoLabel]);
        autoplay.Anchor = autoLabel.Anchor = AnchorStyles.Bottom | AnchorStyles.Right;
        autoplay.CheckedChanged += (_, _) =>
        {
            autoLabel.Text = autoplay.Checked ? "连播开" : "连播关";
            ShowControls();
        };
        autoLabel.Click += (_, _) => autoplay.Checked = !autoplay.Checked;
        volume.Anchor = volumeText.Anchor = speed.Anchor = AnchorStyles.Bottom | AnchorStyles.Right;
        volume.ValueChanged += (_, _) =>
        {
            if (closing) return;
            if (volume.Value > 0) audibleLevel = volume.Value;
            if (volume.Value == 0) Bar.SetIcon(speaker, "取消静音", MutedIcon);
            else Bar.SetIcon(speaker, "静音", "SoundOutlined");
            volumeText.Text = $"音量 {volume.Value}%";
            if (player != null) player.Volume = volume.Value;
            ShowControls();
        };
        note = new() { Text = "正在连接视频…", Bounds = new(154, 4, 345, 25) };
        Bar.Controls.Add(note);
        Bar.ClientSizeChanged += (_, _) => LayoutCaption();
        save = Bar.AddButton(837, "另存为", "DownloadOutlined", SaveCurrent);
        save.Visible = canSave;
        save.Enabled = false;
        screen.MouseDown += VideoMouseDown;
        singleClick.Tick += (_, _) =>
        {
            singleClick.Stop();
            if (play.Enabled && !closing) Toggle();
        };
        Disposed += (_, _) => singleClick.Dispose();
        foreach (Control control in new Control[] { this, screen, Bar, note, seek, play, save, speaker, fullscreenButton, volume, volumeText, speed, previous, next, autoplay, autoLabel })
        {
            control.MouseWheel += ChangeVolume;
            control.MouseMove += (_, e) =>
            {
                var point = control.PointToScreen(e.Location);
                if (lastPointer == point) return;
                lastPointer = point;
                ShowControls();
            };
            control.MouseDown += (_, _) => ShowControls();
            control.MouseUp += (_, _) => ShowControls();
        }
        timer.Tick += (_, _) => UpdatePlayback();
        seek.MouseUp += (_, _) => SeekToSlider();
        KeyPreview = true;
        KeyDown += (_, e) => HandlePlaybackKey(e);
        FormClosing += ClosePlayback;
        FormClosed += (_, _) => timer.Dispose();
        Shown += (_, _) =>
        {
            Bar.Follow(this, screen);
            RequestVideo();
        };
    }

    void LayoutCaption()
    {
        bool compact = Bar.ClientSize.Width < 810;
        previous.Top = play.Top = next.Top = compact ? 26 : 15;
        int x = compact ? 12 : 154;
        int right = Bar.ClientSize.Width - (drive != null || item.Blob != null ? 505 : 390);
        note.Bounds = new(x, 4, Math.Max(1, right - x), 25);
        if (duration > TimeSpan.Zero) PaintTime();
    }

    void VideoMouseDown(object? sender, MouseEventArgs e)
    {
        if (closing || e.Button != MouseButtons.Left) return;
        if (Bar.ForwardIconClick(screen.PointToScreen(e.Location))) return;
        // Defer the first click until Windows' double-click interval expires.
        // A Panel may deliver the second press as another single MouseDown.
        var now = Environment.TickCount64;
        var tolerance = SystemInformation.DoubleClickSize;
        if (singleClick.Enabled)
        {
            singleClick.Stop();
            if (e.Clicks == 2 || (now - clickStarted <= singleClick.Interval &&
                Math.Abs(e.X - clickPosition.X) * 2 <= tolerance.Width &&
                Math.Abs(e.Y - clickPosition.Y) * 2 <= tolerance.Height))
            {
                ToggleFullScreen();
                return;
            }
            if (play.Enabled) Toggle();
        }
        clickPosition = e.Location;
        clickStarted = now;
        singleClick.Interval = SystemInformation.DoubleClickTime;
        singleClick.Start();
    }

    void ChangeVolume(object? sender, MouseEventArgs e)
    {
        if (closing || e is HandledMouseEventArgs { Handled: true }) return;
        if (e is HandledMouseEventArgs handled) handled.Handled = true;
        wheelDelta += e.Delta;
        int steps = wheelDelta / SystemInformation.MouseWheelScrollDelta;
        wheelDelta %= SystemInformation.MouseWheelScrollDelta;
        volume.Value = Math.Clamp(volume.Value + steps * 5, 0, 100);
        ShowControls();
    }

    protected override bool ProcessCmdKey(ref Message msg, Keys keyData) =>
        PlaybackCommand(keyData, msg.LParam) || base.ProcessCmdKey(ref msg, keyData);

    internal void HandlePlaybackKey(KeyEventArgs e)
    {
        if (PlaybackCommand(e.KeyData, 0)) e.SuppressKeyPress = true;
    }

    internal bool PlaybackCommand(Keys key, nint flags)
    {
        if (closing || key is not (Keys.Escape or Keys.Space or Keys.Left or Keys.Right)) return false;
        if ((flags & 0x40000000) != 0 && key is Keys.Space or Keys.Escape) return true;
        singleClick.Stop();
        if (key == Keys.Escape)
        {
            if (fullScreen) ToggleFullScreen();
            else Close();
            return true;
        }
        ShowControls();
        if (key == Keys.Space)
        {
            if (play.Enabled) Toggle();
        }
        else if (player != null && seek.Enabled && player.Length > 0)
        {
            long target = player.Time + (key == Keys.Right ? 5000L : -5000L);
            player.Time = Math.Clamp(target, 0, player.Length - 1);
        }
        return true;
    }

    void ToggleFullScreen()
    {
        if (!fullScreen)
        {
            wasMaximized = WindowState == FormWindowState.Maximized;
            // AntdUI keeps the taskbar work area if FullRestore starts maximized.
            if (wasMaximized) MaxRestore();
        }
        fullScreen = !fullScreen;
        TitleBarVisible = !fullScreen;
        if (fullScreen) Bar.SetIcon(fullscreenButton, "退出全屏", "FullscreenExitOutlined");
        else Bar.SetIcon(fullscreenButton, "全屏", "FullscreenOutlined");
        FullRestore();
        if (!fullScreen && wasMaximized && WindowState != FormWindowState.Maximized) Max();
        ShowControls();
    }

    protected override void OnAppearanceChanged()
    {
        autoplay.Fill = volume.Fill = seek.Fill = Ui.Blue;
        Bar.Invalidate(true);
    }

    internal void SeekToSlider()
    {
        if (player == null || !seek.Enabled || player.Length <= 0) return;
        ShowControls();
        player.Time = player.Length * seek.Value / seek.MaxValue;
    }

    void ShowControls()
    {
        lastActivity = Environment.TickCount64;
        if (!closing && Visible && Enabled && WindowState != FormWindowState.Minimized && !Bar.IsDisposed && !Bar.Visible)
            Bar.Show(this);
    }

    void UpdatePlayback()
    {
        if (closing || model == null) return;
        if (drive != null || item.Blob != null)
        {
            model.SampleSpeed();
            speed.Text = "↓ " + model.Speed;
        }
        if (player == null) return;
        var state = player.State;
        if (state != VLCState.Playing || seek.Capture || autoplay.Capture || volume.Capture || play.Capture || !Enabled)
            ShowControls();
        else if (Bar.Visible && Environment.TickCount64 - lastActivity >= 3000)
            Bar.Hide();
        if (state == VLCState.Error || input?.Failed == true)
        {
            ShowControls();
            duration = TimeSpan.Zero;
            note.Text = "视频读取中断或格式不支持，请重新打开或另存原文件。";
            play.Enabled = seek.Enabled = false; timer.Stop(); return;
        }
        if (state == VLCState.Ended)
        {
            if (saving || !Enabled || !Visible) return;
            timer.Stop();
            seek.Value = seek.MaxValue;
            elapsed = duration;
            if (duration > TimeSpan.Zero) PaintTime();
            if (autoplay.Checked && playlist.HasNext) { MoveVideo(1); return; }
            Bar.SetIcon(play, "重播", "ReloadOutlined"); play.Enabled = true;
            seek.Enabled = false; return;
        }
        if (player.Length <= 0) return;
        play.Enabled = true;
        if (state == VLCState.Paused) Bar.SetIcon(play, "播放", "CaretRightOutlined");
        else Bar.SetIcon(play, "暂停", "PauseOutlined");
        seek.Enabled = player.IsSeekable && stream?.CanSeek != false;
        if (!seek.Capture) seek.Value = (int)Math.Clamp(player.Time * 1000 / player.Length, 0L, 1000L);
        elapsed = TimeSpan.FromMilliseconds(Math.Clamp(player.Time, 0L, player.Length));
        duration = TimeSpan.FromMilliseconds(player.Length);
        PaintTime();
    }

    TimeSpan elapsed, duration;

    void PaintTime()
    {
        string mode = stream == null ? "" : stream.Progressive ? "边下边播" : stream.CanSeek ? "按需播放" : "仅顺序播放";
        string time = note.Width < 185 && duration.TotalHours < 1
            ? $@"{elapsed:mm\:ss} / {duration:mm\:ss}"
            : $@"{elapsed:hh\:mm\:ss} / {duration:hh\:mm\:ss}";
        if (note.Width >= 245 && mode.Length > 0) time += "    " + mode;
        if (note.Width > 270)
        {
            string detail = time + "    " + item.Name;
            if (TextRenderer.MeasureText(detail, note.Font).Width < note.Width - 5) time = detail;
        }
        if (note.Text != time) note.Text = time;
    }

    void Toggle()
    {
        if (player == null || closing) return;
        ShowControls();
        if (player.State == VLCState.Ended) { if (!saving) RequestVideo(); }
        else player.SetPause(player.State != VLCState.Paused);
    }
}
