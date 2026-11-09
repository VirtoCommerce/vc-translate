using System.Net;
using System.Text;

namespace VirtoCommerce.CatalogTranslation.Client.Tests;

/// <summary>Records requests and answers them from a function.</summary>
public sealed class StubHandler(Func<StubRequest, HttpResponseMessage> respond) : HttpMessageHandler
{
    private readonly object _sync = new();

    public List<StubRequest> Requests { get; } = [];

    public static HttpResponseMessage Json(string json, HttpStatusCode status = HttpStatusCode.OK)
    {
        // UTF-8 bytes without a charset, like the platform sends them
        ByteArrayContent content = new(Encoding.UTF8.GetBytes(json));
        content.Headers.TryAddWithoutValidation("Content-Type", "application/json");
        return new HttpResponseMessage(status) { Content = content };
    }

    public static HttpResponseMessage Status(HttpStatusCode status, string body = "") => new(status) { Content = new StringContent(body) };

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        string? body = request.Content is null ? null : Encoding.UTF8.GetString(await request.Content.ReadAsByteArrayAsync(cancellationToken));
        StubRequest r = new(
            request.Method,
            request.RequestUri!,
            body,
            request.Headers.TryGetValues("api_key", out IEnumerable<string>? keys) ? keys.Single() : null,
            request.Content?.Headers.ContentType?.ToString());
        lock (_sync)
        {
            Requests.Add(r);
        }

        return respond(r);
    }
}

public sealed record StubRequest(HttpMethod Method, Uri Uri, string? Body, string? ApiKey, string? ContentType)
{
    public string Path => Uri.AbsolutePath;
}
