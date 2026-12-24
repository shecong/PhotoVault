namespace PhotoVault;

static class OriginalFiles
{
    public static string FileName(Photo p)
    {
        var invalid = Path.GetInvalidFileNameChars();
        var name = new string(p.Name.Select(c => invalid.Contains(c) ? '_' : c).ToArray());
        var stem = Path.GetFileNameWithoutExtension(name).Trim().TrimEnd('.');
        if (stem.Length == 0) stem = "媒体";
        if (stem.Length > 150) stem = stem[..150];
        if (System.Text.RegularExpressions.Regex.IsMatch(stem, @"^(con|prn|aux|nul|com[0-9]|lpt[0-9])(\.|$)",
                System.Text.RegularExpressions.RegexOptions.IgnoreCase)) stem = "_" + stem;
        return stem + Path.GetExtension(name);
    }

    public static Task<string> SaveAs(string destination, Photo item, Func<Stream, CancellationToken, Task> write,
        CancellationToken ct) => Save(destination, item, write, true, ct);

    public static Task<string> SaveNew(string directory, Photo item, Func<Stream, CancellationToken, Task> write,
        CancellationToken ct) => Save(Path.Combine(directory, FileName(item)), item, write, false, ct);

    static async Task<string> Save(string target, Photo item, Func<Stream, CancellationToken, Task> write,
        bool overwrite, CancellationToken ct)
    {
        var directory = Path.GetDirectoryName(Path.GetFullPath(target))!;
        string partial = Path.Combine(directory, ".photovault-" + Guid.NewGuid().ToString("N") + ".part");
        bool created = false;
        try
        {
            await using (var output = new FileStream(partial, FileMode.CreateNew, FileAccess.Write, FileShare.None, 131072, true))
            {
                created = true;
                await write(output, ct).ConfigureAwait(false);
                if (output.Length <= 0 || item.Size > 0 && output.Length != item.Size)
                    throw new InvalidDataException("原文件大小不符");
            }
            for (int i = 0; ; i++)
            {
                ct.ThrowIfCancellationRequested();
                var path = i == 0 ? target : Path.Combine(directory,
                    $"{Path.GetFileNameWithoutExtension(target)} ({i}){Path.GetExtension(target)}");
                try { File.Move(partial, path, overwrite); created = false; return path; }
                catch (IOException) when (!overwrite && (File.Exists(path) || Directory.Exists(path))) { }
            }
        }
        finally { if (created) File.Delete(partial); }
    }
}
