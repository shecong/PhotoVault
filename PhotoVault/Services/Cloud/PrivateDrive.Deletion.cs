namespace PhotoVault;

abstract partial class PrivateDrive
{
    protected abstract Task DeleteFiles(CloudItem[] files, CancellationToken ct);

    // A separate listing avoids replacing the original scan snapshot when checking for stale selections.
    async Task<Dictionary<string, CloudItem>> Snapshot(string parent, CancellationToken ct)
    {
        var items = new Dictionary<string, CloudItem>(StringComparer.Ordinal);
        for (int page = 0; ; page++)
        {
            var (batch, more) = await ListPage(parent, page, items.Count, ct).ConfigureAwait(false);
            foreach (var entry in batch)
                if (entry.Parent != parent || !items.TryAdd(entry.Id, entry)) throw new InvalidDataException();
            if (!more) return items;
            if (batch.Length == 0) throw new InvalidDataException();
        }
    }

    internal async Task<List<Photo>> DeleteVerified(Photo[] selected, CancellationToken ct)
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(Lifetime, ct);
        ct = linked.Token;
        ct.ThrowIfCancellationRequested();
        List<Photo> confirmed = [];
        var targets = selected.DistinctBy(p => p.Blob).Select(p => (Photo: p, File: FileFor(p)))
            .Where(x => x.File.Parent != null && x.File.RemoteId != null && x.File.Size == x.Photo.Size &&
                x.File.Name == x.Photo.Name && Photo.Supported(x.Photo.Name) && x.File.Modified > 0 &&
                DateTimeOffset.FromUnixTimeMilliseconds(x.File.Modified).LocalDateTime == x.Photo.Date);
        foreach (var group in targets.GroupBy(x => x.File.Parent!))
        foreach (var batch in group.Chunk(50))
        {
            try
            {
                var before = await Snapshot(group.Key, ct).ConfigureAwait(false);
                var exact = batch.Where(x => before.TryGetValue(x.File.Id, out var live) && !live.Folder &&
                    live.RemoteId == x.File.RemoteId && live.Size == x.File.Size && live.Modified == x.File.Modified &&
                    live.Name == x.File.Name).ToArray();
                if (exact.Length == 0) continue;
                ct.ThrowIfCancellationRequested();
                // Submit once. An ambiguous response never triggers a second delete.
                await DeleteFiles(exact.Select(x => x.File).ToArray(), ct).ConfigureAwait(false);
                var after = await Snapshot(group.Key, ct).ConfigureAwait(false);
                var remaining = after.Values.Select(x => x.RemoteId).ToHashSet();
                foreach (var x in exact)
                {
                    if (after.ContainsKey(x.File.Id) || remaining.Contains(x.File.RemoteId)) continue;
                    confirmed.Add(x.Photo);
                    entries.TryRemove(x.File.Id, out _);
                }
            }
            catch (Exception) when (!ct.IsCancellationRequested) { break; }
        }
        return confirmed;
    }
}
