using PhotoVault;

static class SettingsTests
{
    static void Wait(Func<bool> done)
    {
        var start = Environment.TickCount64;
        do
        {
            Application.DoEvents();
            Thread.Sleep(10);
            if (Environment.TickCount64 - start > 8000) throw new Exception("UI operation timeout");
        } while (!done());
    }

    public static void Verify(string parent)
    {
        var folder = Directory.CreateDirectory(Path.Combine(parent, "settings-test")).FullName;
        var pin = new AppLock(folder);
        pin.Configure("", "0123", "0123", "纪念日");
        if (!pin.Enabled || pin.Hint != "纪念日") throw new Exception("lock setup");
        var store = new DriveSessions(folder);
        var provider = Pandre.Core.PanProvider.Baidu;
        SessionTests.Finish(store.Save(new(provider, "test=only-fixture", null, DateTimeOffset.UtcNow)));
        using var main = new MainWindow(folder);
        main.Show();
        Application.DoEvents();
        if (!main.CloudLocked || main.IsConnected(2)) throw new Exception("startup leaked session");
        Program.Capture(main, "cloud-locked");
        using (var settings = new SettingsDialog(main, false))
        {
            settings.Show(main); Application.DoEvents(); Program.Capture(settings, "settings"); settings.Close();
        }
        using (var picker = new DiskPicker([@"C:\", @"D:\"]))
        {
            picker.Show(main); Application.DoEvents(); Program.Capture(picker, "disks"); picker.Close();
        }
        var sample = Path.Combine(folder, "clip.mp4");
        var image = Path.Combine(folder, "本地 照片,示例.jpg");
        File.WriteAllBytes(sample, []);
        File.WriteAllBytes(image, []);
        SessionTests.Finish(main.ScanDisks([folder, folder]));
        if (main.Results.Count != 2 || main.Results.Count(p => p.IsVideo) != 1) throw new Exception("local scan");
        foreach (var file in new[] { image, sample })
            if (MainWindow.LocateFile(file).Arguments != $"/select,\"{file}\"") throw new Exception("Explorer selection");
        foreach (int n in new[] { 1, 2, 3, 4 })
        {
            main.BeginInvoke(() => Application.OpenForms.OfType<UnlockDialog>().Single().Close());
            main.Navigate(n);
            if (!main.CloudLocked || main.IsConnected(2) || main.Results.Count != 2) throw new Exception("cancel lost local");
        }
        main.BeginInvoke(() =>
        {
            var gate = Application.OpenForms.OfType<UnlockDialog>().Single();
            Program.Capture(gate, "locked");
            var input = gate.Controls.OfType<AntdUI.Input>().Single();
            var button = gate.Controls.OfType<AntdUI.Button>().Single(x => x.Text == "解锁");
            input.Text = "1234";
            button.PerformClick();
            Wait(() => button.Enabled || gate.Verified);
            if (gate.Verified || main.IsConnected(2)) throw new Exception("PIN bypass");
            input.Text = "0123";
            button.PerformClick();
        });
        main.Navigate(2);
        SessionTests.Finish(main.Ready);
        Wait(() => main.IsConnected(2) && main.Results.Count == 0);
        main.Navigate(0);
        using (var dialog = new LocalFilterDialog(main))
        {
            dialog.Show(main); Application.DoEvents(); Program.Capture(dialog, "local-filter"); dialog.Close();
        }
        var calls = new List<string>();
        var files = main.Results.ToArray();
        File.AppendAllText(sample, "changed");
        if (LocalFiles.Recycle(files, default, calls.Add).Count != 1 || calls.Single() != image)
            throw new Exception("recycle changed files");
        using (var dialog = new GalleryDeleteDialog(files, null))
        {
            dialog.Show(main); Application.DoEvents();
            if (dialog.DeleteOriginal) throw new Exception("unsafe default");
            Program.Capture(dialog, "remove-local"); dialog.Close();
        }
        var gallery = new GalleryViewModel();
        gallery.Catalogs[0].AddRange(Enumerable.Range(0, 25000).Select(i => new Photo($"file-{i}.jpg", i, DateTime.Today)));
        var stale = gallery.FilterAsync("file-1", main.Work, default);
        var latest = gallery.FilterAsync("file-24999", main.Work, default);
        gallery.Append(0, new Photo("new-file-24999.jpg", 1, DateTime.Today));
        SessionTests.Finish(Task.WhenAll(stale, latest));
        if (stale.Result || !latest.Result || gallery.Results.Count != 2) throw new Exception("stale filter");
        main.ImportPaths([image]);
        main.Navigate(4);
        Wait(() => main.Work.Jobs.Count == 0);
        if (main.Results.Count != 0) throw new Exception("import changed current source");
        var a = main.Work.Start("全盘扫描");
        var b = main.Work.Start("百度网盘刷新");
        main.Work.Select(b);
        SessionTests.Finish(Task.Run(() => b.Report("新增 26 项")));
        var pickerButton = main.Controls.OfType<AntdUI.PageHeader>().Single().Controls.OfType<AntdUI.Button>().Single(c => c.AccessibleName == "任务进度，点击切换");
        Wait(() => pickerButton.Visible && pickerButton.Text!.Contains("26"));
        Program.Capture(main, "progress");
        pickerButton.PerformClick();
        Application.DoEvents();
        if (Application.OpenForms.Count > 1) Application.OpenForms.Cast<Form>().Last(f => f != main).Close();
        b.Dispose();
        Wait(() => pickerButton.Text!.Contains("全盘扫描"));
        a.Dispose();
        Wait(() => !pickerButton.Visible);
        main.Navigate(2);
        main.AttachDrive(new ScanTests([]));
        var running = main.ScanDriveAsync(new ScanFolder("sub", "Travel/"), true);
        Wait(() => main.PhotoCount == 1);
        main.Lock();
        SessionTests.Finish(running);
        Wait(() => main.Results.Count == 2);
        if (!main.CloudLocked || main.IsDisposed || main.IsConnected(2)) throw new Exception("cloud relock");
        var icon = Path.Combine(folder, "tiny.png");
        var ts = Path.Combine(folder, "part.TS");
        using (var picture = new Bitmap(128, 64)) picture.Save(icon, System.Drawing.Imaging.ImageFormat.Png);
        File.WriteAllBytes(ts, []);
        SessionTests.Finish(main.ScanDisks([folder]));
        if (main.PhotoCount != 4 || main.Results.Count != 2) throw new Exception("default local filter");
        SessionTests.Finish(main.ApplyLocalFilter(main.Options with { HideSmall = false }));
        if (main.Results.Count != 3 || !main.Results.Any(p => p.Path == icon)) throw new Exception("icon filter");
        SessionTests.Finish(main.ApplyLocalFilter(main.Options with { HideVideoTypes = false }));
        if (main.Results.Count != 4 || GeneralSettings.Read(folder).HideVideoTypes) throw new Exception("extension filter");
        File.Delete(ts); File.Delete(icon); File.Delete(Path.Combine(folder, "general.json"));
        main.Close();
        SessionTests.Finish(store.Forget(provider));
        pin.Configure("0123", "2345", "2345", "");
        pin.Disable("2345");
        if (pin.Enabled) throw new Exception("lock disable");
        try { MainWindow.LocateFile(image + ".missing"); throw new Exception("missing file"); }
        catch (FileNotFoundException) { }
        File.Delete(sample); File.Delete(image);
        Directory.Delete(folder);
        Console.WriteLine("PASS: local size/extensions, Explorer selection, lock/unlock/relock during scan, PIN change, disk scan dedup, safe recycle, progress switch and fallback");
    }
}
