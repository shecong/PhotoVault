using System.Text.Json;

namespace PhotoVault;

sealed record GeneralSettings(int Tile = Wall.Medium, bool Semantic = true, bool RestoreWall = true, bool Recursive = true,
    bool HideSmall = true, int SmallLimit = 256, bool HideVideoTypes = true, string VideoTypes = "ts", bool HideUnreadable = false, bool CompactSidebar = false)
{
    public static string[] Extensions(string? value) => (value ?? "").Split([',', '，', ' ', ';', '；', '\t'],
        StringSplitOptions.RemoveEmptyEntries).Select(x => x.TrimStart('.').ToLowerInvariant()).Distinct().ToArray();

    public Func<Photo, bool> LocalPredicate()
    {
        var excluded = Extensions(VideoTypes).Select(x => "." + x).ToHashSet(StringComparer.OrdinalIgnoreCase);
        return p => (!HideUnreadable || LocalMediaProbe.Get(p) != ProbeResult.Unreadable) &&
            !(HideSmall && p.LongEdge > 0 && p.LongEdge <= SmallLimit) &&
            !(HideVideoTypes && excluded.Contains(Path.GetExtension(p.Path)) && p.IsVideo);
    }

    static string PathFor(string directory) => Path.Combine(directory, "general.json");

    public static GeneralSettings Read(string directory)
    {
        try
        {
            var settings = JsonSerializer.Deserialize<GeneralSettings>(File.ReadAllText(PathFor(directory)));
            if (settings?.Tile is Wall.Small or Wall.Medium or Wall.Large) return settings;
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException) { }
        return new();
    }

    public void Save(string directory)
    {
        Directory.CreateDirectory(directory);
        var target = PathFor(directory);
        var temp = target + Guid.NewGuid().ToString("N") + ".tmp";
        try { File.WriteAllText(temp, JsonSerializer.Serialize(this)); File.Move(temp, target, true); }
        finally { File.Delete(temp); }
    }
}
