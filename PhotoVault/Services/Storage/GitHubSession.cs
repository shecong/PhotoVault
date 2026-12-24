using System.Security.Cryptography;
using System.Text.Json;

namespace PhotoVault;

sealed class GitHubSession(string directory)
{
    sealed class Login
    {
        public required string Token { get; init; }
        public required string User { get; init; }
        public Library? Repository { get; init; }
    }

    readonly string path = Path.Combine(directory, "github.dat");
    static readonly byte[] Purpose = "PhotoVault/GitHub/v1"u8.ToArray();

    public void Save(string token, string account, Library? repository)
    {
        var bytes = JsonSerializer.SerializeToUtf8Bytes(new Login { Token = token, User = account, Repository = repository });
        try
        {
            var data = ProtectedData.Protect(bytes, Purpose, DataProtectionScope.CurrentUser);
            Directory.CreateDirectory(directory);
            string temp = path + Guid.NewGuid().ToString("N") + ".tmp";
            try { File.WriteAllBytes(temp, data); File.Move(temp, path, true); }
            finally { File.Delete(temp); }
        }
        finally { CryptographicOperations.ZeroMemory(bytes); }
    }

    public (Cloud Client, string User, Library? Repository)? Load(HttpMessageHandler? handler = null)
    {
        if (!File.Exists(path)) return null;
        var bytes = ProtectedData.Unprotect(File.ReadAllBytes(path), Purpose, DataProtectionScope.CurrentUser);
        try
        {
            var saved = JsonSerializer.Deserialize<Login>(bytes)!;
            if (string.IsNullOrWhiteSpace(saved.User) || string.IsNullOrWhiteSpace(saved.Token)) throw new InvalidDataException();
            return (new Cloud(saved.Token, handler), saved.User, saved.Repository);
        }
        finally { CryptographicOperations.ZeroMemory(bytes); }
    }

    public void Forget() => File.Delete(path);
}
