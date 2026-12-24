namespace PhotoVault;

static class Program
{
    [STAThread]
    static void Main(string[] args)
    {
        ApplicationConfiguration.Initialize();
        if (args is ["--verify-runtime"])
        {
            Environment.ExitCode = RuntimeAssets.Verify();
            return;
        }
        using var instance = new Mutex(false, @"Local\PhotoVault.Desktop");
        try { if (!instance.WaitOne(0)) return; }
        catch (AbandonedMutexException) { }
        _ = AppUpdate.Cleanup(args);
        using var window = new MainWindow(Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "PhotoVault", "Sessions"));
        window.StartSessionMonitor();
        window.Shown += (_, _) => window.StartUpdateChecks();
        Application.Run(window);
        instance.ReleaseMutex();
        instance.Dispose();
        AppUpdate.Finish();
    }
}
