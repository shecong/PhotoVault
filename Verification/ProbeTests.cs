using PhotoVault;

static class ProbeTests
{
    internal static void Verify(string parent, string image)
    {
        var directory = Directory.CreateDirectory(Path.Combine(parent, "probes")).FullName;
        var paths = new[] { "ok.png", "clip.avi", "bad.jpg", "broken.mp4", "empty.bmp", "in-use.png" }
            .Select(name => Path.Combine(directory, name)).ToArray();
        try
        {
            File.Copy(image, paths[0]);
            File.WriteAllBytes(paths[1], VideoTests.Clip(18));
            File.WriteAllText(paths[2], "This is not an image.");
            File.WriteAllBytes(paths[3], new byte[4096]);
            File.WriteAllBytes(paths[4], []);
            File.Copy(image, paths[5]);
            using var held = new FileStream(paths[5], FileMode.Open, FileAccess.Read, FileShare.None);
            using var main = new MainWindow(directory);
            main.Show();
            var options = main.Options with { HideUnreadable = true };
            SessionTests.Finish(main.ApplyLocalFilter(options));
            SessionTests.Finish(main.ScanDisks([directory]));
            var all = main.Results.ToArray();
            if (all.Length != paths.Length) throw new Exception("first paint blocked");
            long start = Environment.TickCount64;
            while ((main.UnreadableCount == 0 || !main.Checks.IsCompleted) && Environment.TickCount64 - start < 25000)
            {
                Application.DoEvents(); Thread.Sleep(15);
            }
            Console.WriteLine($"UI enabled {main.Enabled}, task {main.Checks.Status} job {main.Work.Current?.Caption}");
            foreach (var item in all) Console.WriteLine($"{item.Name}: {LocalMediaProbe.Get(item)}");
            if (main.UnreadableCount != 3 || main.Results.Count != 3 ||
                main.Results.Any(p => !new[] { paths[0], paths[1], paths[5] }.Contains(p.Path)) ||
                LocalMediaProbe.Get(all.Single(p => p.Path == paths[1])) != ProbeResult.Readable ||
                LocalMediaProbe.Get(all.Single(p => p.Path == paths[5])) != ProbeResult.Unknown)
                throw new Exception("probe results");
            main.SelectMedia(MediaKind.Video);
            if (main.Results.Count != 1) throw new Exception("video filter bypass");
            main.SelectMedia(MediaKind.None);
            SessionTests.Finish(main.ApplyLocalFilter(options with { HideUnreadable = false }));
            if (main.Results.Count != 6) throw new Exception("hidden files lost");
            SessionTests.Finish(main.ApplyLocalFilter(options));
            using (var dialog = new LocalFilterDialog(main))
            {
                dialog.Show(main); Application.DoEvents(); Program.Capture(dialog, "local-filter"); dialog.Close();
            }
            main.Close();
            Console.WriteLine("PASS: display before checks, valid media, failures, file locks, reversible filter");
        }
        finally
        {
            foreach (var path in paths) File.Delete(path);
            File.Delete(Path.Combine(directory, "general.json"));
            Directory.Delete(directory);
        }
    }
}
