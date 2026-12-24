using Microsoft.VisualBasic.FileIO;

namespace PhotoVault;

static class LocalFiles
{
    public static List<Photo> Recycle(Photo[] items, CancellationToken ct, Action<string>? send = null, Action<string>? progress = null)
    {
        List<Photo> removed = [];
        int done = 0;
        foreach (var p in items)
        {
            if (ct.IsCancellationRequested) break;
            progress?.Invoke($"{++done} / {items.Length}");
            try
            {
                var info = new FileInfo(p.Path);
                if (p.Blob != null || !Path.IsPathFullyQualified(p.Path) || !Photo.Supported(p.Name) ||
                    !info.Exists || info.Length != p.Size || info.LastWriteTime != p.Date ||
                    (info.Attributes & (FileAttributes.ReparsePoint | FileAttributes.System)) != 0) continue;
                if (send != null) send(info.FullName);
                else FileSystem.DeleteFile(info.FullName, UIOption.AllDialogs, RecycleOption.SendToRecycleBin, UICancelOption.ThrowException);
                removed.Add(p);
            }
            catch (OperationCanceledException) { break; }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException) { }
        }
        return removed;
    }
}
