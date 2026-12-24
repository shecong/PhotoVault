using PhotoVault;
using System.Runtime.CompilerServices;

sealed class ScanTests(byte[] png) : Drive
{
    protected override string Root => "root";
    int calls, reads;
    readonly int ui = Environment.CurrentManagedThreadId;
    readonly TaskCompletionSource gate = new(TaskCreationOptions.RunContinuationsAsynchronously);
    public override Task<byte[]> Read(Photo photo, bool small, CancellationToken ct)
    {
        if (small) Interlocked.Increment(ref reads);
        return Task.FromResult(png);
    }
    protected override async IAsyncEnumerable<CloudItem> Children(string id, [EnumeratorCancellation] CancellationToken ct, bool listing = false)
    {
        if (Environment.CurrentManagedThreadId == ui) throw new Exception("UI thread scan");
        Interlocked.Increment(ref calls);
        if (id == Root)
        {
            yield return new("sub", "Travel", true, 0, 0, null);
            if (listing)
            {
                yield return new("video", "旅行录像", true, 0, 0, null);
                yield return new("both", "家庭相册", true, 0, 0, null);
                yield return new("none", "文档", true, 0, 0, null);
            }
            yield return new("skip", "other.png", false, png.Length, 0, null);
            yield break;
        }
        if (listing)
        {
            if (id == "sub" || id == "both") yield return new("p", "A.HEIC", false, 1, 0, null);
            if (id == "video" || id == "both") yield return new("v", "B.MOV", false, 1, 0, null);
            if (id == "none") yield return new("empty", "empty.mp4", true, 0, 0, null);
            yield break;
        }
        if (id == "sub")
        {
            yield return new("1", "first.png", false, png.Length, 0, null);
            await gate.Task.WaitAsync(ct);
            yield return new("2", "second.png", false, png.Length, 0, null);
            yield return new("deep", "nested", true, 0, 0, null);
        }
        else yield return new("3", "nested.png", false, png.Length, 0, null);
    }
    static void Until(Func<bool> done)
    {
        var timer = System.Diagnostics.Stopwatch.StartNew();
        while (!done())
        {
            Application.DoEvents(); Thread.Sleep(10);
            if (timer.Elapsed.TotalSeconds > 6) throw new Exception("scan condition timed out");
        }
    }
    public static void Verify(MainWindow main, byte[] png)
    {
        var drive = new ScanTests(png);
        main.Navigate(2); main.AttachDrive(drive); Application.DoEvents();
        if (drive.calls != 0 || main.PhotoCount != 0) throw new Exception("unexpected auto scan");
        using (var picker = new ScanPicker("测试网盘", drive))
        {
            picker.Show(main);
            var tree = picker.Controls.OfType<AntdUI.Tree>().Single();
            Until(() => tree.Items[0].Sub[0].Tag is ScanFolder);
            var nodes = tree.Items[0].Sub;
            Until(() => nodes[3].Text == "文档");
            if (!nodes[0].Text!.EndsWith("[照片]") || !nodes[1].Text!.EndsWith("[视频]") ||
                !nodes[2].Text!.Contains("[照片]  [视频]") || drive.reads != 0 || drive.calls != 5)
                throw new Exception("folder media markers");
            Program.Capture(picker, "folders");
            tree.Select(tree.Items[0].Sub[0]);
            if (picker.Selected.Id != "sub" || !picker.Recursive) throw new Exception("picker");
            picker.Close();
        }
        var sub = new ScanFolder("sub", "Travel/");
        var scan = main.ScanDriveAsync(sub, true);
        Until(() => main.PhotoCount == 1 && drive.reads > 0);
        if (scan.IsCompleted) throw new Exception("not progressive");
        main.Navigate(0);
        if (main.PhotoCount != 0) throw new Exception("source switch");
        main.Navigate(2); main.CancelScan();
        Until(() => scan.IsCompleted);
        scan.GetAwaiter().GetResult();
        if (main.PhotoCount != 1) throw new Exception("cancel lost photo");
        drive.gate.SetResult();
        var retry = main.ScanDriveAsync(sub, false);
        Until(() => retry.IsCompleted);
        if (main.PhotoCount != 2) throw new Exception("flat scan / dedup");
        var nested = main.ScanDriveAsync(sub, true);
        Until(() => nested.IsCompleted);
        if (main.PhotoCount != 3) throw new Exception("recursive scan");
        Console.WriteLine("PASS: manual selection / worker thread / early preview / source switch / cancel retains / retry dedup / nested folders");
    }
}
