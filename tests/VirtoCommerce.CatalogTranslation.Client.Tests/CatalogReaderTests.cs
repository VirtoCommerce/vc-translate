using System.Net;
using System.Text.Json;

namespace VirtoCommerce.CatalogTranslation.Client.Tests;

public class CatalogReaderTests
{
    private static readonly VcConnection Connection = new(new Uri("https://admin.example.com"), "k");

    private const string TestCatalog = """
        {"id":"vcst6666-test","name":"VCST-6666 Translation Test","isVirtual":false,
         "defaultLanguage":{"languageCode":"en-US","isDefault":true,"priority":0},
         "languages":[{"languageCode":"en-US","isDefault":true,"priority":0},
                      {"languageCode":"fr-FR","isDefault":false,"priority":2},
                      {"languageCode":"de-DE","isDefault":false,"priority":1}]}
        """;

    private static string Category(string id, string code, string name, params (string Id, string Name)[] ancestors)
    {
        string[] outline = ["cat", .. ancestors.Select(a => a.Id), id];
        string[] path = ["Catalog", .. ancestors.Select(a => a.Name), name];
        return JsonSerializer.Serialize(new { id, code, name, type = "category", outline, path });
    }

    private static readonly string[] Categories =
    [
        Category("tools", "tools", "Tools"),
        Category("power", "power-tools", "Power tools", ("tools", "Tools")),
        Category("drills", "drills", "Drills", ("tools", "Tools"), ("power", "Power tools")),
        Category("garden", "garden", "Garden"),
        Category("garden-tools", "tools-2", "Tools", ("garden", "Garden")),
    ];

    private static string Page(IEnumerable<string> items, int total) => $"{{\"totalCount\":{total},\"results\":[{string.Join(",", items)}]}}";

    private static VcApiClient Client(StubHandler stub) => new(Connection, stub);

    [Fact]
    public async Task Catalogs_map_languages_by_priority()
    {
        StubHandler stub = new(_ => StubHandler.Json(Page([TestCatalog, """{"id":"v","name":"Virtual","isVirtual":true,"languages":[]}"""], 2)));
        using VcApiClient client = Client(stub);

        IReadOnlyList<CatalogInfo> catalogs = await new CatalogReader(client).GetCatalogsAsync();

        Assert.Equal(2, catalogs.Count);
        Assert.Equal("en-US", catalogs[0].Languages.Default);
        Assert.Equal(["de-DE", "fr-FR"], catalogs[0].Languages.Targets);
        Assert.True(catalogs[1].IsVirtual);
        Assert.Equal("en-US", catalogs[1].Languages.Default);
        Assert.Empty(catalogs[1].Languages.Targets);
        Assert.Equal("/api/catalog/catalogs/search", stub.Requests.Single().Path);
    }

    [Fact]
    public async Task Catalogs_are_paged()
    {
        StubHandler stub = new(r => StubHandler.Json(r.Body!.Contains("\"skip\":0", StringComparison.Ordinal)
            ? Page([TestCatalog, TestCatalog.Replace("vcst6666-test", "b", StringComparison.Ordinal)], 3)
            : Page([TestCatalog.Replace("vcst6666-test", "c", StringComparison.Ordinal)], 3)));
        using VcApiClient client = Client(stub);

        IReadOnlyList<CatalogInfo> catalogs = await new CatalogReader(client, pageSize: 2).GetCatalogsAsync();

        Assert.Equal(["vcst6666-test", "b", "c"], catalogs.Select(c => c.Id));
        Assert.Equal(2, stub.Requests.Count);
    }

    [Fact]
    public async Task Default_language_falls_back_to_the_flagged_language()
    {
        StubHandler stub = new(_ => StubHandler.Json(Page(["""{"id":"x","name":"X","languages":[{"languageCode":"fr-FR","priority":1},{"languageCode":"de-DE","isDefault":true,"priority":0}]}"""], 1)));
        using VcApiClient client = Client(stub);

        CatalogInfo c = (await new CatalogReader(client).GetCatalogsAsync()).Single();

        Assert.Equal("de-DE", c.Languages.Default);
        Assert.Equal(["fr-FR"], c.Languages.Targets);
    }

    [Fact]
    public async Task Resolve_catalog_by_id_then_by_name()
    {
        StubHandler stub = new(r => r.Method == HttpMethod.Get
            ? r.Path.EndsWith("/vcst6666-test", StringComparison.Ordinal) ? StubHandler.Json(TestCatalog) : StubHandler.Status(HttpStatusCode.NotFound)
            : StubHandler.Json(Page([TestCatalog], 1)));
        using VcApiClient client = Client(stub);
        CatalogReader reader = new(client);

        Assert.Equal("vcst6666-test", (await reader.ResolveCatalogAsync("vcst6666-test")).Id);
        Assert.Equal("vcst6666-test", (await reader.ResolveCatalogAsync(" vcst-6666 translation TEST ")).Id);
        ArgumentException missing = await Assert.ThrowsAsync<ArgumentException>(() => reader.ResolveCatalogAsync("nope"));
        Assert.Contains("vc-translate catalogs", missing.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Resolve_catalog_rejects_duplicate_names()
    {
        StubHandler stub = new(r => r.Method == HttpMethod.Get
            ? StubHandler.Status(HttpStatusCode.NotFound)
            : StubHandler.Json(Page([TestCatalog, TestCatalog.Replace("vcst6666-test", "copy", StringComparison.Ordinal)], 2)));
        using VcApiClient client = Client(stub);

        ArgumentException ex = await Assert.ThrowsAsync<ArgumentException>(() => new CatalogReader(client).ResolveCatalogAsync("VCST-6666 Translation Test"));

        Assert.Contains("vcst6666-test, copy", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Categories_come_from_listentries_and_form_a_tree()
    {
        StubHandler stub = new(r => StubHandler.Json(r.Body!.Contains("\"skip\":0", StringComparison.Ordinal)
            ? Page(Categories[..3], 5)
            : Page(Categories[3..], 5)));
        using VcApiClient client = Client(stub);

        CategoryTree tree = await new CatalogReader(client, pageSize: 3).GetCategoriesAsync("cat");

        Assert.Equal(5, tree.Count);
        Assert.Equal(2, stub.Requests.Count);
        Assert.Equal("/api/catalog/listentries", stub.Requests[0].Path);
        Assert.Contains("\"objectType\":\"Category\"", stub.Requests[0].Body, StringComparison.Ordinal);
        Assert.Contains("\"searchInChildren\":true", stub.Requests[0].Body, StringComparison.Ordinal);
        Assert.Equal(["Garden", "Garden/Tools", "Tools", "Tools/Power tools", "Tools/Power tools/Drills"], tree.DepthFirst().Select(n => n.Path));
        Assert.Equal([0, 1, 0, 1, 2], tree.DepthFirst().Select(n => n.Level));
        Assert.Equal("power", tree.Resolve("drills").ParentId);
    }

    [Fact]
    public async Task Duplicate_entries_across_pages_are_ignored()
    {
        StubHandler stub = new(_ => StubHandler.Json(Page(Categories[..1], 2)));
        using VcApiClient client = Client(stub);

        CategoryTree tree = await new CatalogReader(client, pageSize: 1).GetCategoriesAsync("cat");

        Assert.Equal(1, tree.Count);
    }

    [Fact]
    public void Requires_a_client()
    {
        Assert.Throws<ArgumentNullException>(() => new CatalogReader(null!));
    }
}
