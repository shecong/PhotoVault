namespace PhotoVault;

// Prefixes always end at a directory boundary, so e.g. "trip/" cannot match "trip-old/".
internal sealed record FolderScope(int Source, int Origin, string Prefix)
{
    internal bool Contains(Photo file) =>
        (Source != GalleryViewModel.AllDrives || file.Origin == Origin) &&
        FolderIndex.PathOf(file, Source).StartsWith(Prefix, Source == 0 ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);
}

internal sealed class FolderIndex(int sourceId)
{
    internal sealed class Node(string name, FolderScope? scope, StringComparer comparer)
    {
        internal string Name { get; } = name;
        internal FolderScope? Scope { get; } = scope;
        internal int Count { get; set; }
        internal Dictionary<string, Node> Children { get; } = new(comparer);
        internal Node Child(string name, FolderScope scope)
        {
            if (!Children.TryGetValue(name, out var child))
                Children.Add(name, child = new Node(name, scope, comparer));
            return child;
        }
    }

    readonly Dictionary<FolderScope, Node> lookup = [];
    internal Node Root { get; } = new("所有目录", null, sourceId == 0 ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
    internal bool Exists(FolderScope scope) => lookup.ContainsKey(scope);
    internal static string PathOf(Photo file, int source) =>
        source == 0 ? file.Path.Replace('\\', '/').TrimStart('/') : file.Path.TrimStart('/');

    internal static FolderIndex Build(IEnumerable<Photo> files, int source, CancellationToken ct)
    {
        var index = new FolderIndex(source);
        foreach (var file in files)
        {
            ct.ThrowIfCancellationRequested();
            var node = index.Root;
            node.Count++;
            int origin = source == GalleryViewModel.AllDrives ? file.Origin : source;
            if (source == GalleryViewModel.AllDrives)
            {
                node = node.Child(origin == 2 ? "百度网盘" : "夸克网盘", new(source, origin, ""));
                node.Count++;
                index.lookup.TryAdd(node.Scope!, node);
            }
            var path = PathOf(file, source);
            int begin = 0;
            int end;
            while ((end = path.IndexOf('/', begin)) >= 0)
            {
                var name = path[begin..end];
                begin = end + 1;
                if (name.Length == 0) continue;
                // PhotoVault stores each original under a content hash. Keep the date as the leaf.
                if (source == 1 && name.Length == 64 && path.StartsWith("photovault/originals/", StringComparison.Ordinal)
                    && name.All(Uri.IsHexDigit)) break;
                node = node.Child(name, new(source, origin, path[..begin]));
                node.Count++;
                index.lookup.TryAdd(node.Scope!, node);
            }
        }
        return index;
    }
}
