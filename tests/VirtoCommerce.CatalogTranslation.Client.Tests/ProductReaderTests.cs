using System.Text.Json;

using VirtoCommerce.CatalogTranslation.Core;

using static VirtoCommerce.CatalogTranslation.Client.Tests.ProductFixtures;

namespace VirtoCommerce.CatalogTranslation.Client.Tests;

public class ProductReaderTests
{
    private static readonly CatalogLanguages Languages = new("en-US", ["de-DE"]);

    private static readonly CategoryTree Tree = new(
    [
        new CategoryNode("tools", "tools", "Tools", null, ["Tools"]),
        new CategoryNode("drills", "drills", "Drills", "tools", ["Tools", "Drills"]),
        new CategoryNode("garden", "garden", "Garden", null, ["Garden"]),
    ]);

    private static readonly Dictionary<string, object> Products = new()
    {
        ["p1042"] = Drill(),
        ["p1042b"] = Variation(),
        ["p1043"] = Product("p1043", "SKU-1043", "Hammer drill"),
        ["p2001"] = Product("p2001", "SKU-2001", "Impact driver", categoryId: "tools"),
        ["p3001"] = Product("p3001", "SKU-3001", "Garden hose", categoryId: "garden"),
    };

    /// <summary>A small platform: listentries answers from <paramref name="listed"/>, the rest from <see cref="Products"/>.</summary>
    private static StubHandler Platform(params string[] listed) => new(r =>
    {
        if (r.Path == "/api/catalog/listentries")
        {
            return StubHandler.Json(JsonSerializer.Serialize(new { totalCount = listed.Length, results = listed.Select(id => new { id, type = "product" }) }));
        }

        if (r.Path.EndsWith("/products-by-codes", StringComparison.Ordinal))
        {
            string[] codes = JsonSerializer.Deserialize<string[]>(r.Body!)!;
            return StubHandler.Json(Json(Products.Values.Where(p => codes.Contains(Code(p))).ToArray()));
        }

        if (r.Path == "/api/catalog/products/plenty")
        {
            string[] ids = JsonSerializer.Deserialize<string[]>(r.Body!)!;
            bool withVariations = r.Uri.Query.Contains("Variations", StringComparison.Ordinal);
            object[] found = ids.Where(Products.ContainsKey).Select(id => withVariations && id == "p1042"
                ? new { id, code = "SKU-1042", variations = new[] { new { id = "p1042b", code = "SKU-1042-B" } } }
                : Products[id]).ToArray();
            return StubHandler.Json(Json(found));
        }

        return StubHandler.Status(System.Net.HttpStatusCode.NotFound);
    });

    private static string Code(object product) => JsonSerializer.SerializeToElement(product).GetProperty("code").GetString()!;

    private static async Task<(SelectionResult Result, StubHandler Stub)> Select(ProductSelection selection, params string[] listed)
    {
        StubHandler stub = Platform(listed);
        using VcApiClient client = new(new VcConnection(new Uri("https://admin.example.com"), "k"), stub);
        SelectionResult result = await new ProductReader(client, pageSize: 200, chunkSize: 2).SelectAsync(selection, Languages, Tree);
        return (result, stub);
    }

    private static JsonElement ListBody(StubHandler stub) => JsonDocument.Parse(stub.Requests.First(r => r.Path == "/api/catalog/listentries").Body!).RootElement;

    [Fact]
    public void Requires_a_client()
    {
        Assert.Throws<ArgumentNullException>(() => new ProductReader(null!));
    }

    [Fact]
    public async Task Whole_catalog_searches_in_children()
    {
        (SelectionResult result, StubHandler stub) = await Select(new ProductSelection { CatalogId = "cat" }, "p3001", "p1043", "p1042", "p2001");

        JsonElement body = ListBody(stub);
        Assert.True(body.GetProperty("searchInChildren").GetBoolean());
        Assert.False(body.GetProperty("searchInVariations").GetBoolean());
        Assert.False(body.TryGetProperty("categoryIds", out _));
        Assert.Equal("CatalogProduct", body.GetProperty("objectType").GetString());

        // ordered by category path, then code
        Assert.Equal(["SKU-3001", "SKU-2001", "SKU-1042", "SKU-1043"], result.Products.Select(p => p.Content.Code));
        Assert.Equal(["Garden", "Tools", "Tools/Drills", "Tools/Drills"], result.Products.Select(p => p.CategoryPath));
        Assert.Equal("Cordless drill 18V", result.Products[2].Name);
        Assert.Empty(result.Warnings);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task Category_selection_passes_the_AC2_flags(bool subcategories, bool variations)
    {
        (_, StubHandler stub) = await Select(new ProductSelection { CatalogId = "cat", CategoryIds = ["tools"], IncludeSubcategories = subcategories, IncludeVariations = variations }, "p2001");

        JsonElement body = ListBody(stub);
        Assert.Equal(["tools"], body.GetProperty("categoryIds").EnumerateArray().Select(e => e.GetString()));
        Assert.Equal(subcategories, body.GetProperty("searchInChildren").GetBoolean());
        Assert.Equal(variations, body.GetProperty("searchInVariations").GetBoolean());
        Assert.Equal("id", body.GetProperty("sort").GetString());
    }

    [Fact]
    public async Task Variations_follow_their_main_product()
    {
        (SelectionResult result, _) = await Select(new ProductSelection { CatalogId = "cat", IncludeVariations = true }, "p1042b", "p1043", "p1042");

        Assert.Equal(["SKU-1042", "SKU-1042-B", "SKU-1043"], result.Products.Select(p => p.Content.Code));
        LoadedProduct variation = result.Products[1];
        Assert.True(variation.IsVariation);
        Assert.Equal("SKU-1042", variation.Content.MainProductCode);
        Assert.True(variation.Content.GetField(FieldKey.Description("FullReview"))!.IsInherited);
    }

    [Fact]
    public async Task Variation_without_its_main_product_still_knows_the_parent_code()
    {
        (SelectionResult result, StubHandler stub) = await Select(new ProductSelection { CatalogId = "cat", CategoryIds = ["drills"] }, "p1042b");

        Assert.Equal("SKU-1042", Assert.Single(result.Products).Content.MainProductCode);
        Assert.Contains(stub.Requests, r => r.Path == "/api/catalog/products/plenty" && r.Uri.Query == "?respGroup=ItemInfo");
    }

    [Fact]
    public async Task Skus_report_unknown_codes_as_warnings()
    {
        (SelectionResult result, StubHandler stub) = await Select(new ProductSelection { CatalogId = "cat", Skus = ["SKU-1043", " SKU-2001 ", "NOPE", "SKU-1043", ""] });

        Assert.Equal(["SKU-2001", "SKU-1043"], result.Products.Select(p => p.Content.Code));
        Assert.Equal(["SKU NOPE isn't in catalog cat; skipped."], result.Warnings);
        Assert.DoesNotContain(stub.Requests, r => r.Path == "/api/catalog/listentries");
        Assert.Equal(2, stub.Requests.Count(r => r.Path.EndsWith("/products-by-codes", StringComparison.Ordinal)));
    }

    [Fact]
    public async Task Skus_with_variations_add_the_variations()
    {
        (SelectionResult result, _) = await Select(new ProductSelection { CatalogId = "cat", Skus = ["SKU-1042"], IncludeVariations = true });

        Assert.Equal(["SKU-1042", "SKU-1042-B"], result.Products.Select(p => p.Content.Code));
    }

    [Fact]
    public async Task Categories_and_skus_are_combined()
    {
        (SelectionResult result, _) = await Select(new ProductSelection { CatalogId = "cat", CategoryIds = ["garden"], Skus = ["SKU-2001", "SKU-3001"] }, "p3001");

        Assert.Equal(["SKU-3001", "SKU-2001"], result.Products.Select(p => p.Content.Code));
    }

    [Fact]
    public async Task Exclude_category_removes_its_subtree()
    {
        (SelectionResult result, _) = await Select(new ProductSelection { CatalogId = "cat", ExcludeCategoryIds = ["tools"] }, "p1042", "p1043", "p2001", "p3001");

        Assert.Equal(["SKU-3001"], result.Products.Select(p => p.Content.Code));
        Assert.Equal(3, result.ExcludedCount);
    }

    [Fact]
    public async Task Read_content_maps_fresh_products()
    {
        StubHandler stub = Platform();
        using VcApiClient client = new(new VcConnection(new Uri("https://admin.example.com"), "k"), stub);

        IReadOnlyList<ProductContent> content = await new ProductReader(client).ReadContentAsync(["p1042", "missing"], Languages);

        Assert.Equal("SKU-1042", Assert.Single(content).Code);
        Assert.Contains("respGroup=ItemInfo,ItemProperties,ItemEditorialReviews", stub.Requests.Single().Uri.Query, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Listentries_is_paged()
    {
        int calls = 0;
        StubHandler stub = new(r =>
        {
            if (r.Path == "/api/catalog/listentries")
            {
                int skip = JsonDocument.Parse(r.Body!).RootElement.GetProperty("skip").GetInt32();
                calls++;
                string[] ids = skip == 0 ? ["p1042", "p1043"] : ["p2001"];
                return StubHandler.Json(JsonSerializer.Serialize(new { totalCount = 3, results = ids.Select(id => new { id }) }));
            }

            string[] wanted = JsonSerializer.Deserialize<string[]>(r.Body!)!;
            return StubHandler.Json(Json(wanted.Select(id => Products[id]).ToArray()));
        });
        using VcApiClient client = new(new VcConnection(new Uri("https://admin.example.com"), "k"), stub);

        SelectionResult result = await new ProductReader(client, pageSize: 2).SelectAsync(new ProductSelection { CatalogId = "cat" }, Languages, Tree);

        Assert.Equal(2, calls);
        Assert.Equal(3, result.Products.Count);
    }
}
