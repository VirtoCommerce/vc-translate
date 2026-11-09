using System.Net;

namespace VirtoCommerce.CatalogTranslation.Client.Tests;

public class PermissionProbeTests
{
    private static async Task<UserAccess> Probe(string json)
    {
        using VcApiClient client = new(new VcConnection(new Uri("https://admin.example.com"), "k"), new StubHandler(_ => StubHandler.Json(json)));
        return await PermissionProbe.GetAccessAsync(client);
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("{\"userName\":\"\"}")]
    [InlineData("")]
    public async Task No_user_name_means_the_key_was_not_accepted(string json)
    {
        VcApiException ex = await Assert.ThrowsAsync<VcApiException>(() => Probe(json));

        Assert.Equal(HttpStatusCode.Unauthorized, ex.StatusCode);
        Assert.Contains("not accepted", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Administrator_may_do_everything()
    {
        UserAccess a = await Probe("{\"userName\":\"admin\",\"isAdministrator\":true,\"permissions\":[]}");

        Assert.True(a.CanRead);
        Assert.True(a.CanUpdate);
        Assert.Equal("admin (administrator)", a.Describe());
    }

    [Fact]
    public async Task Permissions_as_strings_or_objects()
    {
        UserAccess reader = await Probe("{\"userName\":\"translator\",\"permissions\":[\"catalog:access\",\"Catalog:Read\"]}");
        UserAccess writer = await Probe("{\"userName\":\"w\",\"permissions\":[{\"name\":\"catalog:read\"},{\"name\":\"catalog:update\"},{\"id\":1},42]}");

        Assert.True(reader.CanRead);
        Assert.False(reader.CanUpdate);
        Assert.Equal("translator", reader.Describe());
        Assert.True(writer.CanUpdate);
        Assert.Equal(2, writer.Permissions.Count);
    }

    [Fact]
    public async Task Requires_a_client()
    {
        await Assert.ThrowsAsync<ArgumentNullException>(() => PermissionProbe.GetAccessAsync(null!));
    }
}

public class VcConnectionTests
{
    [Theory]
    [InlineData("https://admin.example.com/", "https://admin.example.com/")]
    [InlineData("https://admin.example.com/platform/?x=1#y", "https://admin.example.com/platform")]
    [InlineData("http://localhost:10646", "http://localhost:10646/")]
    public void Normalizes_the_url(string url, string expected)
    {
        Assert.Equal(expected, new VcConnection(new Uri(url), " key ").BaseUrl.ToString());
    }

    [Fact]
    public void Never_shows_the_key()
    {
        VcConnection c = new(new Uri("https://a.example.com"), "s3cret");

        Assert.Equal("s3cret", c.ApiKey);
        Assert.DoesNotContain("s3cret", c.ToString(), StringComparison.Ordinal);
        Assert.Equal("key=*** and *** again", c.Redact("key=s3cret and s3cret again"));
        Assert.Equal(string.Empty, c.Redact(null));
    }

    [Theory]
    [InlineData("http://admin.example.com", true)]
    [InlineData("https://admin.example.com", false)]
    [InlineData("http://localhost:10646", false)]
    [InlineData("http://127.0.0.1", false)]
    public void Plain_http_to_a_remote_host_is_insecure(string url, bool insecure)
    {
        Assert.Equal(insecure, new VcConnection(new Uri(url), "k").IsInsecure);
    }

    [Fact]
    public void Rejects_bad_input()
    {
        Assert.Throws<ArgumentException>(() => new VcConnection(new Uri("ftp://x.example.com"), "k"));
        Assert.Throws<ArgumentException>(() => new VcConnection(new Uri("/relative", UriKind.Relative), "k"));
        Assert.ThrowsAny<ArgumentException>(() => new VcConnection(new Uri("https://x.example.com"), " "));
        Assert.Throws<ArgumentNullException>(() => new VcConnection(null!, "k"));
    }
}
