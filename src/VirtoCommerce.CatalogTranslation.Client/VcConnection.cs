namespace VirtoCommerce.CatalogTranslation.Client;

/// <summary>Platform URL plus API key. <see cref="ToString"/> never shows the key.</summary>
public sealed class VcConnection
{
    public VcConnection(Uri baseUrl, string apiKey)
    {
        ArgumentNullException.ThrowIfNull(baseUrl);
        ArgumentException.ThrowIfNullOrWhiteSpace(apiKey);
        if (!baseUrl.IsAbsoluteUri || (baseUrl.Scheme != Uri.UriSchemeHttp && baseUrl.Scheme != Uri.UriSchemeHttps))
        {
            throw new ArgumentException($"'{baseUrl}' isn't an http(s) URL.", nameof(baseUrl));
        }

        BaseUrl = NormalizeUrl(baseUrl);
        ApiKey = apiKey.Trim();
    }

    /// <summary>Scheme, host, port and path without query or trailing slash, e.g. <c>https://admin.example.com</c>.</summary>
    public Uri BaseUrl { get; }

    public string ApiKey { get; }

    /// <summary>True for plain http to anything but a local host: the API key would travel unencrypted.</summary>
    public bool IsInsecure => BaseUrl.Scheme == Uri.UriSchemeHttp && !BaseUrl.IsLoopback;

    public static Uri NormalizeUrl(Uri url)
    {
        ArgumentNullException.ThrowIfNull(url);
        string text = url.GetLeftPart(UriPartial.Path).TrimEnd('/');
        return new Uri(text, UriKind.Absolute);
    }

    /// <summary>Replaces every occurrence of the API key in <paramref name="text"/> with <c>***</c>.</summary>
    public string Redact(string? text)
    {
        return string.IsNullOrEmpty(text) ? text ?? string.Empty : text.Replace(ApiKey, "***", StringComparison.Ordinal);
    }

    public override string ToString() => $"{BaseUrl} (API key ***)";
}
