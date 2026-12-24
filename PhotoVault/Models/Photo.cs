namespace PhotoVault;

record Photo(string Path, long Size, DateTime Date, string? Blob = null, string? Thumb = null, int Origin = 0)
{
    public int LongEdge { get; init; }
    public string Name => System.IO.Path.GetFileName(Path);
    public bool IsVideo => VideoFile(Path);
    public static bool VideoFile(string name) => System.IO.Path.GetExtension(name).ToLowerInvariant() is
        ".mp4" or ".mov" or ".m4v" or ".avi" or ".mkv" or ".webm" or ".wmv" or ".flv"
        or ".3gp" or ".mpg" or ".mpeg" or ".m2ts" or ".mts" or ".ts" or ".rmvb";
    public static bool Supported(string name) => VideoFile(name) || System.IO.Path.GetExtension(name).ToLowerInvariant() is ".jpeg" or ".jpg" or ".png" or ".bmp" or ".gif";
}
record Library(string Name, string Branch, bool Private);
