using Pandre.Core;

namespace PhotoVault;

// Local only. The Windows store uses DPAPI CurrentUser and atomic file replacement.
sealed class DriveSessions(string directory)
{
    CredentialStore Store => new(directory);

    public async Task<PanCredential?> Load(PanProvider provider)
    {
        if (!Directory.Exists(directory)) return null;
        var login = await Store.LoadAsync(provider).ConfigureAwait(false);
        return login?.Provider == provider && !string.IsNullOrWhiteSpace(login.Cookie) ? login : null;
    }

    public Task Save(PanCredential login) => Store.SaveAsync(login);

    public async Task Forget(PanProvider provider)
    {
        if (Directory.Exists(directory)) await Store.ClearAsync(provider).ConfigureAwait(false);
    }
}
