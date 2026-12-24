using Pandre.Core;

namespace PhotoVault;

sealed partial class PanDrive
{
    // Baidu deletes by path. Check the live file identity immediately before submitting.
    // Quark deletes by ID. Re-resolve the directory because a cached item may have moved.
    async Task<PanFile?> ResolveDirectory(string path, CancellationToken ct)
    {
        if (path.Length == 0) return null;
        if (path.Split('/').Any(part => part is "" or "." or "..")) throw new InvalidDataException();
        if (client.Provider == PanProvider.Baidu)
            return new("", "/" + path, Path.GetFileName(path), 0, true, null, null, client.Provider);
        PanFile? parent = null;
        foreach (string part in path.Split('/'))
        {
            var items = await client.ListAsync(parent, ct).ConfigureAwait(false);
            parent = items.Single(f => f.IsDirectory && f.Name == part && f.Provider == client.Provider);
        }
        return parent;
    }

    bool MatchesRemote(Photo p, PanFile f) =>
        p.Origin == (client.Provider == PanProvider.Baidu ? 2 : 3) &&
        !f.IsDirectory && f.Provider == client.Provider && !string.IsNullOrWhiteSpace(f.Id) &&
        f.Id == p.Blob && f.Name == p.Name && f.Path == "/" + p.Path && f.Size == p.Size &&
        (f.ModifiedAt?.LocalDateTime ?? default) == p.Date;

    internal async Task<List<Photo>> DeleteVerified(Photo[] selected, CancellationToken ct)
    {
        List<Photo> confirmed = [];
        foreach (var group in selected.GroupBy(p => p.Path.Contains('/') ? p.Path[..p.Path.LastIndexOf('/')] : ""))
        {
            try
            {
                var parent = await ResolveDirectory(group.Key, ct).ConfigureAwait(false);
                foreach (var batch in group.Chunk(50))
                {
                    var before = (await client.ListAsync(parent, ct).ConfigureAwait(false)).ToLookup(f => f.Id);
                    var verified = new List<(Photo Item, PanFile File)>();
                    foreach (var p in batch)
                    {
                        if (string.IsNullOrEmpty(p.Blob) || !Photo.Supported(p.Name) || p.Path.Contains('\\') ||
                            (entries.TryGetValue(p.Blob, out var cached) && !MatchesRemote(p, cached))) continue;
                        var live = before[p.Blob].SingleOrDefault();
                        if (live != null && MatchesRemote(p, live)) verified.Add((p, live));
                    }
                    if (verified.Count == 0) continue;
                    ct.ThrowIfCancellationRequested();
                    // Never retry a destructive request after an ambiguous response.
                    try { await client.DeleteAsync(verified.Select(x => x.File).ToArray(), ct).ConfigureAwait(false); }
                    catch (Exception) when (!ct.IsCancellationRequested) { continue; }
                    var remaining = await client.ListAsync(parent, ct).ConfigureAwait(false);
                    foreach (var (item, file) in verified)
                        if (!remaining.Any(f => f.Id == file.Id || f.Path == file.Path)) confirmed.Add(item);
                }
            }
            catch (Exception) when (!ct.IsCancellationRequested) { /* Leave the affected directory unconfirmed. */ }
        }
        return confirmed;
    }

    public void Forget(IEnumerable<Photo> items)
    {
        foreach (var p in items)
        {
            entries.TryRemove(p.Blob!, out _);
            restored.TryRemove(p.Blob!, out _);
        }
    }
}
