using Appearance = PhotoVault.Appearance;
using PhotoVault;
using System.Net.Http.Json;

static class AppearanceTests
{
    sealed class Mock : HttpMessageHandler
    {
        public int Calls;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Calls++;
            if (request.RequestUri?.AbsoluteUri != "https://api.github.com/repos/demo/photo/releases/latest" || request.Headers.Authorization != null)
                throw new Exception("Unexpected update source");
            return Task.FromResult(new HttpResponseMessage { Content = JsonContent.Create(new { tag_name = "v1.10.0", draft = false, prerelease = false }) });
        }
    }

    public static void Verify(MainWindow main, string folder)
    {
        var original = Appearance.ReadSystem;
        bool dark = false;
        Appearance.ReadSystem = () => dark;
        var releases = main.Releases;
        var mock = new Mock();
        using var client = new HttpClient(mock);
        try
        {
            using var dialog = new AboutDialog(releases);
            dialog.Show(main);
            Application.DoEvents();
            Program.Capture(dialog, "about");
            var selector = main.Controls.OfType<AntdUI.PageHeader>().Single().Controls.OfType<AntdUI.Select>().Single();
            selector.SelectedIndex = 2;
            Application.DoEvents();
            if (!Appearance.IsDark || dialog.BackColor != Ui.Surface || main.BackColor != Ui.Surface)
                throw new Exception("Live theme");
            Program.Capture(dialog, "about-dark");
            Program.Capture(main, "main-dark");
            using (var connection = new Connect(null, ""))
            {
                connection.Show(main); Application.DoEvents(); Program.Capture(connection, "connect-dark"); connection.Close();
            }
            var file = new Photo("假期/海边.jpg", 123, DateTime.Today, "test", Origin: 2);
            using (var purge = new PurgeDialog([new Recycled(Guid.NewGuid(), file, DateTimeOffset.Now.AddDays(3), true)]))
            {
                purge.Show(main); Application.DoEvents(); Program.Capture(purge, "purge-dark"); purge.Close();
            }
            dark = false; Appearance.SystemChanged();
            if (!Appearance.IsDark) throw new Exception("Override");
            Appearance.Initialize(folder);
            if (Appearance.Preference != AppearanceMode.Dark) throw new Exception("Persisted mode");
            selector.SelectedIndex = 1;
            if (Appearance.IsDark || main.BackColor != Color.White) throw new Exception("Light theme");
            selector.SelectedIndex = 0;
            dark = true; Appearance.SystemChanged();
            if (!Appearance.IsDark || dialog.BackColor != Ui.Surface) throw new Exception($"Windows dark {selector.SelectedIndex} {Appearance.Preference} {Appearance.IsDark} {dialog.BackColor} {Ui.Surface}");
            dark = false; Appearance.SystemChanged();
            if (Appearance.IsDark) throw new Exception("Windows light");
            dialog.Close();
            if (releases.Read() != "shecong/PhotoVault" || !releases.Automatic) throw new Exception("Default repository");
            releases.SetAutomatic(false);
            if (new GitHubReleases(folder).Automatic) throw new Exception("Automatic setting");
            releases.SetAutomatic(true);
            try { releases.Save("https://github.com.evil.example/test/repo"); throw new Exception("Bad source"); }
            catch (FormatException) { }
            releases.Save("https://github.com/demo/photo.git");
            var result = new GitHubReleases(folder).Latest(default, client).GetAwaiter().GetResult();
            if (result.Version != new Version(1,10,0) || result.Page != "https://github.com/demo/photo/releases/tag/v1.10.0") throw new Exception("Release");
            Console.WriteLine("PASS: AntdUI headers / light / dark / system change / persistence / default source / GitHub Releases fixture");
        }
        finally { Appearance.ReadSystem = original; File.Delete(Path.Combine(folder, "appearance.txt")); releases.Save(""); }
    }
}
