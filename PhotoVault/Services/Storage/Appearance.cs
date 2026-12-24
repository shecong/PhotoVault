using Microsoft.Win32;

namespace PhotoVault;

enum AppearanceMode { System, Light, Dark }

static class Appearance
{
    static string file = "";
    public static AppearanceMode Preference { get; private set; }
    public static bool IsDark { get; private set; }
    public static event Action? Changed;

    public static void Initialize(string directory)
    {
        file = Path.Combine(directory, "appearance.txt");
        var mode = AppearanceMode.System;
        try
        {
            if (File.Exists(file) && Enum.TryParse<AppearanceMode>(File.ReadAllText(file), out var saved) && Enum.IsDefined(saved))
                mode = saved;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        Apply(mode);
    }

    public static void Save(AppearanceMode mode)
    {
        if (!Enum.IsDefined(mode)) throw new ArgumentOutOfRangeException(nameof(mode));
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        string temp = file + Guid.NewGuid().ToString("N") + ".tmp";
        try { File.WriteAllText(temp, mode.ToString()); File.Move(temp, file, true); }
        finally { File.Delete(temp); }
        Apply(mode);
    }

    internal static Func<bool> ReadSystem { get; set; } = WindowsDark;
    static bool WindowsDark()
    {
        try
        {
            return Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize",
                "AppsUseLightTheme", 1) is int value && value == 0;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException) { return false; }
    }

    internal static void SystemChanged()
    {
        if (Preference == AppearanceMode.System) Apply(Preference);
    }

    static void Apply(AppearanceMode mode)
    {
        bool dark = mode == AppearanceMode.Dark || (mode == AppearanceMode.System && ReadSystem());

        var changed = mode != Preference || dark != IsDark;
        Preference = mode;
        IsDark = dark;
        var target = dark ? AntdUI.TMode.Dark : AntdUI.TMode.Light;
        if (AntdUI.Config.Mode != target) AntdUI.Config.Mode = target;
        if (changed) Changed?.Invoke();
    }
}


