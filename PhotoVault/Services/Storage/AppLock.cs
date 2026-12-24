using System.Security.Cryptography;
using System.Text.Json;

namespace PhotoVault;

sealed class AppLock(string directory)
{
    sealed record State(byte[] Salt, byte[] Hash, string Hint, int Failures, DateTimeOffset Retry);
    static readonly byte[] purpose = "PhotoVault/AppLock/v1"u8.ToArray();
    readonly string path = Path.Combine(directory, "app-lock.dat");

    public bool Enabled
    {
        get
        {
            try { File.GetAttributes(path); return true; }
            catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException) { return false; }
            catch { return true; }
        }
    }

    State Read()
    {
        var bytes = ProtectedData.Unprotect(File.ReadAllBytes(path), purpose, DataProtectionScope.CurrentUser);
        return JsonSerializer.Deserialize<State>(bytes) ?? throw new InvalidDataException();
    }

    public string Hint => Read().Hint;
    static byte[] Derive(string pin, byte[] salt) =>
        Rfc2898DeriveBytes.Pbkdf2(pin, salt, 600000, HashAlgorithmName.SHA256, 32);

    void Write(State state)
    {
        Directory.CreateDirectory(directory);
        var data = ProtectedData.Protect(JsonSerializer.SerializeToUtf8Bytes(state), purpose, DataProtectionScope.CurrentUser);
        string temp = path + Guid.NewGuid().ToString("N") + ".tmp";
        try { File.WriteAllBytes(temp, data); File.Move(temp, path, true); }
        finally { File.Delete(temp); }
    }

    static bool Valid(string pin) => pin.Length == 4 && pin.All(char.IsAsciiDigit);

    public void Verify(string pin)
    {
        var data = Read();
        var wait = data.Retry - DateTimeOffset.UtcNow;
        if (wait > TimeSpan.Zero) throw new InvalidOperationException($"请在 {Math.Ceiling(wait.TotalSeconds)} 秒后重试。");
        if (!Valid(pin)) throw new InvalidOperationException("请输入四位数字。");
        if (!CryptographicOperations.FixedTimeEquals(Derive(pin, data.Salt), data.Hash))
        {
            int failures = data.Failures + 1;
            var seconds = failures < 5 ? 0 : Math.Min(300, 30 * (failures - 4));
            Write(data with { Failures = failures, Retry = DateTimeOffset.UtcNow.AddSeconds(seconds) });
            throw new InvalidOperationException(seconds > 0 ? $"密码错误，请在 {seconds} 秒后重试。" : "密码不正确，请重新输入。");
        }
        if (data.Failures != 0) Write(data with { Failures = 0, Retry = default });
    }

    public void Configure(string current, string pin, string repeat, string hint)
    {
        if (!Valid(pin)) throw new InvalidOperationException("新密码必须是四位数字。");
        if (pin != repeat) throw new InvalidOperationException("两次输入的新密码不一致。");
        if (hint.Contains(pin)) throw new InvalidOperationException("提示不能直接包含密码。");
        if (Enabled) Verify(current);
        var salt = RandomNumberGenerator.GetBytes(16);
        Write(new(salt, Derive(pin, salt), hint.Trim(), 0, default));
    }

    public void Disable(string current)
    {
        Verify(current);
        File.Delete(path);
    }
}
