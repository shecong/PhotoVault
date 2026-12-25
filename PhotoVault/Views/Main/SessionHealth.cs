namespace PhotoVault;

sealed partial class MainWindow
{
    readonly bool[] expired = new bool[4];
    readonly System.Windows.Forms.Timer health = new() { Interval = 1500 };
    readonly HashSet<PanDrive> checking = new();

    string Marker(int index) => Path.Combine(settingsDirectory, $"expired-{index}.flag");
    internal bool Expired(int n) => expired[n];

    void SetExpired(int n, bool value)
    {
        expired[n] = value;
        SideText(nav[n], value ? sources[n] + "  已失效" : sources[n]);
        nav[n].Font = Ui.Font(value ? 9 : 10);
        PaintNavigation(source);
        try
        {
            if (!value) File.Delete(Marker(n));
            else { Directory.CreateDirectory(settingsDirectory); File.WriteAllText(Marker(n), "expired"); }
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    internal void StartSessionMonitor()
    {
        health.Tick += (_, _) =>
        {
            if (CloudLocked || !Ready.IsCompleted || !Enabled || binBusy || IsDisposed) return;
            health.Interval = 300000;
            foreach (int n in Providers) _ = CheckAccount(n);
        };
        Shown += (_, _) => health.Start();
        FormClosed += (_, _) => health.Dispose();
    }

    internal async Task CheckAccount(int n)
    {
        if (cloudLife.IsCancellationRequested || drives[n] is not PanDrive drive || scans[n] != null ||
            restoring[n] || !checking.Add(drive)) return;
        using var task = Work.Start("验证" + sources[n] + "登录");
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cloudLife.Token);
        timeout.CancelAfter(TimeSpan.FromSeconds(12));
        try
        {
            var invalid = await Task.Run(() => drive.LoginExpired(timeout.Token));
            if (!invalid || timeout.IsCancellationRequested || IsDisposed || drives[n] != drive) return;
            if (Enabled && !busy && Ready.IsCompleted && scans[n] == null && !restoring[n] && !binBusy && indexing == null) await ExpireDrive(n);
            else if (!IsDisposed) health.Interval = 15000;
        }
        finally { checking.Remove(drive); }
    }
}
