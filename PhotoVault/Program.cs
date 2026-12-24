namespace PhotoVault;

static class Program
{
    [STAThread]
    static void Main()
    {
        ApplicationConfiguration.Initialize();
        using var instance = new Mutex(true, @"Local\PhotoVault.Desktop", out var first);
        if (!first) return;
        using var window = new MainWindow(Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "PhotoVault", "Sessions"));
        window.StartSessionMonitor();
        Application.Run(window);
    }
}


