using System.ComponentModel;

namespace PhotoVault;

sealed class GalleryViewModel : INotifyPropertyChanged
{
    public const int AllDrives = 4;
    public event PropertyChangedEventHandler? PropertyChanged;
    public List<Photo>[] Catalogs { get; } = [[], [], [], [], []];
    public List<Photo> Results { get; private set; } = [];
    public int Source { get; set; }
    public string Query { get; private set; } = "";
    internal FolderScope? Folder { get; set; }
    public MediaKind Filter { get; set; }
    public Func<Photo, bool> LocalPredicate { get; set; } = _ => true;
    public Func<Photo, bool> CaptureFilter()
    {
        var local = Source == 0 ? LocalPredicate : null;
        var kind = Filter;
        var folder = Folder?.Source == Source ? Folder : null;
        return p => (folder == null || folder.Contains(p)) && (local == null || local(p)) && (kind == MediaKind.None || (kind == MediaKind.Video) == p.IsVideo);
    }
    public bool Included(Photo p) => (Folder?.Source != Source || Folder.Contains(p)) && (Source != 0 || LocalPredicate(p)) &&
        (Filter == MediaKind.None || (Filter == MediaKind.Video) == p.IsVideo);
    public bool Matches(Photo p) => Included(p) && p.Name.Contains(Query, StringComparison.OrdinalIgnoreCase);

    int version;
    public async Task<bool> FilterAsync(string query, WorkBoard board, CancellationToken ct)
    {
        int request = ++version;
        int n = Source;
        var include = CaptureFilter();
        Query = query.Trim();
        int total = n == AllDrives ? Catalogs[2].Count + Catalogs[3].Count : Catalogs[n].Count;
        if (total < 1500) { Apply(Query); return true; }
        Results = [];
        PropertyChanged?.Invoke(this, new(nameof(Results)));
        using var task = board.Start("筛选照片和视频");
        await Task.Delay(75, ct);
        if (request != version) return false;
        var a = Catalogs[n == AllDrives ? 2 : n].ToArray();
        var b = n == AllDrives ? Catalogs[3].ToArray() : [];
        var term = Query;
        var result = await Task.Run(() =>
        {
            var all = n == AllDrives ? a.Concat(b).OrderByDescending(p => p.Date).ToList() : null;
            var items = (all?.AsEnumerable() ?? a).Where(p =>
                include(p) &&
                p.Name.Contains(term, StringComparison.OrdinalIgnoreCase));
            return (all, filtered: n >= 2 ? items.ToList() : items.OrderByDescending(p => p.Date).ThenBy(p => p.Name).ToList());
        }, ct);
        if (request != version || ct.IsCancellationRequested) return false;
        if (result.all != null)
        {
            result.all.AddRange(Catalogs[2].Skip(a.Length));
            result.all.AddRange(Catalogs[3].Skip(b.Length));
            Catalogs[n] = result.all;
        }
        ApplyRanked(result.filtered, a.Length + b.Length);
        return true;
    }

    public void Apply(string query)
    {
        if (Source == AllDrives)
            Catalogs[AllDrives] = Catalogs[2].Concat(Catalogs[3]).OrderByDescending(p => p.Date).ToList();
        Query = query.Trim();
        var items = Catalogs[Source].Where(Matches);
        Results = Source >= 2 ? items.ToList() : items.OrderByDescending(p => p.Date).ThenBy(p => p.Name).ToList();
        PropertyChanged?.Invoke(this, new(nameof(Results)));
    }

    public void ApplyRanked(List<Photo> ranked, int initial)
    {
        // A probe can finish while a background query is ranking its snapshot.
        if (Source == 0) ranked.RemoveAll(p => !LocalPredicate(p));
        Results = ranked;
        Results.AddRange(Catalogs[Source].Skip(initial).Where(Matches));
        PropertyChanged?.Invoke(this, new(nameof(Results)));
    }

    public void Append(int source, Photo photo)
    {
        Catalogs[source].Add(photo);
        if (Source == AllDrives && source is 2 or 3) Catalogs[AllDrives].Add(photo);
        if ((Source == source || Source == AllDrives && source is 2 or 3) && Matches(photo)) Results.Add(photo);
    }

    public static List<Photo> Import(IEnumerable<string> paths, Action<string>? progress = null, CancellationToken ct = default)
    {
        var items = new List<Photo>();
        foreach (var path in paths.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            ct.ThrowIfCancellationRequested();
            var file = new FileInfo(path);
            if (!file.Exists) continue;
            items.Add(LocalMedia.Inspect(file));
            if (items.Count == 1 || items.Count % 64 == 0) progress?.Invoke($"已找到 {items.Count:N0} 项");
        }
        return items;
    }
}
