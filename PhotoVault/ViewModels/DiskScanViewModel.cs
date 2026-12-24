using System.Threading.Channels;

namespace PhotoVault;

sealed class DiskScanViewModel
{
    public static string[] Roots() => DriveInfo.GetDrives().Where(d => d.DriveType is DriveType.Fixed or DriveType.Removable && d.IsReady)
        .Select(d => d.Name).ToArray();
    public int Skipped { get; private set; }

    public async Task Run(string[] roots, Action<List<Photo>> receive, CancellationToken ct)
    {
        var batches = Channel.CreateBounded<List<Photo>>(4);
        var worker = Task.Run(async () =>
        {
            var stack = new Stack<string>(roots);
            List<Photo> batch = [];
            var elapsed = System.Diagnostics.Stopwatch.StartNew();
            try
            {
                while (stack.TryPop(out var folder))
                {
                    ct.ThrowIfCancellationRequested();
                    try
                    {
                        foreach (var file in new DirectoryInfo(folder).EnumerateFileSystemInfos())
                        {
                            ct.ThrowIfCancellationRequested();
                            try
                            {
                                if ((file.Attributes & (FileAttributes.System | FileAttributes.ReparsePoint | FileAttributes.Offline)) != 0) continue;
                                if (file is DirectoryInfo dir)
                                {
                                    if (!dir.Name.Equals("$Recycle.Bin", StringComparison.OrdinalIgnoreCase)) stack.Push(dir.FullName);
                                }
                                else if (file is FileInfo info && Photo.Supported(info.Name))
                                    batch.Add(LocalMedia.Inspect(info));
                            }
                            catch (Exception ex) when (ex is UnauthorizedAccessException or IOException) { Skipped++; }
                            if (batch.Count >= 128 || batch.Count > 0 && elapsed.ElapsedMilliseconds >= 80)
                            {
                                await batches.Writer.WriteAsync(batch, ct);
                                batch = [];
                                elapsed.Restart();
                            }
                        }
                    }
                    catch (Exception ex) when (ex is UnauthorizedAccessException or IOException) { Skipped++; }
                }
                if (batch.Count > 0) await batches.Writer.WriteAsync(batch, ct);
            }
            finally { batches.Writer.TryComplete(); }
        });
        await foreach (var group in batches.Reader.ReadAllAsync())
        {
            if (ct.IsCancellationRequested) break;
            receive(group);
            await Task.Delay(12);
        }
        await worker;
    }
}
