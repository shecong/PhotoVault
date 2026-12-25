using System.Collections.Concurrent;
using System.Numerics;

namespace PhotoVault;

sealed class MediaSearch(Lazy<Recognition> recognition, SemaphoreSlim inference)
{
    static float Dot(float[] left, float[] right)
    {
        var value = Vector<float>.Zero;
        for (int i = 0; i < left.Length; i += Vector<float>.Count)
            value += new Vector<float>(left, i) * new Vector<float>(right, i);
        return Vector.Sum(value);
    }

    public async Task<(List<Photo> All, int Similar)> Find(string indexPath, string scope, Photo[] items,
        string query, bool useClip, ConcurrentDictionary<Photo, Features> cache, CancellationToken ct, IReadOnlyDictionary<int, string>? scopes = null)
    {
        using var db = new SearchIndex(indexPath);
        var exact = new List<Photo>();
        var related = new List<(Photo Photo, float Score)>();
        var keyword = Recognition.Compact(query);
        float[]? vector = null;
        foreach (var p in items)
        {
            ct.ThrowIfCancellationRequested();
            if (p.Name.Contains(query, StringComparison.OrdinalIgnoreCase)) { exact.Add(p); continue; }
            if (!cache.TryGetValue(p, out var f))
            {
                f = db.Find(scopes == null ? scope : scopes[p.Origin], p);
                if (f == null) continue;
                if (cache.Count < 12000) cache[p] = f;
            }
            if (f.Text.Contains(keyword, StringComparison.OrdinalIgnoreCase)) { exact.Add(p); continue; }
            if (!useClip || !RuntimeAssets.ClipAvailable) continue;
            if (vector == null)
            {
                await inference.WaitAsync(ct);
                try { vector = recognition.Value.Query(query); }
                finally { inference.Release(); }
            }
            related.Add((p, Dot(vector, f.Vector)));
        }
        // Keep close neighbours only. Cosine scores are not probabilities.
        float floor = related.Count == 0 ? 1 : Math.Max(.26f, related.Max(x => x.Score) - .035f);
        var best = related.Where(x => x.Score >= floor).OrderByDescending(x => x.Score).Take(100).ToList();
        exact.AddRange(best.Select(x => x.Photo));
        return (All: exact, Similar: best.Count);
    }
}
