using VirtoCommerce.CatalogTranslation.Client;

namespace VirtoCommerce.CatalogTranslation.Cli;

/// <summary>
/// Where to connect and with which key.
/// URL: <c>--url</c>, then <c>VC_URL</c>, then the URL saved by <c>login</c>.
/// Key: <c>VC_API_KEY</c>, then the OS credential store entry for that URL.
/// </summary>
public static class ConnectionResolver
{
    public const string UrlVariable = "VC_URL";
    public const string KeyVariable = "VC_API_KEY";

    public static Uri ResolveUrl(string? urlOption, CliEnvironment env)
    {
        ArgumentNullException.ThrowIfNull(env);
        string? text = !string.IsNullOrWhiteSpace(urlOption) ? urlOption : env.GetEnvironmentVariable(UrlVariable);
        if (!string.IsNullOrWhiteSpace(text))
        {
            return ParseUrl(text);
        }

        return env.Settings.DefaultUrl is { } saved
            ? VcConnection.NormalizeUrl(saved)
            : throw new CliException($"No platform URL. Run 'vc-translate login --url <url>', pass --url, or set {UrlVariable}.");
    }

    public static VcConnection Resolve(string? urlOption, CliEnvironment env)
    {
        Uri url = ResolveUrl(urlOption, env);
        string? key = env.GetEnvironmentVariable(KeyVariable);
        if (string.IsNullOrWhiteSpace(key))
        {
            key = env.Secrets.GetApiKey(url);
        }

        return string.IsNullOrWhiteSpace(key)
            ? throw new CliException($"No API key for {url}. Run 'vc-translate login --url {url}' or set {KeyVariable}.")
            : new VcConnection(url, key);
    }

    public static Uri ParseUrl(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        string s = text.Trim();
        if (!s.Contains("://", StringComparison.Ordinal))
        {
            s = "https://" + s;
        }

        return Uri.TryCreate(s, UriKind.Absolute, out Uri? url) && (url.Scheme == Uri.UriSchemeHttps || url.Scheme == Uri.UriSchemeHttp)
            ? VcConnection.NormalizeUrl(url)
            : throw new CliException($"'{text}' isn't a valid platform URL.");
    }
}
