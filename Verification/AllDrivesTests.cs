using PhotoVault;
using Pandre.Core;

static class AllDrivesTests
{
    sealed class Client(PanProvider provider) : IPanClient
    {
        public PanProvider Provider => provider;
        public bool IsAuthenticated => true;
        public void Attach(PanCredential credential) => throw new NotSupportedException();
        public void Detach() { }
        public string? ExportCookie() => null;
        public void Dispose() { }
        public Task<PanAccountInfo> GetAccountAsync(CancellationToken ct = default) => throw new NotSupportedException();
        public Task<IReadOnlyList<PanFile>> SearchAsync(string keyword, CancellationToken ct = default) => throw new NotSupportedException();

        public PanFile? Item = new("1", "/same.png", "same.png", 100, false, DateTimeOffset.UnixEpoch.AddDays(2), null, provider);
        public int Calls;
        public bool Reject;
        public Task<IReadOnlyList<PanFile>> ListAsync(PanFile? dir, CancellationToken ct = default)
            => Task.FromResult<IReadOnlyList<PanFile>>(Item == null ? [] : [Item]);
        public Task<IReadOnlyList<PanDownloadLink>> GetDownloadLinksAsync(IReadOnlyList<PanFile> files, CancellationToken ct = default)
            => throw new NotSupportedException();
        public Task DeleteAsync(IReadOnlyList<PanFile> files, CancellationToken ct = default)
        {
            Calls++;
            if (Reject || files.Single() != Item) throw new UnauthorizedAccessException();
            Item = null;
            return Task.CompletedTask;
        }
    }

    public static async Task Verify(string root)
    {
        string path = Path.Combine(root, "delete.db");
        var a = new Client(PanProvider.Baidu);
        var b = new Client(PanProvider.Quark) { Reject = true };
        try
        {
            using var first = new PanDrive(a) { Cache = new DriveCache(path + "A") };
            using var second = new PanDrive(b) { Cache = new DriveCache(path + "B") };
            var gallery = new GalleryViewModel { Source = GalleryViewModel.AllDrives };
            var vm = new DeletionViewModel(gallery, [null, null, first, second, null], path);
            var x = new Photo("same.png", 100, DateTimeOffset.UnixEpoch.AddDays(2).LocalDateTime, "1", Origin: 2);
            var y = x with { Origin = 3 };
            using (var index = new SearchIndex(path))
                foreach (var (p, drive) in new[] { (x, first), (y, second) })
                {
                    drive.Restore(p);
                    gallery.Append(p.Origin, p);
                    drive.Cache!.Update([p], []);
                    index.Put($"{p.Origin}/{drive.IndexScope}", p, new Features("test", new float[512]), true);
                }
            gallery.Apply("same");
            var now = DateTimeOffset.UtcNow;
            if (gallery.Results.Count != 2 || (await vm.Execute([x, y], true, default, now)) != (2, false)
                || a.Calls + b.Calls != 0 || gallery.Catalogs[4].Count != 0
                || first.Cache.Page(0).Items.Count != 0 || second.Cache.Page(0).Items.Count != 0)
                throw new Exception("Batch trash");
            using (var index = new SearchIndex(path))
                if (index.Find("2/" + first.IndexScope, x) != null || index.Find("3/" + second.IndexScope, y) != null)
                    throw new Exception("Index cleanup");
            vm = new DeletionViewModel(gallery, [null, null, first, second, null], path);
            var row = vm.Store(2).Read().Single();
            if (File.ReadAllBytes(Directory.GetFiles(root, "delete.db.2.*.trash").Single()).AsSpan().IndexOf("same.png"u8) >= 0)
                throw new Exception("Unprotected recycle record");
            if (row.Due != now.AddHours(72) || !row.Sync || new RecycleStore(path, 2, "other").Read().Count > 0)
                throw new Exception("Reopen or session isolation");
            var sync = new DriveSyncViewModel(gallery, 2, first, [], path);
            await sync.Sync([new(first.Top, false)], false, default, default);
            if (gallery.Catalogs[2].Count != 0 || !sync.Summary.StartsWith("刷新完成")) throw new Exception("Refresh during retention");
            await vm.Purge(2, row.Due.AddTicks(-1), default);
            if (a.Calls != 0 || await vm.Restore(2, [row.Id]) != 1 || first.Cache.Page(0).Items.Single() != x)
                throw new Exception("Undo");
            await vm.Purge(2, row.Due, default);
            if (a.Calls != 0 || vm.Store(2).Read().Count != 0) throw new Exception("Cancelled delete");
            await vm.Execute([gallery.Catalogs[2].Single()], false, default, now);
            await vm.Purge(2, row.Due, default);
            if (a.Calls != 0 || vm.Store(2).Read().Count != 0) throw new Exception("Local expiry");
            gallery.Append(2, x); first.Restore(x);
            await vm.Execute([x], true, default, now);
            await vm.Purge(2, row.Due, default);
            await vm.Purge(3, row.Due, default);
            await vm.Purge(3, row.Due.AddHours(1), default);
            if (a.Calls != 1 || b.Calls != 1 || vm.Store(2).Read().Count != 0 || !vm.Store(3).Read().Single().Unconfirmed)
                throw new Exception("Due / rejection / no retries");
            b.Reject = false;
            b.Item = b.Item! with { Id = "different" };
            if ((await second.DeleteVerified([y], default)).Count != 0 || b.Calls != 1) throw new Exception("Stale ID");
            vm.SaveDays(10);
            var other = new DeletionViewModel(gallery, [null, null, first, second, null], path);
            if (other.Days != 10 || vm.Store(3).Read().Single().Due != row.Due) throw new Exception("Retention migration");
            var pending = vm.Store(3).Read().Single();
            if (await vm.DeleteNow(3, [pending.Id], true, default) != 1 || b.Calls != 1) throw new Exception("Repeated delete");
            b.Item = b.Item with { Id = "1" };
            var video = y with { Path = "trip.mp4", Blob = "2" };
            gallery.Append(3, y); gallery.Append(3, video);
            second.Restore(y); second.Restore(video);
            await other.Execute([y, video], false, default, now);
            var batch = other.Store(3).Read();
            if (batch.Count != 2 || batch.Any(r => r.Due != now.AddDays(10)) ||
                RecycleDialog.Remaining(batch[0], now.AddDays(9).AddHours(23).AddMinutes(50)) != "10分钟")
                throw new Exception("Custom retention");
            if (await other.Restore(3, batch.Select(r => r.Id).ToHashSet()) != 2 || gallery.Catalogs[3].Count != 2)
                throw new Exception("Batch restore");
            await other.Execute(gallery.Catalogs[3].ToArray(), false, default, now);
            batch = other.Store(3).Read();
            if (await other.DeleteNow(3, [batch.Single(r => r.File.IsVideo).Id], false, default) != 1 || b.Calls != 1)
                throw new Exception("Record only");
            if (await other.DeleteNow(3, [batch.Single(r => !r.File.IsVideo).Id], true, default) != 1 ||
                b.Calls != 2 || other.Store(3).Read().Count != 0) throw new Exception("Immediate delete");
            Console.WriteLine("PASS: custom days / timer / batch restore / immediate delete / records only");
            Console.WriteLine("PASS: encrypted recycle bin / 72h / restart / refresh / undo / local expiry / cloud isolation / failure / stale ID");
        }
        finally { foreach (var file in Directory.GetFiles(root, "delete.db*")) File.Delete(file); }
    }
}
