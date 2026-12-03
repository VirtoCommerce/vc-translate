using System.Net;

namespace VirtoCommerce.CatalogTranslation.Client.Tests;

public class VcApiClientTests
{
    private const string Key = "secret-key-123";

    private static readonly VcConnection Connection = new(new Uri("https://admin.example.com/"), Key);

    private static VcApiClientOptions NoWait(int attempts = 4, int concurrency = 4) => new()
    {
        MaxConcurrency = concurrency,
        Retry = new RetryOptions { MaxAttempts = attempts, Delay = static (_, _) => Task.CompletedTask },
    };

    private sealed class Item
    {
        public string? Name { get; set; }
    }

    [Fact]
    public async Task Sends_api_key_and_utf8_json_and_decodes_utf8()
    {
        StubHandler stub = new(_ => StubHandler.Json("{\"name\":\"Bürstenloser Motor ßé\"}"));
        using VcApiClient client = new(Connection, stub, NoWait());

        Item? item = await client.QueryAsync<Item>("/api/x", new { text = "Grüße" });

        Assert.Equal("Bürstenloser Motor ßé", item!.Name);
        StubRequest r = Assert.Single(stub.Requests);
        Assert.Equal(Key, r.ApiKey);
        Assert.Equal("application/json; charset=utf-8", r.ContentType);
        Assert.Equal("{\"text\":\"Grüße\"}", r.Body);
        Assert.Equal("https://admin.example.com/api/x", r.Uri.ToString());
    }

    [Fact]
    public async Task Keeps_a_base_path()
    {
        StubHandler stub = new(_ => StubHandler.Json("{}"));
        using VcApiClient client = new(new VcConnection(new Uri("https://example.com/platform/"), Key), stub, NoWait());

        await client.GetAsync<Item>("api/x");

        Assert.Equal("/platform/api/x", stub.Requests.Single().Path);
    }

    [Fact]
    public async Task Not_found_is_null_only_for_GetOrDefault()
    {
        StubHandler stub = new(_ => StubHandler.Status(HttpStatusCode.NotFound));
        using VcApiClient client = new(Connection, stub, NoWait());

        Assert.Null(await client.GetOrDefaultAsync<Item>("api/x"));
        VcApiException ex = await Assert.ThrowsAsync<VcApiException>(() => client.GetAsync<Item>("api/x"));
        Assert.Equal(HttpStatusCode.NotFound, ex.StatusCode);
    }

    [Fact]
    public async Task Empty_body_is_null()
    {
        StubHandler stub = new(_ => StubHandler.Json(string.Empty));
        using VcApiClient client = new(Connection, stub, NoWait());

        Assert.Null(await client.GetAsync<Item>("api/x"));
    }

    [Fact]
    public async Task Unauthorized_has_a_hint_and_never_the_key()
    {
        StubHandler stub = new(_ => StubHandler.Status(HttpStatusCode.Unauthorized, $"bad key {Key}"));
        using VcApiClient client = new(Connection, stub, NoWait());

        VcApiException ex = await Assert.ThrowsAsync<VcApiException>(() => client.GetAsync<Item>("api/x"));

        Assert.Contains("HTTP 401", ex.Message, StringComparison.Ordinal);
        Assert.Contains("vc-translate login", ex.Message, StringComparison.Ordinal);
        Assert.Contains("bad key ***", ex.Message, StringComparison.Ordinal);
        Assert.DoesNotContain(Key, ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Forbidden_and_long_bodies()
    {
        StubHandler stub = new(_ => StubHandler.Status(HttpStatusCode.Forbidden, new string('x', 600)));
        using VcApiClient client = new(Connection, stub, NoWait());

        VcApiException ex = await Assert.ThrowsAsync<VcApiException>(() => client.WriteAsync<Item>(HttpMethod.Patch, "api/x", new { }));

        Assert.Contains("lacks the permission", ex.Message, StringComparison.Ordinal);
        Assert.EndsWith("…", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Network_error_becomes_VcApiException()
    {
        StubHandler stub = new(_ => throw new HttpRequestException($"refused {Key}"));
        using VcApiClient client = new(Connection, stub, NoWait());

        VcApiException ex = await Assert.ThrowsAsync<VcApiException>(() => client.GetAsync<Item>("api/x"));

        Assert.Contains("can't reach https://admin.example.com/", ex.Message, StringComparison.Ordinal);
        Assert.DoesNotContain(Key, ex.Message, StringComparison.Ordinal);
        Assert.Equal(4, stub.Requests.Count);
    }

    [Fact]
    public async Task Timeout_becomes_VcApiException()
    {
        StubHandler stub = new(_ => throw new TaskCanceledException("timeout"));
        using VcApiClient client = new(Connection, stub, new VcApiClientOptions { Timeout = TimeSpan.FromSeconds(5), Retry = NoWait().Retry });

        VcApiException ex = await Assert.ThrowsAsync<VcApiException>(() => client.GetAsync<Item>("api/x"));

        Assert.Contains("no answer", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Concurrency_is_bounded()
    {
        int inFlight = 0;
        int max = 0;
        StubHandler stub = new(_ =>
        {
            int now = Interlocked.Increment(ref inFlight);
            InterlockedMax(ref max, now);
            Thread.Sleep(20);
            Interlocked.Decrement(ref inFlight);
            return StubHandler.Json("{}");
        });
        using VcApiClient client = new(Connection, stub, NoWait(concurrency: 2));

        await Task.WhenAll(Enumerable.Range(0, 12).Select(_ => Task.Run(() => client.GetAsync<Item>("api/x"))));

        Assert.Equal(12, stub.Requests.Count);
        Assert.True(max <= 2, $"max in flight {max}");
    }

    [Fact]
    public void Options_and_arguments_are_validated()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new VcApiClient(Connection, new StubHandler(_ => StubHandler.Json("{}")), new VcApiClientOptions { MaxConcurrency = 0 }));
        using VcApiClient client = new(Connection, new StubHandler(_ => StubHandler.Json("{}")));
        Assert.Same(Connection, client.Connection);
    }

    private static void InterlockedMax(ref int target, int value)
    {
        int current;
        while ((current = Volatile.Read(ref target)) < value && Interlocked.CompareExchange(ref target, value, current) != current)
        {
        }
    }
}
