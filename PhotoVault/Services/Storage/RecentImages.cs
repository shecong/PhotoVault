namespace PhotoVault;

// Per authenticated client. A thumbnail fallback and a simultaneous preview can share one original.
sealed class RecentImages : IDisposable
{
    const int Budget = 24 * 1024 * 1024;
    readonly LinkedList<(string Key, byte[] Bytes)> items = new();
    readonly SemaphoreSlim[] lanes = Enumerable.Range(0, 32).Select(_ => new SemaphoreSlim(1)).ToArray();
    int used;
    bool disposed;

    public async Task<byte[]> Get(string key, Func<CancellationToken, Task<byte[]>> load, CancellationToken ct)
    {
        var lane = lanes[(uint)key.GetHashCode() % lanes.Length];
        await lane.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            lock (items)
            {
                ObjectDisposedException.ThrowIf(disposed, this);
                for (var node = items.First; node != null; node = node.Next)
                {
                    if (node.Value.Key != key) continue;
                    items.Remove(node);
                    items.AddFirst(node);
                    return node.Value.Bytes;
                }
            }
            var bytes = await load(ct).ConfigureAwait(false);
            ct.ThrowIfCancellationRequested();
            lock (items)
            {
                if (disposed || bytes.Length > Budget) return bytes;
                while (items.Count >= 64 || used + bytes.Length > Budget)
                {
                    used -= items.Last!.Value.Bytes.Length;
                    items.RemoveLast();
                }
                items.AddFirst((key, bytes));
                used += bytes.Length;
            }
            return bytes;
        }
        finally { lane.Release(); }
    }
    public void Dispose()
    {
        lock (items) { disposed = true; items.Clear(); used = 0; }
    }
}
