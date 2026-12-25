using PhotoVault;
using System.Net.Http.Json;
using System.Runtime.InteropServices;

static class DeviceTests
{
    // Request one live challenge, never authorize it, display it, or modify the user clipboard.
    public static void Live()
    {
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(40));
        bool gotCode = false;
        var operation = new GitHubDeviceLogin().Login(code =>
        {
            gotCode = code.Length == 9;
            cts.Cancel();
            return Task.CompletedTask;
        }, cts.Token);
        try { SessionTests.Finish(operation); }
        catch (OperationCanceledException) when (gotCode)
        {
            Console.WriteLine("PASS GitHub accepted the embedded client ID and issued a valid Device Flow challenge (not authorized)");
            return;
        }
        throw new Exception("unexpected GitHub challenge result");
    }

    sealed class LoginHandler : HttpMessageHandler
    {
        public int Polls, Refreshes;
        public bool Deny, BadUrl;
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage req, CancellationToken ct)
        {
            var form = await req.Content!.ReadAsStringAsync(ct);
            if (req.RequestUri!.Host != "github.com" || req.Method != HttpMethod.Post ||
                !form.Contains("client_id=" + GitHubDeviceLogin.ClientId) || form.Contains("secret") ||
                req.Headers.Authorization != null) throw new Exception("OAuth request");
            static HttpResponseMessage Reply(object obj) => new() { Content = JsonContent.Create(obj) };
            if (req.RequestUri.AbsolutePath == "/login/device/code" && form.Contains("scope=repo"))
                return Reply(new { user_code = "TEST-CODE", device_code = "internal", expires_in = 900, interval = 5,
                    verification_uri = BadUrl ? "https://example.net/" : GitHubDeviceLogin.VerificationUrl });
            if (req.RequestUri.AbsolutePath != "/login/oauth/access_token") throw new Exception("OAuth destination");
            if (form.Contains("grant_type=refresh_token") && form.Contains("refresh_token=first-refresh"))
            {
                Interlocked.Increment(ref Refreshes);
                await Task.Delay(100, ct);
                return Reply(new { access_token = "second-access", expires_in = 28800, refresh_token = "second-refresh" });
            }
            if (!form.Contains("device_code=internal") || form.Contains("TEST-CODE")) throw new Exception("OAuth poll");
            if (Deny) return Reply(new {error = "access_denied"});
            return ++Polls switch
            {
                1 => Reply(new { error = "authorization_pending" }),
                2 => Reply(new { error = "slow_down", interval = 12 }),
                _ => Reply(new { access_token = "first-access", expires_in = 28800, refresh_token = "first-refresh" })
            };
        }
    }

    sealed class UserApi : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage req, CancellationToken ct)
        {
            if (req.RequestUri!.Host != "api.github.com" || req.Headers.Authorization?.Parameter != "second-access")
                throw new Exception("wrong account token");
            return Task.FromResult(new HttpResponseMessage { Content = JsonContent.Create(new { login = "test" }) });
        }
    }

    public static void Verify(string directory)
    {
        if (string.IsNullOrWhiteSpace(GitHubDeviceLogin.ClientId)) throw new Exception("missing built-in client");
        var clipboard = GitHubDevicePrompt.ClipboardData("TEST-CODE");
        if (clipboard.GetText() != "TEST-CODE" || !clipboard.GetDataPresent("ExcludeClipboardContentFromMonitorProcessing"))
            throw new Exception("clipboard payload");
        var handler = new LoginHandler();
        using var transport = new HttpClient(handler);
        var delays = new List<int>();
        using var window = new Connect(null, "");
        var login = new GitHubDeviceLogin(transport, (wait, ct) =>
        {
            if (delays.Count == 0) Program.Capture(window, "github-device");
            delays.Add((int)wait.TotalSeconds);
            return Task.CompletedTask;
        });
        window.Show(); Application.DoEvents();
        var panel = window.Controls.OfType<AntdUI.Panel>().Single();
        panel.Controls.OfType<AntdUI.Button>().Single(x => x.Text == "我的仓库").PerformClick();
        Application.DoEvents();
        if (!panel.Controls.OfType<AntdUI.Button>().Single(x => x.Text == "使用 GitHub 登录").Visible ||
            panel.Controls.OfType<AntdUI.Input>().Any(x => x.PlaceholderText?.Contains("Client ID") == true))
            throw new Exception("device button or client id");
        int copies = 0, visits = 0;
        using var prompt = new GitHubDevicePrompt(login, code =>
        {
            if (code != "TEST-CODE") throw new Exception("clipboard");
            if (++copies == 1) throw new ExternalException();
        }, url =>
        {
            if (url == "https://github.com/login/device" && copies == 2) visits++;
        }) { Location = panel.Location };
        window.Controls.Add(prompt); prompt.BringToFront();
        panel.Visible = false;
        window.Controls.OfType<AntdUI.Label>().Single().Visible = false;
        var auth = SessionTests.Read(prompt.Start(default));
        if (auth?.Token != "first-access" || auth.RefreshToken != "first-refresh" ||
            copies != 2 || visits != 1 || !delays.SequenceEqual(new[] {5,5,12})) throw new Exception("device login");
        prompt.Dispose();
        var waiting = new GitHubDeviceLogin(transport, (_, ct) => Task.Delay(Timeout.Infinite, ct));
        using var retry = new GitHubDevicePrompt(waiting, _ => throw new ExternalException(), _ => { }) { Location = panel.Location };
        window.Controls.Add(retry); retry.BringToFront();
        var pending = retry.Start(default);
        SessionTests.Finish(Task.Delay(320));
        if (!retry.Controls.OfType<AntdUI.Label>().Any(x => x.Text?.Contains("手动输入") == true))
            throw new Exception("clipboard fallback");
        retry.Controls.OfType<AntdUI.Button>().Single(x => x.Text == "取消登录").PerformClick();
        if (SessionTests.Read(pending) != null) throw new Exception("cancel");
        retry.Dispose();
        window.Close();

        handler.Deny = true;
        try { SessionTests.Finish(login.Login(_ => Task.CompletedTask, default)); throw new Exception("denial missing"); }
        catch (InvalidOperationException e) when (e.Message.Contains("取消")) { }
        handler.BadUrl = true;
        try { SessionTests.Finish(login.Login(_ => throw new Exception("unsafe URL"), default)); throw new Exception("URL accepted"); }
        catch (InvalidOperationException e) when (e.Message.Contains("GitHub")) { }

        var store = new GitHubSession(directory);
        var expired = new GitHubCredential(auth.Token, auth.RefreshToken, DateTimeOffset.UtcNow.AddSeconds(-5));
        var repo = new Library("test/albums", "main", true);
        try
        {
            store.Save(expired, "test", repo);
            using (var client = store.LoadAccount(new UserApi(), login)!.Value.Client)
            {
                var jobs = Enumerable.Range(0, 10).Select(_ => client.User(default)).ToArray();
                SessionTests.Finish(Task.WhenAll(jobs));
                if (handler.Refreshes != 1) throw new Exception("duplicate refresh");
            }
            var saved = store.LoadAccount(new UserApi(), login)!.Value;
            using (saved.Client)
                if (saved.Repository != repo || SessionTests.Read(saved.Client.User(default)) != "test" ||
                    handler.Refreshes != 1) throw new Exception("refresh not persisted");
            store.Save(expired, "test", repo);
            using (var client = store.LoadAccount(new UserApi(), login)!.Value.Client)
            {
                var work = client.User(default);
                store.Forget();
                SessionTests.Finish(work);
                if (store.Exists) throw new Exception("logout undone by token rotation");
            }
        }
        finally { store.Forget(); }
        Console.WriteLine("PASS device code, copy/retry, browser, cancel, deny, poll backoff, concurrent refresh, DPAPI restart, logout race");
    }
}
