namespace PhotoVault;

sealed partial class Cloud
{
    readonly object authGate = new();
    readonly GitHubDeviceLogin deviceLogin = new();
    volatile GitHubCredential? credential;
    GitHubSession? sessionStore;
    Task<GitHubCredential>? rotation;

    internal Cloud(GitHubCredential login, HttpMessageHandler? handler = null,
        GitHubSession? store = null, GitHubDeviceLogin? device = null) : this(handler)
    {
        credential = login;
        sessionStore = store;
        if (device != null) deviceLogin = device;
    }

    internal void Remember(GitHubSession store, string user, Library? repo)
    {
        lock (authGate)
        {
            if (credential == null) store.SavePublic(repo ?? throw new InvalidOperationException());
            else
            {
                store.Save(credential, user, repo);
                sessionStore = store;
            }
        }
    }

    async Task Authorize(HttpRequestMessage req, CancellationToken ct)
    {
        var login = credential;
        if (login == null) return;
        if (req.RequestUri == null || req.RequestUri.IsAbsoluteUri || req.RequestUri.OriginalString.StartsWith('/'))
            throw new InvalidOperationException("GitHub 凭据仅用于官方 API。");
        if (login.RefreshDue)
        {
            // Share one refresh across concurrent thumbnail, repository and upload requests.
            Task<GitHubCredential>? pending = null;
            lock (authGate)
            {
                login = credential!;
                if (login.RefreshDue)
                {
                    if (rotation == null || rotation.IsCompleted) rotation = Rotate(login);
                    pending = rotation;
                }
            }
            if (pending != null) login = await pending.WaitAsync(ct).ConfigureAwait(false);
        }
        req.Headers.Authorization = new("Bearer", login.Token);
    }

    async Task<GitHubCredential> Rotate(GitHubCredential previous)
    {
        var next = await deviceLogin.Refresh(previous.RefreshToken!).ConfigureAwait(false);
        lock (authGate)
        {
            credential = next;
            sessionStore?.Rotate(previous, next);
        }
        return next;
    }
}
