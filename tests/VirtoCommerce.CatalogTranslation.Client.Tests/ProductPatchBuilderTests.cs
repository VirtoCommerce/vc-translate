using System.Net;
using System.Text.Json;

using VirtoCommerce.CatalogTranslation.Core;

using static VirtoCommerce.CatalogTranslation.Client.Tests.ProductFixtures;

namespace VirtoCommerce.CatalogTranslation.Client.Tests;

public class ProductPatchBuilderTests
{
    private static ProductDto Dto(object product) => JsonSerializer.Deserialize<ProductDto>(JsonSerializer.Serialize(product), VcApiClient.Json)!;

    private static LanguageDecision Apply(string lang, string value) => new(lang, RowAction.Apply, value);

    private static LanguageDecision Delete(string lang) => new(lang, RowAction.Delete);

    private static List<JsonElement> Ops(ProductDto dto, params (string Field, LanguageDecision Decision)[] changes)
    {
        ProductPatch patch = ProductPatchBuilder.Build(dto, changes.Select(c => (FieldKey.Parse(c.Field), c.Decision)))!;
        return JsonSerializer.SerializeToElement(patch.Operations, VcApiClient.Json).EnumerateArray().ToList();
    }

    private static string Show(JsonElement op) =>
        $"{op.GetProperty("op").GetString()} {op.GetProperty("path").GetString()}" + (op.TryGetProperty("value", out JsonElement v) && v.ValueKind == JsonValueKind.String ? $" = {v.GetString()}" : string.Empty);

    [Fact]
    public void Nothing_to_write_is_no_patch()
    {
        Assert.Null(ProductPatchBuilder.Build(Dto(Drill()), [(FieldKey.Name, new LanguageDecision("de-DE", RowAction.Unchanged))]));
    }

    [Fact]
    public void Every_document_carries_the_id_and_the_F8_variations_workaround()
    {
        List<JsonElement> ops = Ops(Dto(Drill()), ("name", Apply("fr-FR", "Perceuse")));

        Assert.Equal("replace /id = p1042", Show(ops[0]));
        Assert.Equal("replace /variations", Show(ops[1]));
        Assert.Equal(JsonValueKind.Null, ops[1].GetProperty("value").ValueKind);
    }

    [Fact]
    public void Names_add_replace_and_remove_with_guards()
    {
        List<JsonElement> ops = Ops(Dto(Drill()), ("name", Apply("fr-FR", "Perceuse")), ("name", Apply("DE-de", "Akku-Bohrer")));
        List<JsonElement> delete = Ops(Dto(Drill()), ("name", Delete("de-DE")));

        Assert.Equal(
            ["add /localizedName/values/fr-FR = Perceuse", "test /localizedName/values/de-DE = Akku-Bohrschrauber 18V", "replace /localizedName/values/de-DE = Akku-Bohrer"],
            ops.Skip(2).Select(Show));
        Assert.Equal(["test /localizedName/values/de-DE = Akku-Bohrschrauber 18V", "remove /localizedName/values/de-DE"], delete.Skip(2).Select(Show));
    }

    [Fact]
    public void Missing_localized_name_is_created_whole()
    {
        ProductDto dto = Dto(Drill());
        dto.LocalizedName = null;

        JsonElement op = Ops(dto, ("name", Apply("fr-FR", "Perceuse")))[2];

        Assert.Equal("replace /localizedName", Show(op));
        Assert.Equal("Perceuse", op.GetProperty("value").GetProperty("values").GetProperty("fr-FR").GetString());
    }

    [Fact]
    public void Reviews_replace_first_then_remove_from_the_highest_index_then_add()
    {
        // reviews: [0] en QuickReview, [1] de FullReview, [2] en FullReview; add a de QuickReview, change de FullReview
        ProductDto dto = Dto(Product("x", "X", "X", reviews:
        [
            Review("en-US", "QuickReview", "Compact"),
            Review("de-DE", "FullReview", "<p>Alt</p>"),
            Review("en-US", "FullReview", "<p>Old</p>"),
            Review("fr-FR", "QuickReview", "Compact FR"),
            Review("fr-FR", "FullReview", "<p>Vieux</p>"),
        ]));
        string id1 = dto.Reviews![1].Id!;

        List<JsonElement> ops = Ops(dto,
            ("description:FullReview", Delete("fr-FR")),
            ("description:quickreview", Apply("de-DE", "Kompakt")),
            ("description:FullReview", Apply("de-DE", "<p>Neu</p>")),
            ("description:QuickReview", Delete("fr-FR")));

        Assert.Equal(
            [
                "test /reviews",
                $"test /reviews/1/id = {id1}", "test /reviews/1/content = <p>Alt</p>", "replace /reviews/1/content = <p>Neu</p>",
                $"test /reviews/4/id = {dto.Reviews[4].Id}", "test /reviews/4/content = <p>Vieux</p>", "remove /reviews/4",
                $"test /reviews/3/id = {dto.Reviews[3].Id}", "test /reviews/3/content = Compact FR", "remove /reviews/3",
                "add /reviews/-",
            ],
            ops.Skip(2).Select(Show));
        JsonElement added = ops[^1].GetProperty("value");
        Assert.Equal(("de-DE", "QuickReview", "Kompakt"), (added.GetProperty("languageCode").GetString(), added.GetProperty("reviewType").GetString(), added.GetProperty("content").GetString()));
    }

    [Fact]
    public void Inherited_reviews_are_never_targeted()
    {
        List<JsonElement> ops = Ops(Dto(Variation()), ("description:FullReview", Apply("de-DE", "<p>x</p>")), ("description:FullReview", Delete("en-US")));

        Assert.Equal(["test /reviews", "add /reviews/-"], ops.Skip(2).Select(Show));
    }

    [Fact]
    public void Properties_replace_the_full_merged_value_list()
    {
        ProductDto dto = Dto(Drill());

        List<JsonElement> ops = Ops(dto,
            ("property:Features[1]", Apply("de-DE", "LED-Arbeitslicht")),
            ("property:Features[2]", Apply("de-DE", "Bürstenlos")),
            ("property:Material", Delete("de-DE")));

        Assert.Equal(["test /properties/0/name = Features", "replace /properties/0/values", "test /properties/1/name = Material", "replace /properties/1/values"], ops.Skip(2).Select(Show));
        List<(string?, string?)> features = ops[3].GetProperty("value").EnumerateArray().Select(v => (v.GetProperty("languageCode").GetString(), v.GetProperty("value").GetString())).ToList();
        Assert.Equal([("en-US", "LED work light"), ("en-US", "Brushless motor"), ("de-DE", "LED-Arbeitslicht"), ("de-DE", "Bürstenlos")], features);
        JsonElement added = ops[3].GetProperty("value")[3];
        Assert.Equal(("FEATURES", "Features", "ShortText"), (added.GetProperty("propertyId").GetString(), added.GetProperty("propertyName").GetString(), added.GetProperty("valueType").GetString()));
        Assert.Equal(["en-US"], ops[5].GetProperty("value").EnumerateArray().Select(v => v.GetProperty("languageCode").GetString()));
    }

    [Fact]
    public void Deleting_one_value_of_a_list_does_not_shift_the_next_ones()
    {
        // Features has en-US [1] "LED work light", [2] "Brushless motor" and de-DE [1] "LED-Licht": [n] means the value as read
        List<JsonElement> both = Ops(Dto(Drill()), ("property:Features[1]", Delete("en-US")), ("property:Features[2]", Delete("en-US")));
        List<JsonElement> mixed = Ops(Dto(Drill()), ("property:Features[1]", Delete("en-US")), ("property:Features[2]", Apply("en-US", "Brushless")));

        Assert.Equal(["LED-Licht"], both[3].GetProperty("value").EnumerateArray().Select(v => v.GetProperty("value").GetString()));
        Assert.Equal(["Brushless", "LED-Licht"], mixed[3].GetProperty("value").EnumerateArray().Select(v => v.GetProperty("value").GetString()));
    }

    [Fact]
    public void New_values_get_ids_that_sort_in_file_order()
    {
        // the platform returns values sorted by id; two values created in one save must keep [1], [2]
        List<JsonElement> ops = Ops(Dto(Drill()),
            ("property:Features[2]", Apply("de-DE", "Bürstenlos")),
            ("property:Features[3]", Apply("de-DE", "Zwei Gänge")));

        List<string> ids = ops[3].GetProperty("value").EnumerateArray()
            .Where(v => v.GetProperty("languageCode").GetString() == "de-DE" && v.GetProperty("value").GetString() != "LED-Licht")
            .Select(v => v.GetProperty("id").GetString()!).ToList();
        Assert.Equal(2, ids.Count);
        Assert.True(string.CompareOrdinal(ids[0], ids[1]) < 0, string.Join(" ", ids));
    }

    [Fact]
    public void Value_ids_are_ordered_within_one_millisecond_and_follow_the_floor()
    {
        Func<DateTimeOffset> clock = ValueIds.Clock;
        try
        {
            DateTimeOffset now = new(2026, 11, 16, 12, 0, 0, TimeSpan.Zero);
            ValueIds.Clock = () => now;
            List<string> ids = Enumerable.Range(0, 5000).Select(_ => ValueIds.Next(null)).ToList();

            Assert.Equal(ids.Order(StringComparer.Ordinal), ids);
            Assert.Matches("^[0-9a-f]{8}-[0-9a-f]{4}-7[0-9a-f]{3}-[89ab][0-9a-f]{3}-[0-9a-f]{12}$", ids[0]);
            Assert.True(Guid.TryParse(ids[^1], out _));

            // an older random GUID that sorts above the new time-based ids
            string floor = "f3c1a2b4-0000-4000-8000-000000000000";
            string after = ValueIds.Next(floor);
            Assert.True(string.CompareOrdinal(after, floor) > 0, after);
            Assert.True(string.CompareOrdinal(ValueIds.Next(floor), after) > 0);
        }
        finally
        {
            ValueIds.Clock = clock;
        }
    }

    [Fact]
    public void Property_values_keep_their_other_fields()
    {
        ProductDto dto = Dto(Product("x", "X", "X", properties:
        [
            new { id = "M", name = "Material", valueType = "ShortText", multilanguage = true, values = new object[]
            {
                new { id = "v1", languageCode = "en-US", value = "Steel", propertyId = "M", alias = "a", valueType = "ShortText" },
                new { id = "v2", languageCode = "de-DE", value = "Stahl", propertyId = "M", valueType = "ShortText" },
            } },
        ]));

        JsonElement values = Ops(dto, ("property:Material", Apply("de-DE", "Edelstahl")))[^1].GetProperty("value");

        Assert.Equal("v1", values[0].GetProperty("id").GetString());
        Assert.Equal("a", values[0].GetProperty("alias").GetString());
        Assert.Equal(("v2", "Edelstahl"), (values[1].GetProperty("id").GetString(), values[1].GetProperty("value").GetString()));
    }

    [Fact]
    public void Every_own_property_value_is_pinned_as_read()
    {
        ProductDto dto = Dto(Product("x", "X", "X", properties:
        [
            new { id = "M", name = "Material", valueType = "ShortText", multilanguage = true, values = new object[]
            {
                new { languageCode = "en-US", value = "Steel", isInherited = true },
                new { id = "v1", languageCode = "en-US", value = "Steel" },
                new { id = "v2", languageCode = "de-DE", value = "Stahl" },
            } },
        ]));

        List<string> ops = Ops(dto, ("property:Material", Apply("de-DE", "Edelstahl"))).Skip(2).Select(Show).ToList();

        // indices of the full list as read (the inherited value counts); the value is the one read, not the edit
        Assert.Equal(
            ["test /properties/0/name = Material", "test /properties/0/values/1/id = v1", "test /properties/0/values/1/value = Steel",
             "test /properties/0/values/2/id = v2", "test /properties/0/values/2/value = Stahl", "replace /properties/0/values"],
            ops);
    }

    [Fact]
    public void Empty_values_do_not_count_as_list_positions()
    {
        // ProductMapper shows "LED-Licht" as de-DE [1]: the empty value before it must not be the one replaced
        ProductDto dto = Dto(Product("x", "X", "X", properties:
            [Property("Features", multivalue: true, values: [Value("en-US", "LED work light"), Value("de-DE", ""), Value("de-DE", "LED-Licht")])]));

        JsonElement values = Ops(dto, ("property:Features[1]", Apply("de-DE", "LED-Arbeitslicht")))[^1].GetProperty("value");

        Assert.Equal(["LED work light", "", "LED-Arbeitslicht"], values.EnumerateArray().Select(v => v.GetProperty("value").GetString()));
    }

    [Fact]
    public void Inherited_property_values_are_not_written_back()
    {
        ProductDto dto = Dto(Product("x", "X", "X", properties:
            [Property("Material", values: [Value("en-US", "Steel", inherited: true), Value("de-DE", "Stahl")])]));

        JsonElement values = Ops(dto, ("property:Material", Apply("fr-FR", "Acier")))[^1].GetProperty("value");

        Assert.Equal(["de-DE", "fr-FR"], values.EnumerateArray().Select(v => v.GetProperty("languageCode").GetString()));
    }

    [Fact]
    public void Unknown_property_is_left_out()
    {
        List<JsonElement> ops = Ops(Dto(Drill()), ("property:Colour", Apply("de-DE", "Blau")), ("name", Apply("fr-FR", "x")));

        Assert.DoesNotContain(ops, o => o.GetProperty("path").GetString()!.StartsWith("/properties", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("de-DE", "de-DE")]
    [InlineData("a/b~c", "a~1b~0c")]
    public void Json_pointer_escaping(string segment, string escaped)
    {
        Assert.Equal(escaped, ProductPatchBuilder.Escape(segment));
    }
}

public class ProductImporterTests
{
    private static readonly VcConnection Connection = new(new Uri("https://admin.example.com"), "k");

    private static VcApiClient Client(StubHandler stub) => new(Connection, stub, new VcApiClientOptions { Retry = new RetryOptions { Delay = static (_, _) => Task.CompletedTask } });

    private static ProductPatch Patch(string id) => new(id, "CODE-" + id, [new PatchOperation("replace", "/id", id)]);

    [Fact]
    public async Task A_batch_save_without_an_answer_is_not_reported_as_a_conflict()
    {
        StubHandler stub = new(r => r.Path == "/api/catalog/products"
            ? throw new HttpRequestException("connection reset")
            : StubHandler.Status(HttpStatusCode.BadRequest, "{\"catalogProduct\":[\"The current value 'x' at path 'y' is not equal to the test value 'z'.\"]}"));
        using VcApiClient client = Client(stub);

        IReadOnlyList<PatchResult> results = await new ProductImporter(client, "cat", new CatalogLanguages("en-US", [])).WriteAsync([Patch("a"), Patch("b")]);

        Assert.All(results, r => Assert.StartsWith("Probably saved: the batch save got no answer", r.Error, StringComparison.Ordinal));
        Assert.StartsWith("Maybe not saved: the platform didn't answer", ProductImporter.Explain(new VcApiException("PATCH: no answer")), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Load_reads_by_code_then_full_details()
    {
        StubHandler stub = new(r => r.Path.EndsWith("/products-by-codes", StringComparison.Ordinal)
            ? StubHandler.Json(JsonSerializer.Serialize(new[] { new { id = "p1042b", code = "SKU-1042-B" } }))
            : r.Uri.Query == "?respGroup=ItemInfo"
                ? StubHandler.Json(JsonSerializer.Serialize(new[] { new { id = "p1042", code = "SKU-1042" } }))
                : StubHandler.Json(ProductFixtures.Json(ProductFixtures.Variation())));
        using VcApiClient client = Client(stub);

        ImportBatch batch = await new ProductImporter(client, "cat", new CatalogLanguages("en-US", ["de-DE"])).LoadAsync(["SKU-1042-B", " ", "SKU-1042-B"]);

        Assert.Equal(1, batch.Count);
        Assert.Equal("SKU-1042", batch.Find("SKU-1042-B")!.MainProductCode);
        Assert.Same(batch.Find("SKU-1042-B"), batch.Find("sku-1042-b"));  // the only product matching ignoring case
        Assert.Null(batch.Find("SKU-1042-C"));
        Assert.Equal(["/api/catalog/cat/products-by-codes", "/api/catalog/products/plenty", "/api/catalog/products/plenty"], stub.Requests.Select(r => r.Path));
        Assert.Equal("[\"SKU-1042-B\"]", stub.Requests[0].Body);
    }

    [Fact]
    public async Task Batches_are_saved_with_one_bulk_patch()
    {
        StubHandler stub = new(_ => StubHandler.Status(HttpStatusCode.NoContent));
        using VcApiClient client = Client(stub);

        IReadOnlyList<PatchResult> results = await new ProductImporter(client, "cat", new CatalogLanguages("en-US", [])).WriteAsync([Patch("a"), Patch("b"), Patch("c")], batchSize: 2);

        Assert.All(results, r => Assert.True(r.Success));
        Assert.Equal(["/api/catalog/products", "/api/catalog/products/c"], stub.Requests.Select(r => r.Path));
        Assert.Equal(HttpMethod.Patch, stub.Requests[0].Method);
        Assert.Equal("[[{\"op\":\"replace\",\"path\":\"/id\",\"value\":\"a\"}],[{\"op\":\"replace\",\"path\":\"/id\",\"value\":\"b\"}]]", stub.Requests[0].Body);
    }

    [Fact]
    public async Task Failed_batch_falls_back_to_one_by_one()
    {
        StubHandler stub = new(r => r.Path switch
        {
            "/api/catalog/products" => StubHandler.Status(HttpStatusCode.BadRequest),
            "/api/catalog/products/b" => StubHandler.Status(HttpStatusCode.BadRequest, "{\"catalogProduct\":[\"The current value 'x' at path 'y' is not equal to the test value 'z'.\"]}"),
            "/api/catalog/products/c" => StubHandler.Status(HttpStatusCode.Forbidden),
            _ => StubHandler.Status(HttpStatusCode.NoContent),
        });
        using VcApiClient client = Client(stub);

        IReadOnlyList<PatchResult> results = await new ProductImporter(client, "cat", new CatalogLanguages("en-US", [])).WriteAsync([Patch("a"), Patch("b"), Patch("c")]);

        Assert.Equal([true, false, false], results.Select(r => r.Success));
        Assert.Equal("Not saved: the product changed in the catalog while importing. Run the import again.", results[1].Error);
        Assert.Contains("catalog scope", results[2].Error, StringComparison.Ordinal);
        Assert.Equal("CODE-b", results[1].ProductCode);
    }

    [Theory]
    [InlineData(HttpStatusCode.NotFound, "no longer exists")]
    [InlineData(HttpStatusCode.InternalServerError, "Not saved: ")]
    public void Explain_errors(HttpStatusCode status, string text)
    {
        Assert.Contains(text, ProductImporter.Explain(new VcApiException(status, "PATCH failed")), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Arguments_are_validated()
    {
        using VcApiClient client = Client(new StubHandler(_ => StubHandler.Status(HttpStatusCode.NoContent)));
        ProductImporter importer = new(client, "cat", new CatalogLanguages("en-US", []));

        Assert.Throws<ArgumentNullException>(() => new ProductImporter(null!, "cat", new CatalogLanguages("en-US", [])));
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => importer.WriteAsync([], 0));
        Assert.Throws<ArgumentNullException>(() => ProductImporter.BuildPatches(null!, []));
    }
}
