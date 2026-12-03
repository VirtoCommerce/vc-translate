using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace VirtoCommerce.CatalogTranslation.Client;

/// <summary>A failed platform call. The message never contains the API key.</summary>
public sealed class VcApiException : Exception
{
    public VcApiException()
    {
    }

    public VcApiException(string message)
        : base(message)
    {
    }

    public VcApiException(string message, Exception innerException)
        : base(message, innerException)
    {
    }

    public VcApiException(HttpStatusCode statusCode, string message)
        : base(message)
    {
        StatusCode = statusCode;
    }

    public HttpStatusCode? StatusCode { get; }
}

public sealed class VcApiClientOptions
{
    public static VcApiClientOptions Default { get; } = new();

    /// <summary>Requests in flight at the same time (bounded parallelism).</summary>
    public int MaxConcurrency { get; init; } = 4;

    public TimeSpan Timeout { get; init; } = TimeSpan.FromSeconds(100);

    public RetryOptions Retry { get; init; } = RetryOptions.Default;

    public string UserAgent { get; init; } = "vc-translate";

    /// <summary>Receives one line per request and per retry (<c>--verbose</c>). Never sees the API key.</summary>
    public Action<string>? Log { get; init; }
}

/// <summary>
/// Thin JSON client for the Virto Commerce REST API: <c>api_key</c> header, retries (<see cref="RetryHandler"/>),
/// bounded parallelism, UTF-8 in and out (finding F9).
/// </summary>
public sealed class VcApiClient : IDisposable
{
    internal static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,

        // Send real UTF-8 (F9), not \uXXXX escapes; the body never ends up inside HTML
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    private readonly HttpClient _http;
    private readonly SemaphoreSlim _gate;
    private readonly Action<string>? _log;

    public VcApiClient(VcConnection connection, HttpMessageHandler? innerHandler = null, VcApiClientOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(connection);
        options ??= VcApiClientOptions.Default;
        if (options.MaxConcurrency < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(options), "MaxConcurrency must be at least 1.");
        }

        Connection = connection;
        _log = options.Log;
        _gate = new SemaphoreSlim(options.MaxConcurrency, options.MaxConcurrency);
#pragma warning disable CA2000 // owned and disposed by HttpClient
        RetryHandler retry = new(options.Retry) { InnerHandler = innerHandler ?? new SocketsHttpHandler(), Log = options.Log };
#pragma warning restore CA2000
        _http = new HttpClient(retry, disposeHandler: true)
        {
            BaseAddress = new Uri(connection.BaseUrl.AbsoluteUri.TrimEnd('/') + "/"),
            Timeout = options.Timeout,
        };
        _http.DefaultRequestHeaders.Add("api_key", connection.ApiKey);
        _http.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        _http.DefaultRequestHeaders.UserAgent.ParseAdd(options.UserAgent);
    }

    public VcConnection Connection { get; }

    public Task<T?> GetAsync<T>(string path, CancellationToken cancellationToken = default)
    {
        return SendAsync<T>(HttpMethod.Get, path, body: null, idempotent: true, allowNotFound: false, cancellationToken);
    }

    /// <summary>GET that returns default instead of throwing on 404.</summary>
    public Task<T?> GetOrDefaultAsync<T>(string path, CancellationToken cancellationToken = default)
    {
        return SendAsync<T>(HttpMethod.Get, path, body: null, idempotent: true, allowNotFound: true, cancellationToken);
    }

    /// <summary>POST used as a query (search, plenty, listentries): safe to retry.</summary>
    public Task<T?> QueryAsync<T>(string path, object body, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(body);
        return SendAsync<T>(HttpMethod.Post, path, body, idempotent: true, allowNotFound: false, cancellationToken);
    }

    /// <summary>A write (PATCH/POST/PUT): retried only on 429.</summary>
    public Task<T?> WriteAsync<T>(HttpMethod method, string path, object body, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(method);
        ArgumentNullException.ThrowIfNull(body);
        return SendAsync<T>(method, path, body, idempotent: false, allowNotFound: false, cancellationToken);
    }

    public void Dispose()
    {
        _http.Dispose();
        _gate.Dispose();
    }

    private async Task<T?> SendAsync<T>(HttpMethod method, string path, object? body, bool idempotent, bool allowNotFound, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        using HttpRequestMessage request = new(method, path.TrimStart('/'));
        if (body is not null)
        {
            byte[] bytes = JsonSerializer.SerializeToUtf8Bytes(body, body.GetType(), Json);
            request.Content = new ByteArrayContent(bytes);
            request.Content.Headers.ContentType = new MediaTypeHeaderValue("application/json") { CharSet = "utf-8" };
        }

        if (idempotent)
        {
            RetryHandler.MarkIdempotent(request);
        }

        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            HttpResponseMessage response;
            long started = System.Diagnostics.Stopwatch.GetTimestamp();
            try
            {
                response = await _http.SendAsync(request, cancellationToken).ConfigureAwait(false);
                _log?.Invoke($"{method} {path} -> {(int)response.StatusCode} ({System.Diagnostics.Stopwatch.GetElapsedTime(started).TotalMilliseconds:0} ms)");
            }
            catch (HttpRequestException ex)
            {
                _log?.Invoke($"{method} {path} -> failed: {Connection.Redact(ex.Message)}");
                throw new VcApiException($"{method} {path}: can't reach {Connection.BaseUrl} ({Connection.Redact(ex.Message)})", ex);
            }
            catch (TaskCanceledException ex) when (!cancellationToken.IsCancellationRequested)
            {
                throw new VcApiException($"{method} {path}: no answer from {Connection.BaseUrl} within {_http.Timeout.TotalSeconds:0} s", ex);
            }

            using (response)
            {
                if (allowNotFound && response.StatusCode == HttpStatusCode.NotFound)
                {
                    return default;
                }

                if (!response.IsSuccessStatusCode)
                {
                    throw await ErrorAsync(method, path, response, cancellationToken).ConfigureAwait(false);
                }

                // Always decode as UTF-8 (F9); System.Text.Json reads the raw bytes
                byte[] payload = await response.Content.ReadAsByteArrayAsync(cancellationToken).ConfigureAwait(false);
                return payload.Length == 0 ? default : JsonSerializer.Deserialize<T>(payload, Json);
            }
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task<VcApiException> ErrorAsync(HttpMethod method, string path, HttpResponseMessage response, CancellationToken cancellationToken)
    {
        int code = (int)response.StatusCode;
        string hint = response.StatusCode switch
        {
            HttpStatusCode.Unauthorized => " The API key was not accepted. Run 'vc-translate login' or check VC_API_KEY.",
            HttpStatusCode.Forbidden => " The API key's user lacks the permission for this call.",
            _ => string.Empty,
        };
        string detail = string.Empty;
        try
        {
            string text = Encoding.UTF8.GetString(await response.Content.ReadAsByteArrayAsync(cancellationToken).ConfigureAwait(false)).Trim();
            if (text.Length > 0)
            {
                detail = " " + Connection.Redact(text.Length > 500 ? text[..500] + "…" : text);
            }
        }
        catch (HttpRequestException)
        {
            // body is optional
        }

        return new VcApiException(response.StatusCode, $"{method} {path} failed: HTTP {code} {response.ReasonPhrase}.{hint}{detail}");
    }
}
