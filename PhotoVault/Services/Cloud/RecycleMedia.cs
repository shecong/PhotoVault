using Pandre.Core;
using System.Runtime.CompilerServices;

namespace PhotoVault;

sealed partial class PanDrive
{
    // A recycled file must not overwrite a newer entry with the same ID in the active gallery.
    readonly ConditionalWeakTable<Photo, PanFile> recycled = new();
    PanFile MediaFile(Photo p) => recycled.TryGetValue(p, out var f) ? f : entries[p.Blob!];

    internal sealed class BinReader(PanDrive drive, CancellationToken lifetime)
    {
        readonly Dictionary<string, Task<ILookup<string, PanFile>>> directories = new();

        async Task<ILookup<string, PanFile>> List(string folder)
        {
            var parent = await drive.ResolveDirectory(folder, lifetime).ConfigureAwait(false);
            return (await drive.client.ListAsync(parent, lifetime).ConfigureAwait(false)).ToLookup(f => f.Id);
        }

        public async Task Verify(Photo p, CancellationToken ct)
        {
            string path = p.Path.Contains('/') ? p.Path[..p.Path.LastIndexOf('/')] : "";
            Task<ILookup<string, PanFile>> task;
            lock (directories)
            {
                if (!directories.TryGetValue(path, out task!) || task.IsFaulted)
                    directories[path] = task = List(path);
            }
            var files = await task.WaitAsync(ct).ConfigureAwait(false);
            var live = files[p.Blob!].SingleOrDefault();
            if (live == null || !drive.MatchesRemote(p, live))
                throw new IOException("网盘文件已变更或无法访问。");
            drive.recycled.AddOrUpdate(p, live);
        }

        public async Task<byte[]> Thumbnail(Photo p, CancellationToken ct)
        {
            if (p.Thumb != null)
            {
                drive.recycled.GetValue(p, item => new PanFile(item.Blob!, "/" + item.Path, item.Name, item.Size,
                    false, item.Date == default ? null : new DateTimeOffset(item.Date), item.Thumb, drive.client.Provider));
                try { if (await drive.ThumbnailOnly(p, ct) is { } bytes) return bytes; }
                catch (Exception) when (!ct.IsCancellationRequested) { }
            }
            // A signed thumbnail URL may expire during retention. Share a fresh listing per directory.
            await Verify(p, ct);
            return await drive.ThumbnailOnly(p, ct) ?? throw new IOException("暂无缩略图");
        }

        public async Task<byte[]> Original(Photo p, CancellationToken ct)
        {
            await Verify(p, ct);
            return await drive.Read(p, false, ct);
        }
    }
}
