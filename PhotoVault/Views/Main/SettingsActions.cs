namespace PhotoVault;

sealed partial class MainWindow
{
    readonly string settingsDirectory;
    internal AppLock Security { get; }
    internal GeneralSettings Options { get; private set; }
    internal bool CloudLocked { get; private set; }
    CancellationTokenSource cloudLife = new();
    AntdUI.Button? toggle;

    void UpdateLockButton()
    {
        if (toggle == null) return;
        toggle.Text = CloudLocked ? "解锁" : "锁云端";
        toggle.IconSvg = CloudLocked ? "LockOutlined" : "UnlockOutlined";
        toggle.AccessibleName = CloudLocked ? "解锁云端图库" : "设置或锁定云端图库";
    }

    internal async Task ApplySettings(GeneralSettings options, int days)
    {
        await Task.Run(() => { recycle.SaveDays(days); options.Save(settingsDirectory); });
        if (IsDisposed) return;
        Options = options;
        semantic.Checked = RuntimeAssets.ClipAvailable && options.Semantic;
        wall.SetSize(options.Tile);
    }

    internal void AddSettings(AntdUI.PageHeader header)
    {
        var settings = Ui.Btn(header, "设置", "SettingOutlined", header.Width - 519, 2, 94, () => ShowSettings(false));
        toggle = Ui.Btn(header, "锁定", Security.Enabled ? "LockOutlined" : "UnlockOutlined",
            header.Width - 616, 2, 94, async () =>
            {
                if (!Security.Enabled) ShowSettings(true);
                else if (CloudLocked) await EnsureCloudAccess();
                else Lock();
            });
        settings.Height = toggle.Height = 38;
        settings.Anchor = toggle.Anchor = AnchorStyles.Top | AnchorStyles.Right;
        UpdateLockButton();

        async void ShowSettings(bool lockAfter)
        {
            try
            {
                bool enabled = Security.Enabled;
                using var dialog = new SettingsDialog(this, lockAfter);
                if (dialog.ShowDialog(this) != DialogResult.OK) return;
                if (CloudLocked && !Security.Enabled) await EnsureCloudAccess();
                else if (dialog.LockNow || !enabled && Security.Enabled) Lock();
                UpdateLockButton();
            }
            catch { Ui.Prompt(this, "无法读取云端锁，请检查本机账户和存储。"); }
        }
    }

    async Task<bool> EnsureCloudAccess()
    {
        if (CloudLocked)
        {
            if (Security.Enabled)
            {
                using var gate = new UnlockDialog(Security);
                gate.ShowDialog(this);
                if (!gate.Verified || IsDisposed) return false;
            }
            cloudLife.Dispose();
            cloudLife = new();
            CloudLocked = false;
            identity.Text = "GitHub 未连接";
            UpdateLockButton();
            health.Interval = 1500;
            Ready = RestoreAccounts(false);
        }
        var ct = cloudLife.Token;
        await Ready;
        return !ct.IsCancellationRequested && !IsDisposed;
    }

    internal void Lock()
    {
        if (!Security.Enabled || CloudLocked) return;
        CloudLocked = true;
        cloudLife.Cancel();
        foreach (var dialog in OwnedForms.OfType<DownloadDialog>()) dialog.Close();
        if (source != 0) Switch(0);
        foreach (int n in Providers)
        {
            autoIndex.StopAuto(n);
            StopWarm(n);
            restoring[n] = false;
            ranges[n].Clear();
            catalogs[n] = [];
            notes[n] = "";
            var drive = drives[n];
            drives[n] = null;
            drive?.Dispose();
        }
        catalogs[1] = [];
        catalogs[AllDrives] = [];
        cloud?.Dispose();
        cloud = null;
        library = null;
        githubPending = false;
        user = "";
        logout.Visible = false;
        identity.Text = "云端已锁定";
        wall.GitHubCache = null;
        wall.ClearCloudCache();
        UpdateLockButton();
    }
}
