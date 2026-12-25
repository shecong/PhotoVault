namespace PhotoVault;

static class RuntimeAssets
{
    // IncludeAllContentForSelfExtract places managed assemblies and data in the same runtime cache.
    public static string DirectoryPath { get; } = FindDirectory();

#if PHOTOVAULT_LITE
    public static bool IsLite => true;
#else
    public static bool IsLite => false;
#endif
    public static string ModelPath { get; } = Path.Combine(
        IsLite ? Path.GetDirectoryName(Environment.ProcessPath!)! : DirectoryPath, "Models", "model_quantized.onnx");
    public static bool ClipAvailable { get; } = !IsLite || File.Exists(ModelPath);

    static string FindDirectory()
    {
        var assemblies = AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES") as string;
        var assembly = assemblies?.Split(Path.PathSeparator).FirstOrDefault(x =>
            string.Equals(Path.GetFileName(x), "PhotoVault.dll", StringComparison.OrdinalIgnoreCase));
        return assembly == null ? AppContext.BaseDirectory : Path.GetDirectoryName(assembly)!;
    }

    // Standalone diagnostics run without opening user sessions or contacting GitHub.
    public static int Verify()
    {
        int stage = 1;
        try
        {
            using var icon = Ui.LoadIcon(32);
            stage = 2;
            using var ai = new Recognition();
            if (ClipAvailable && ai.Query("海边").Length != 512) return stage;
            using var picture = new MemoryStream();
            using (var bitmap = new Bitmap(256, 128))
            {
                using var graphics = Graphics.FromImage(bitmap);
                graphics.Clear(Color.White);
                graphics.DrawString("PhotoVault 123", SystemFonts.DefaultFont, Brushes.Black, 20, 40);
                bitmap.Save(picture, System.Drawing.Imaging.ImageFormat.Png);
            }
            var sample = ai.Analyze(picture.ToArray(), default);
            if (sample.Vector.Length != (ClipAvailable ? 512 : 0)) return stage;
            stage = 3;
            InitializeVideo();
            using var engine = new LibVLCSharp.Shared.LibVLC("--quiet", "--no-audio", "--no-metadata-network-access");
            stage = 4;
            using var db = new Microsoft.Data.Sqlite.SqliteConnection("Data Source=:memory:");
            db.Open();
            return 0;
        }
        catch { return stage; }
    }

    public static void InitializeVideo() =>
        LibVLCSharp.Shared.Core.Initialize(Path.Combine(DirectoryPath, "libvlc", "win-x64"));
}
