using System.Net;
using System.Net.Http.Headers;

namespace VirtoCommerce.CatalogTranslation.Client.Tests;

public class RetryHandlerTests
{
    private static readonly VcConnection Connection = new(new Uri("https://admin.example.com"), "k");

    private static (VcApiClient Client, StubHandler Stub, List<TimeSpan> Waits) Create(Func<int, HttpResponseMessage> respond, int attempts = 4, TimeSpan? maxDelay = null)
    {
        List<TimeSpan> waits = [];
        int n = 0;
        StubHandler stub = new(_ => respond(++n));
        VcApiClient client = new(Connection, stub, new VcApiClientOptions
        {
            Retry = new RetryOptions
            {
                MaxAttempts = attempts,
                BaseDelay = TimeSpan.FromSeconds(1),
                MaxDelay = maxDelay ?? TimeSpan.FromSeconds(60),
                Delay = (t, _) =>
                {
                    waits.Add(t);
                    return Task.CompletedTask;
                },
            },
        });
        return (client, stub, waits);
    }

    [Theory]
    [InlineData(HttpStatusCode.RequestTimeout)]
    [InlineData(HttpStatusCode.TooManyRequests)]
    [InlineData(HttpStatusCode.InternalServerError)]
    [InlineData(HttpStatusCode.BadGateway)]
    [InlineData(HttpStatusCode.ServiceUnavailable)]
    [InlineData(HttpStatusCode.GatewayTimeout)]
    public async Task Reads_retry_transient_errors_with_exponential_back_off(HttpStatusCode status)
    {
        (VcApiClient client, StubHandler stub, List<TimeSpan> waits) = Create(n => n < 3 ? StubHandler.Status(status) : StubHandler.Json("{}"));
        using (client)
        {
            await client.QueryAsync<object>("api/x", new { });
        }

        Assert.Equal(3, stub.Requests.Count);
        Assert.Equal(2, waits.Count);
        Assert.InRange(waits[0].TotalMilliseconds, 1000, 1250);
        Assert.InRange(waits[1].TotalMilliseconds, 2000, 2500);
        Assert.All(stub.Requests, r => Assert.Equal("{}", r.Body));
    }

    [Theory]
    [InlineData(HttpStatusCode.BadRequest)]
    [InlineData(HttpStatusCode.Unauthorized)]
    [InlineData(HttpStatusCode.NotFound)]
    [InlineData(HttpStatusCode.NotImplemented)]
    public async Task Reads_do_not_retry_permanent_errors(HttpStatusCode status)
    {
        (VcApiClient client, StubHandler stub, List<TimeSpan> waits) = Create(_ => StubHandler.Status(status));
        using (client)
        {
            await Assert.ThrowsAsync<VcApiException>(() => client.GetAsync<object>("api/x"));
        }

        Assert.Single(stub.Requests);
        Assert.Empty(waits);
    }

    [Fact]
    public async Task Writes_do_not_retry_server_errors()
    {
        (VcApiClient client, StubHandler stub, _) = Create(_ => StubHandler.Status(HttpStatusCode.InternalServerError));
        using (client)
        {
            await Assert.ThrowsAsync<VcApiException>(() => client.WriteAsync<object>(HttpMethod.Patch, "api/x", new { }));
        }

        Assert.Single(stub.Requests);
    }

    [Fact]
    public async Task Writes_do_not_retry_network_errors()
    {
        (VcApiClient client, StubHandler stub, _) = Create(_ => throw new HttpRequestException("reset"));
        using (client)
        {
            await Assert.ThrowsAsync<VcApiException>(() => client.WriteAsync<object>(HttpMethod.Patch, "api/x", new { }));
        }

        Assert.Single(stub.Requests);
    }

    [Fact]
    public async Task Writes_retry_429_and_honour_Retry_After_seconds()
    {
        (VcApiClient client, StubHandler stub, List<TimeSpan> waits) = Create(n =>
        {
            if (n > 1)
            {
                return StubHandler.Json("{}");
            }

            HttpResponseMessage r = StubHandler.Status(HttpStatusCode.TooManyRequests);
            r.Headers.RetryAfter = new RetryConditionHeaderValue(TimeSpan.FromSeconds(7));
            return r;
        });
        using (client)
        {
            await client.WriteAsync<object>(HttpMethod.Patch, "api/x", new { });
        }

        Assert.Equal(2, stub.Requests.Count);
        Assert.Equal([TimeSpan.FromSeconds(7)], waits);
    }

    [Fact]
    public async Task Retry_After_date_is_honoured_and_capped()
    {
        (VcApiClient client, _, List<TimeSpan> waits) = Create(
            n =>
            {
                HttpResponseMessage r = n == 1 ? StubHandler.Status(HttpStatusCode.ServiceUnavailable) : n == 2 ? StubHandler.Status(HttpStatusCode.ServiceUnavailable) : StubHandler.Json("{}");
                if (n == 1)
                {
                    r.Headers.RetryAfter = new RetryConditionHeaderValue(DateTimeOffset.UtcNow.AddHours(1));
                }
                else if (n == 2)
                {
                    r.Headers.RetryAfter = new RetryConditionHeaderValue(DateTimeOffset.UtcNow.AddHours(-1));
                }

                return r;
            },
            maxDelay: TimeSpan.FromSeconds(30));
        using (client)
        {
            await client.GetAsync<object>("api/x");
        }

        Assert.Equal([TimeSpan.FromSeconds(30), TimeSpan.Zero], waits);
    }

    [Fact]
    public async Task Gives_up_after_max_attempts()
    {
        (VcApiClient client, StubHandler stub, List<TimeSpan> waits) = Create(_ => StubHandler.Status(HttpStatusCode.ServiceUnavailable), attempts: 3);
        using (client)
        {
            VcApiException ex = await Assert.ThrowsAsync<VcApiException>(() => client.GetAsync<object>("api/x"));
            Assert.Equal(HttpStatusCode.ServiceUnavailable, ex.StatusCode);
        }

        Assert.Equal(3, stub.Requests.Count);
        Assert.Equal(2, waits.Count);
    }

    [Fact]
    public async Task Back_off_is_capped()
    {
        (VcApiClient client, _, List<TimeSpan> waits) = Create(_ => StubHandler.Status(HttpStatusCode.BadGateway), attempts: 6, maxDelay: TimeSpan.FromSeconds(3));
        using (client)
        {
            await Assert.ThrowsAsync<VcApiException>(() => client.GetAsync<object>("api/x"));
        }

        Assert.All(waits, w => Assert.True(w <= TimeSpan.FromSeconds(3)));
        Assert.Equal(TimeSpan.FromSeconds(3), waits[^1]);
    }

    [Fact]
    public void Retryable_table()
    {
        Assert.True(RetryHandler.IsRetryable(HttpStatusCode.TooManyRequests, idempotent: false));
        Assert.False(RetryHandler.IsRetryable(HttpStatusCode.ServiceUnavailable, idempotent: false));
        Assert.True(RetryHandler.IsRetryable(HttpStatusCode.ServiceUnavailable, idempotent: true));
        Assert.False(RetryHandler.IsRetryable(HttpStatusCode.OK, idempotent: true));
        Assert.Throws<ArgumentNullException>(() => RetryHandler.MarkIdempotent(null!));
    }

    [Fact]
    public async Task Log_gets_a_line_per_request_and_retry_without_the_key()
    {
        List<string> lines = [];
        int n = 0;
        using VcApiClient client = new(new VcConnection(new Uri("https://admin.example.com"), "secret-key-42"), new StubHandler(_ => ++n == 1 ? StubHandler.Status(HttpStatusCode.ServiceUnavailable) : StubHandler.Json("{}")), new VcApiClientOptions
        {
            Log = l =>
            {
                lock (lines)
                {
                    lines.Add(l);
                }
            },
            Retry = new RetryOptions { Delay = static (_, _) => Task.CompletedTask },
        });

        await client.GetAsync<object>("api/catalog/catalogs/search?x=1");

        Assert.Equal(2, lines.Count);
        Assert.StartsWith("retry 1/3: GET /api/catalog/catalogs/search?x=1 got 503; waiting ", lines[0], StringComparison.Ordinal);
        Assert.Matches(@"^GET api/catalog/catalogs/search\?x=1 -> 200 \(\d+ ms\)$", lines[1]);
        Assert.DoesNotContain(lines, l => l.Contains("secret-key-42", StringComparison.Ordinal));
    }
}
