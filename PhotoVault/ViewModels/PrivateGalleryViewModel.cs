using System.Threading.Channels;

namespace PhotoVault;

// Only the UI consumer mutates Photos. On scan cancellation drain the pages already delivered,
// but immediately discard everything on account change, lock or expiration.
sealed class PrivateGalleryViewModel(PrivateDrive drive)
{
    public List<Photo> Photos { get; } = [];
    public event Action<int>? Appended;
    public async Task Scan(ScanFolder folder, bool recursive, CancellationToken stop)
    {
        var lifetime = drive.Lifetime;
        using var job = CancellationTokenSource.CreateLinkedTokenSource(lifetime, stop);
        var queue = Channel.CreateBounded<Photo>(new BoundedChannelOptions(256)
            { SingleReader = true, SingleWriter = true });
        var producer = Task.Run(async () =>
        {
            try
            {
                await foreach (var item in drive.Scan(folder, recursive, _ => { }, job.Token))
                    await queue.Writer.WriteAsync(item, job.Token);
            }
            catch (OperationCanceledException) when (job.IsCancellationRequested) { }
            finally { queue.Writer.TryComplete(); }
        });
        try
        {
            while (await queue.Reader.WaitToReadAsync(lifetime))
            {
                lifetime.ThrowIfCancellationRequested();
                int before = Photos.Count;
                while (Photos.Count - before < 128 && queue.Reader.TryRead(out var photo)) Photos.Add(photo);
                Appended?.Invoke(before);
                await Task.Yield();
            }
        }
        finally
        {
            job.Cancel();
            await producer;
        }
    }
}
