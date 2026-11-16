using System.Net;

namespace VirtoCommerce.CatalogTranslation.Client;

public sealed class RetryOptions
{
    public static RetryOptions Default { get; } = new();

    /// <summary>Total attempts, including the first one.</summary>
    public int MaxAttempts { get; init; } = 4;

    /// <summary>Back-off for attempt n (1-based retry) is <c>BaseDelay * 2^(n-1)</c> plus up to 25 % jitter.</summary>
    public TimeSpan BaseDelay { get; init; } = TimeSpan.FromSeconds(1);

    /// <summary>Upper bound for any single wait, including a server's <c>Retry-After</c>.</summary>
    public TimeSpan MaxDelay { get; init; } = TimeSpan.FromSeconds(60);

    /// <summary>Waits between attempts; replaced in tests.</summary>
    public Func<TimeSpan, CancellationToken, Task> Delay { get; init; } = Task.Delay;
}

/// <summary>
/// Retries transient failures with exponential back-off and honours <c>Retry-After</c>.
/// Requests marked idempotent (<see cref="MarkIdempotent"/>: all reads) retry on 408, 429, 5xx and network errors.
/// Other requests (writes) retry only on 429, where the server says it did nothing, so a JSON Patch
/// with <c>add /reviews/-</c> can never be applied twice.
/// </summary>
public sealed class RetryHandler(RetryOptions? options = null) : DelegatingHandler
{
    private static readonly HttpRequestOptionsKey<bool> IdempotentKey = new("vc-translate.idempotent");

    private readonly RetryOptions _options = options ?? RetryOptions.Default;

    /// <summary>Receives a line for each retry (<c>--verbose</c>).</summary>
    public Action<string>? Log { get; init; }

    public static void MarkIdempotent(HttpRequestMessage request)
    {
        ArgumentNullException.ThrowIfNull(request);
        request.Options.Set(IdempotentKey, true);
    }

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        bool idempotent = request.Options.TryGetValue(IdempotentKey, out bool v) && v;
        for (int attempt = 1; ; attempt++)
        {
            bool last = attempt >= _options.MaxAttempts;
            HttpResponseMessage response;
            try
            {
                response = await base.SendAsync(request, cancellationToken).ConfigureAwait(false);
            }
            catch (HttpRequestException ex) when (idempotent && !last)
            {
                TimeSpan backOff = BackOff(attempt);
                Log?.Invoke($"retry {attempt}/{_options.MaxAttempts - 1}: {request.Method} {request.RequestUri?.PathAndQuery} failed ({ex.Message}); waiting {backOff.TotalSeconds:0.0} s");
                await _options.Delay(backOff, cancellationToken).ConfigureAwait(false);
                continue;
            }

            if (last || !IsRetryable(response.StatusCode, idempotent))
            {
                return response;
            }

            TimeSpan wait = Min(RetryAfter(response) ?? BackOff(attempt), _options.MaxDelay);
            Log?.Invoke($"retry {attempt}/{_options.MaxAttempts - 1}: {request.Method} {request.RequestUri?.PathAndQuery} got {(int)response.StatusCode}; waiting {wait.TotalSeconds:0.0} s");
            response.Dispose();
            await _options.Delay(wait, cancellationToken).ConfigureAwait(false);
        }
    }

    internal static bool IsRetryable(HttpStatusCode status, bool idempotent)
    {
        return status == HttpStatusCode.TooManyRequests
            || (idempotent && status is HttpStatusCode.RequestTimeout or HttpStatusCode.InternalServerError
                or HttpStatusCode.BadGateway or HttpStatusCode.ServiceUnavailable or HttpStatusCode.GatewayTimeout);
    }

    private TimeSpan BackOff(int attempt)
    {
        double ms = _options.BaseDelay.TotalMilliseconds * Math.Pow(2, attempt - 1);
#pragma warning disable CA5394 // jitter, not security
        ms += ms * 0.25 * Random.Shared.NextDouble();
#pragma warning restore CA5394
        return Min(TimeSpan.FromMilliseconds(ms), _options.MaxDelay);
    }

    private static TimeSpan? RetryAfter(HttpResponseMessage response)
    {
        if (response.Headers.RetryAfter is not { } retryAfter)
        {
            return null;
        }

        if (retryAfter.Delta is { } delta)
        {
            return delta < TimeSpan.Zero ? TimeSpan.Zero : delta;
        }

        if (retryAfter.Date is { } date)
        {
            TimeSpan wait = date - DateTimeOffset.UtcNow;
            return wait < TimeSpan.Zero ? TimeSpan.Zero : wait;
        }

        return null;
    }

    private static TimeSpan Min(TimeSpan a, TimeSpan b) => a < b ? a : b;
}
