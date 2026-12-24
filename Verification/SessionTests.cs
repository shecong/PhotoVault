using Pandre.Core;
using PhotoVault;
using System.Text;

static class SessionTests
{
    sealed class Identity : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            if (request.Headers.Authorization?.Parameter != "fixture-only-persistent-key" || request.RequestUri!.AbsolutePath != "/user")
                throw new Exception("GitHub auth header");
            return Task.FromResult(new HttpResponseMessage { Content = new StringContent("{\"login\":\"u\"}") });
        }
    }

    internal static T Read<T>(Task<T> job) { Finish(job); return job.GetAwaiter().GetResult(); }

    internal static void Finish(Task job)
    {
        var limit = DateTime.UtcNow.AddSeconds(15);
        while (!job.IsCompleted && DateTime.UtcNow < limit) { Application.DoEvents(); Thread.Sleep(10); }
        if (!job.IsCompleted) throw new TimeoutException();
        job.GetAwaiter().GetResult();
    }

    public static void Verify(string directory)
    {
        const string fake = "fixture-only-persistent-key";
        var github = new GitHubSession(directory);
        using (var service = new Cloud(fake, new Fixture()))
            service.Remember(github, "u", new Library("u/photos", "main", true));
        var data = File.ReadAllBytes(Path.Combine(directory, "github.dat"));
        if (data.AsSpan().IndexOf(Encoding.UTF8.GetBytes(fake)) >= 0) throw new Exception("plaintext GitHub token");
        var restored = new GitHubSession(directory).Load(new Identity())!.Value;
        using (restored.Client)
        {
            if (restored.User != "u" || restored.Repository?.Name != "u/photos" ||
                restored.Client.User(default).GetAwaiter().GetResult() != "u") throw new Exception("GitHub restore");
        }
        using (var ui = new MainWindow(directory))
        {
            ui.Show(); Finish(ui.Ready);
            if (!ui.Controls.OfType<AntdUI.Panel>().SelectMany(p => p.Controls.OfType<AntdUI.Label>()).Any(l => l.Text == "u"))
                throw new Exception("GitHub UI restore");
            Finish(ui.Logout());
            if (github.Load() != null) throw new Exception("GitHub logout");
            ui.Close();
        }
        Console.WriteLine("PASS: GitHub DPAPI / restart / saved repository / mock authenticated request / logout");
        var a = new PanCredential(PanProvider.Baidu, "test=baidu-only-fixture", null, DateTimeOffset.UtcNow);
        var b = new PanCredential(PanProvider.Quark, "test=quark-only-fixture", null, DateTimeOffset.UtcNow);
        using (var first = new MainWindow(directory))
        {
            first.Show(); Finish(first.Ready);
            first.Navigate(2); Finish(first.AcceptLogin(a));
            first.Navigate(3); Finish(first.AcceptLogin(b));
            first.Close();
        }
        var store = new DriveSessions(directory);
        foreach (var item in new[] { a, b })
        {
            var payload = File.ReadAllBytes(Path.Combine(directory, item.Provider.ToString().ToLowerInvariant() + ".dat"));
            if (payload.AsSpan().IndexOf(Encoding.UTF8.GetBytes(item.Cookie)) >= 0 || Read(store.Load(item.Provider)) != item)
                throw new Exception("DPAPI roundtrip failed");
        }
        using (var next = new MainWindow(directory))
        {
            next.Show(); Finish(next.Ready);
            if (!next.IsConnected(2) || !next.IsConnected(3)) throw new Exception("restore failed");
            next.Navigate(2);
            if (next.PhotoCount != 0) throw new Exception("unexpected scan");
            Finish(next.DisconnectDrive());
            if (Read(store.Load(a.Provider)) != null || Read(store.Load(b.Provider)) != b) throw new Exception("disconnect isolation");
            next.Close();
        }
        using (var last = new MainWindow(directory))
        {
            last.Show(); Finish(last.Ready);
            if (last.IsConnected(2) || !last.IsConnected(3)) throw new Exception("unexpected session");
            Finish(last.ExpireDrive(3));
            if (last.IsConnected(3) || Read(store.Load(b.Provider)) != null) throw new Exception("expired session");
            last.Close();
        }
        using (var renewed = new MainWindow(directory))
        {
            renewed.Show(); Finish(renewed.Ready);
            if (!renewed.Expired(3) || renewed.Expired(2)) throw new Exception("expiry marker");
            renewed.Navigate(3);
            Application.DoEvents(); Program.Capture(renewed, "expired");
            Finish(renewed.AcceptLogin(b));
            if (renewed.Expired(3)) throw new Exception("renewal");
            Finish(renewed.DisconnectDrive());
            renewed.Close();
        }
        Console.WriteLine("PASS: Windows DPAPI / restart restore / independent disconnect / expiry (test data only)");
    }
}
