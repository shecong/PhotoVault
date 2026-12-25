namespace PhotoVault;

sealed record VideoSource(Func<Stream, IProgress<long>, CancellationToken, Task> Download,
    PanDrive? Drive = null, Func<CancellationToken, Task>? Verify = null,
    Func<CancellationToken, Action<int>, Task<RangeVideoStream>>? OpenStream = null,
    Action<Stream>? OnCompleteFile = null);

// Snapshot the exact wall order, including ranked searches and interleaved providers.
sealed class VideoPlaylist
{
    readonly List<Photo> videos = [];
    public int Position { get; private set; }
    public int Count => videos.Count;
    public Photo Current => videos[Position];
    public bool HasPrevious => Position > 0;
    public bool HasNext => Position + 1 < Count;

    public VideoPlaylist(IReadOnlyList<Photo> wall, int selected)
    {
        if ((uint)selected >= wall.Count || !wall[selected].IsVideo)
            throw new ArgumentOutOfRangeException(nameof(selected));
        for (int i = 0; i < wall.Count; i++)
        {
            if (i == selected) Position = videos.Count;
            if (wall[i].IsVideo) videos.Add(wall[i]);
        }
    }

    public bool Move(int step)
    {
        if (step is not (-1 or 1) || (uint)(Position + step) >= Count) return false;
        Position += step;
        return true;
    }
}
