using System.Security.Cryptography;
using System.Text.Json;

namespace PhotoVault;

sealed class GitHubSession(string directory)
{
    sealed class Login
    {
        public required string Token { get; init; }
        public string? RefreshToken { get; init; }
        public DateTimeOffset? ExpiresAt { get; init; }
        public required string User { get; init; }
        public Library? Repository { get; init; }
    }

    readonly object gate = new();
    readonly string path = Path.Combine(directory, "github.dat");
    readonly string publicPath = Path.Combine(directory, "github-public.dat");
    internal bool HasAccount => File.Exists(path);
    internal bool Exists => File.Exists(publicPath) || File.Exists(path);
    static readonly byte[] PublicPurpose = "PhotoVault/GitHub/public/v1"u8.ToArray();
    static readonly byte[] Purpose = "PhotoVault/GitHub/v1"u8.ToArray();

    void Write(string target, byte[] data)
    {
        Directory.CreateDirectory(directory);
        string temp = target + Guid.NewGuid().ToString("N") + ".tmp";
        try { File.WriteAllBytes(temp, data); File.Move(temp, target, true); }
        finally { File.Delete(temp); }
    }

    public void SavePublic(Library repository)
    {
        if (repository.Private || Cloud.RepositoryName(repository.Name) != repository.Name)
            throw new InvalidDataException("无效的公开仓库。");
        Write(publicPath, ProtectedData.Protect(JsonSerializer.SerializeToUtf8Bytes(repository), PublicPurpose, DataProtectionScope.CurrentUser));
    }

    public void Save(string token, string account, Library? repository) => Save(new GitHubCredential(token), account, repository);

    internal void Save(GitHubCredential auth, string account, Library? repository)
    {
        lock (gate)
        {
            SaveAccount(auth, account, repository);
            ForgetPublic();
        }
    }

    internal void Rotate(GitHubCredential previous, GitHubCredential next)
    {
        lock (gate)
        {
            // A late refresh may never recreate a logged-out session or replace a newer account.
            var saved = ReadAccount();
            if (saved?.Token != previous.Token || saved.RefreshToken != previous.RefreshToken) return;
            SaveAccount(next, saved.User, saved.Repository);
        }
    }

    void SaveAccount(GitHubCredential auth, string account, Library? repository)
    {
        var bytes = JsonSerializer.SerializeToUtf8Bytes(new Login
        {
            Token = auth.Token, RefreshToken = auth.RefreshToken, ExpiresAt = auth.ExpiresAt,
            User = account, Repository = repository
        });
        try
        {
            var data = ProtectedData.Protect(bytes, Purpose, DataProtectionScope.CurrentUser);
            Write(path, data);
        }
        finally { CryptographicOperations.ZeroMemory(bytes); }
    }

    public (Cloud Client, string User, Library? Repository)? Load(HttpMessageHandler? handler = null)
    {
        if (!File.Exists(publicPath)) return LoadAccount(handler);
        var bytes = ProtectedData.Unprotect(File.ReadAllBytes(publicPath), PublicPurpose, DataProtectionScope.CurrentUser);
        var repo = JsonSerializer.Deserialize<Library>(bytes);
        if (repo == null || repo.Private || Cloud.RepositoryName(repo.Name) != repo.Name)
            throw new InvalidDataException("公开仓库记录无效。");
        return (Cloud.Public(handler), "", repo);
    }

    internal (Cloud Client, string User, Library? Repository)? LoadAccount(HttpMessageHandler? handler = null, GitHubDeviceLogin? device = null)
    {
        lock (gate)
        {
            if (ReadAccount() is not { } saved) return null;
            var auth = new GitHubCredential(saved.Token, saved.RefreshToken, saved.ExpiresAt);
            return (new Cloud(auth, handler, this, device), saved.User, saved.Repository);
        }
    }

    Login? ReadAccount()
    {
        if (!File.Exists(path)) return null;
        var bytes = ProtectedData.Unprotect(File.ReadAllBytes(path), Purpose, DataProtectionScope.CurrentUser);
        try
        {
            var saved = JsonSerializer.Deserialize<Login>(bytes)!;
            if (string.IsNullOrWhiteSpace(saved.User) || string.IsNullOrWhiteSpace(saved.Token)) throw new InvalidDataException();
            return saved;
        }
        finally { CryptographicOperations.ZeroMemory(bytes); }
    }

    public void ForgetPublic() => File.Delete(publicPath);
    public void Forget() { lock (gate) { ForgetPublic(); File.Delete(path); } }
}
