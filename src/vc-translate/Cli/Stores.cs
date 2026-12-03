using System.Text.Json;

namespace VirtoCommerce.CatalogTranslation.Cli;

/// <summary>API keys by platform URL. The real one is the OS credential store.</summary>
public interface ISecretStore
{
    string? GetApiKey(Uri url);

    void SaveApiKey(Uri url, string apiKey);

    bool RemoveApiKey(Uri url);
}

/// <summary>Non-secret settings: the default platform URL saved by <c>login</c>.</summary>
public interface ISettingsStore
{
    Uri? DefaultUrl { get; set; }
}

/// <summary>
/// Windows Credential Manager, macOS Keychain or Linux libsecret, through Git Credential Manager's store
/// (Devlooped.CredentialManager). On Linux without a desktop keyring set <c>GCM_CREDENTIAL_STORE</c>, or use
/// <c>VC_API_KEY</c> instead.
/// </summary>
public sealed class OsSecretStore : ISecretStore
{
    private const string Account = "api_key";
    private readonly Lazy<GitCredentialManager.ICredentialStore> _store = new(() => GitCredentialManager.CredentialManager.Create("vc-translate"));

    public string? GetApiKey(Uri url) => Wrap(() => _store.Value.Get(Service(url), Account)?.Password);

    public void SaveApiKey(Uri url, string apiKey) => Wrap(() =>
    {
        _store.Value.AddOrUpdate(Service(url), Account, apiKey);
        return true;
    });

    public bool RemoveApiKey(Uri url) => Wrap(() => _store.Value.Remove(Service(url), Account));

    private static string Service(Uri url) => url.GetLeftPart(UriPartial.Path).TrimEnd('/');

    private static T Wrap<T>(Func<T> action)
    {
        try
        {
            return action();
        }
        catch (Exception ex) when (ex is not CliException and not OperationCanceledException)
        {
            throw new CliException(
                $"The OS credential store isn't available ({ex.Message}). Set VC_URL and VC_API_KEY instead, " +
                "or on Linux configure one with GCM_CREDENTIAL_STORE (see the README).", ex);
        }
    }
}

/// <summary><c>settings.json</c> in the user's application-data folder (<c>VC_TRANSLATE_HOME</c> overrides it).</summary>
public sealed class FileSettingsStore(string path) : ISettingsStore
{
    public static string DefaultPath(Func<string, string?> getEnv)
    {
        ArgumentNullException.ThrowIfNull(getEnv);
        string home = getEnv("VC_TRANSLATE_HOME") is { Length: > 0 } h
            ? h
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData, Environment.SpecialFolderOption.Create), "vc-translate");
        return Path.Combine(home, "settings.json");
    }

    public Uri? DefaultUrl
    {
        get
        {
            if (!File.Exists(path))
            {
                return null;
            }

            try
            {
                using JsonDocument doc = JsonDocument.Parse(File.ReadAllText(path));
                return doc.RootElement.TryGetProperty("url", out JsonElement u) && Uri.TryCreate(u.GetString(), UriKind.Absolute, out Uri? url) ? url : null;
            }
            catch (JsonException)
            {
                return null;
            }
        }

        set
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, JsonSerializer.Serialize(new { url = value?.ToString() }));
        }
    }
}
