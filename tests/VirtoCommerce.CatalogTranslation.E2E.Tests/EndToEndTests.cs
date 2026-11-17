using System.Text.Json;

using Xunit.Abstractions;

namespace VirtoCommerce.CatalogTranslation.E2E.Tests;

/// <summary>
/// Phase 7 acceptance checks against the seeded test catalog (spikes/seed-test-catalog.ps1). Every run writes values
/// stamped with the run time, so translations are real changes whatever earlier runs left behind.
/// </summary>
[Collection(E2EGroup.Name)]
public sealed class EndToEndTests(E2EPlatform platform, ITestOutputHelper output)
{
    private const string Drill = "vcst6666-sku-1042";
    private const string HammerDrill = "vcst6666-sku-1043";
    private const string Variation = "vcst6666-sku-1042-b";

    private static readonly string Stamp = E2EPlatform.Stamp;

    private async Task<CliResult> Run(params string[] args)
    {
        CliResult r = await platform.RunAsync(args);
        output.WriteLine($"> vc-translate {string.Join(' ', args)}\n{r}");
        return r;
    }

    [E2EFact]
    public async Task AC5_dry_run_changes_nothing()
    {
        string export = await platform.ExportAsync("ac5.xlsx");
        string file = platform.PathOf("ac5-translated.xlsx");
        E2EPlatform.Fill(export, file,
            ("SKU-1043", "name", "de-DE", $"Schlagbohrmaschine 750W ({Stamp})"),
            ("SKU-2001", "property:Material", "fr-FR", $"Aluminium ({Stamp})"));
        string? before = E2EPlatform.ModifiedDate(await platform.ProductAsync(HammerDrill));

        CliResult r = await Run("import", file, "--dry-run");

        Assert.Equal(0, r.ExitCode);
        Assert.Contains("nothing was written", r.Out, StringComparison.Ordinal);
        Assert.Equal("Applied", E2EPlatform.ResultAction(platform.PathOf("ac5-translated.results.xlsx"), "SKU-1043", "name", "de-DE"));
        JsonElement after = await platform.ProductAsync(HammerDrill);
        Assert.Equal(before, E2EPlatform.ModifiedDate(after));
        Assert.NotEqual($"Schlagbohrmaschine 750W ({Stamp})", E2EPlatform.LocalizedName(after, "de-DE"));
    }

    [E2EFact]
    public async Task AC6_AC8_import_merges_deletes_one_language_and_a_second_run_changes_nothing()
    {
        // 1. translate a name, a property value and a variation's own name
        string export = await platform.ExportAsync("ac6.xlsx");
        string file = platform.PathOf("ac6-translated.xlsx");
        E2EPlatform.Fill(export, file,
            ("SKU-1043", "name", "de-DE", $"Schlagbohrmaschine ({Stamp})"),
            ("SKU-1042", "property:Material", "de-DE", $"Glasfaserverstärkt ({Stamp})"),
            ("SKU-1042-B", "name", "de-DE", $"Akku-Bohrschrauber, blau ({Stamp})"));

        CliResult import = await Run("import", file);

        Assert.Equal(0, import.ExitCode);
        JsonElement hammer = await platform.ProductAsync(HammerDrill);
        Assert.Equal($"Schlagbohrmaschine ({Stamp})", E2EPlatform.LocalizedName(hammer, "de-DE"));
        Assert.Equal("Hammer drill 750W", E2EPlatform.LocalizedName(hammer, "en-US") ?? hammer.GetProperty("name").GetString());
        JsonElement drill = await platform.ProductAsync(Drill);
        Assert.Equal([$"Glasfaserverstärkt ({Stamp})"], E2EPlatform.PropertyValues(drill, "Material", "de-DE"));
        JsonElement variation = await platform.ProductAsync(Variation);
        Assert.Equal($"Akku-Bohrschrauber, blau ({Stamp})", E2EPlatform.LocalizedName(variation, "de-DE"));
        Assert.Equal(Drill, variation.GetProperty("mainProductId").GetString()); // F8: still a variation of SKU-1042

        // AC8: the same file again saves nothing
        string? hammerModified = E2EPlatform.ModifiedDate(hammer);
        CliResult again = await Run("import", file);
        Assert.Equal(0, again.ExitCode);
        Assert.Contains("Saved 0 product(s).", again.Out, StringComparison.Ordinal);
        Assert.Equal(hammerModified, E2EPlatform.ModifiedDate(await platform.ProductAsync(HammerDrill)));

        // 2. [DELETE] removes only the German value (F1: the English one stays)
        string export2 = await platform.ExportAsync("ac6b.xlsx");
        string delete = platform.PathOf("ac6-delete.xlsx");
        E2EPlatform.Fill(export2, delete, ("SKU-1042", "property:Material", "de-DE", "[DELETE]"));

        CliResult deleted = await Run("import", delete);

        Assert.Equal(0, deleted.ExitCode);
        Assert.Equal("Deleted", E2EPlatform.ResultAction(platform.PathOf("ac6-delete.results.xlsx"), "SKU-1042", "property:Material", "de-DE"));
        drill = await platform.ProductAsync(Drill);
        Assert.Empty(E2EPlatform.PropertyValues(drill, "Material", "de-DE"));
        Assert.Equal(["Glass-fibre reinforced"], E2EPlatform.PropertyValues(drill, "Material", "en-US"));

        // 3. AC8 again: deleting what is already gone saves nothing
        string? drillModified = E2EPlatform.ModifiedDate(drill);
        CliResult againDelete = await Run("import", delete);
        Assert.Contains("Saved 0 product(s).", againDelete.Out, StringComparison.Ordinal);
        Assert.Equal(drillModified, E2EPlatform.ModifiedDate(await platform.ProductAsync(Drill)));
    }

    [E2EFact]
    public async Task AC8_values_of_a_list_keep_their_order_so_a_second_run_changes_nothing()
    {
        // the platform sorts a property's values by id; values created in one save used to come back swapped half the time
        for (int round = 1; round <= 3; round++)
        {
            string export = await platform.ExportAsync($"mv{round}.xlsx");
            string clear = platform.PathOf($"mv{round}-clear.xlsx");
            E2EPlatform.Fill(export, clear, ("SKU-1042", "property:Features[1]", "de-DE", "[DELETE]"), ("SKU-1042", "property:Features[2]", "de-DE", "[DELETE]"));
            Assert.Equal(0, (await Run("import", clear)).ExitCode);
            Assert.Empty(E2EPlatform.PropertyValues(await platform.ProductAsync(Drill), "Features", "de-DE"));

            string file = platform.PathOf($"mv{round}-translated.xlsx");
            E2EPlatform.Fill(await platform.ExportAsync($"mv{round}b.xlsx"), file,
                ("SKU-1042", "property:Features[1]", "de-DE", $"LED-Arbeitslicht ({Stamp}/{round})"),
                ("SKU-1042", "property:Features[2]", "de-DE", $"Bürstenloser Motor ({Stamp}/{round})"));
            Assert.Equal(0, (await Run("import", file)).ExitCode);

            Assert.Equal([$"LED-Arbeitslicht ({Stamp}/{round})", $"Bürstenloser Motor ({Stamp}/{round})"], E2EPlatform.PropertyValues(await platform.ProductAsync(Drill), "Features", "de-DE"));
            Assert.Contains("Saved 0 product(s).", (await Run("import", file)).Out, StringComparison.Ordinal);
        }
    }

    [E2EFact]
    public async Task AC7_source_changed_after_export_is_stale()
    {
        string export = await platform.ExportAsync("ac7.xlsx");
        string file = platform.PathOf("ac7-translated.xlsx");
        E2EPlatform.Fill(export, file, ("SKU-1042", "description:QuickReview", "de-DE", $"Kompakter 18-V-Bohrer ({Stamp})"));

        JsonElement drill = await platform.ProductAsync(Drill);
        string original = E2EPlatform.Review(drill, "QuickReview", "en-US")!;
        await SetQuickReviewAsync(drill, original, original + " Now with a case.");
        try
        {
            CliResult stale = await Run("import", file, "--dry-run");
            Assert.Equal(2, stale.ExitCode);
            Assert.Equal("Stale", E2EPlatform.ResultAction(platform.PathOf("ac7-translated.results.xlsx"), "SKU-1042", "description:QuickReview", "de-DE"));

            CliResult accepted = await Run("import", file, "--dry-run", "--accept-stale");
            Assert.Equal(0, accepted.ExitCode);
            Assert.Contains("because of --accept-stale", accepted.Error, StringComparison.Ordinal);
            Assert.Equal("Applied", E2EPlatform.ResultAction(platform.PathOf("ac7-translated.results.xlsx"), "SKU-1042", "description:QuickReview", "de-DE"));
        }
        finally
        {
            await SetQuickReviewAsync(await platform.ProductAsync(Drill), original + " Now with a case.", original);
        }
    }

    [E2EFact]
    public async Task Q5_a_translation_edited_in_the_back_office_after_export_is_stale_and_new_descriptions_are_added_under_a_guard()
    {
        // start without a French FullReview on SKU-1043, so the import below has to add one (test /reviews guard)
        string clear = platform.PathOf("q5-clear.xlsx");
        E2EPlatform.Fill(await platform.ExportAsync("q5a.xlsx"), clear, ("SKU-1043", "description:FullReview", "fr-FR", "[DELETE]"));
        Assert.Equal(0, (await Run("import", clear)).ExitCode);

        string export = await platform.ExportAsync("q5.xlsx");
        string original = E2EPlatform.LocalizedName(await platform.ProductAsync(Drill), "de-DE")!;
        string edited = $"Akku-Bohrschrauber ({Stamp}, back office)";
        await SetGermanNameAsync(original, edited);
        try
        {
            string file = platform.PathOf("q5-translated.xlsx");
            string review = $"<p>Perceuse à percussion ({Stamp})</p>";
            E2EPlatform.Fill(export, file, ("SKU-1042", "name", "de-DE", $"Akku-Bohrschrauber ({Stamp}, translator)"), ("SKU-1043", "description:FullReview", "fr-FR", review));

            CliResult import = await Run("import", file);

            Assert.Equal(2, import.ExitCode);
            string results = platform.PathOf("q5-translated.results.xlsx");
            Assert.Equal("Stale", E2EPlatform.ResultAction(results, "SKU-1042", "name", "de-DE"));
            Assert.Equal(edited, E2EPlatform.LocalizedName(await platform.ProductAsync(Drill), "de-DE"));
            Assert.Equal("Applied", E2EPlatform.ResultAction(results, "SKU-1043", "description:FullReview", "fr-FR"));
            Assert.Equal(review, E2EPlatform.Review(await platform.ProductAsync(HammerDrill), "FullReview", "fr-FR"));
        }
        finally
        {
            await SetGermanNameAsync(edited, original);
        }
    }

    private async Task SetGermanNameAsync(string from, string to)
    {
        object[] ops =
        [
            new { op = "replace", path = "/id", value = Drill },
            new { op = "replace", path = "/variations", value = (object?)null },
            new { op = "test", path = "/localizedName/values/de-DE", value = from },
            new { op = "replace", path = "/localizedName/values/de-DE", value = to },
        ];
        await platform.Admin.WriteAsync<JsonElement>(HttpMethod.Patch, "api/catalog/products/" + Drill, ops);
    }

    private async Task SetQuickReviewAsync(JsonElement product, string from, string to)
    {
        int index = product.GetProperty("reviews").EnumerateArray().ToList()
            .FindIndex(r => r.GetProperty("reviewType").GetString() == "QuickReview" && r.TryGetProperty("languageCode", out JsonElement l) && l.GetString() == "en-US");
        object[] ops =
        [
            new { op = "replace", path = "/id", value = Drill },
            new { op = "replace", path = "/variations", value = (object?)null },
            new { op = "test", path = $"/reviews/{index}/content", value = from },
            new { op = "replace", path = $"/reviews/{index}/content", value = to },
        ];
        await platform.Admin.WriteAsync<JsonElement>(HttpMethod.Patch, "api/catalog/products/" + Drill, ops);
    }

    [E2EFact]
    public async Task AC9_a_key_without_catalog_update_writes_nothing()
    {
        string readerKey = await platform.ReaderKeyAsync();
        CliResult exported = await platform.RunWithKeyAsync(readerKey, "export", "--catalog", E2EPlatform.CatalogId, "-o", "ac9.xlsx", "--force");
        output.WriteLine(exported.ToString());
        Assert.Equal(0, exported.ExitCode);

        string file = platform.PathOf("ac9-translated.xlsx");
        E2EPlatform.Fill(platform.PathOf("ac9.xlsx"), file, ("SKU-1043", "name", "de-DE", $"Nur lesen ({Stamp})"));
        string? before = E2EPlatform.ModifiedDate(await platform.ProductAsync(HammerDrill));

        CliResult refused = await platform.RunWithKeyAsync(readerKey, "import", file);
        CliResult dryRun = await platform.RunWithKeyAsync(readerKey, "import", file, "--dry-run");
        output.WriteLine(refused.ToString());

        Assert.Equal(1, refused.ExitCode);
        Assert.Contains("lacks the catalog:update permission; nothing was written", refused.Error, StringComparison.Ordinal);
        Assert.Equal(0, dryRun.ExitCode);
        Assert.Equal(before, E2EPlatform.ModifiedDate(await platform.ProductAsync(HammerDrill)));
    }

    [E2EFact]
    public async Task AC11_the_storefront_shows_the_imported_translation()
    {
        await platform.EnsureStorefrontAsync(HammerDrill);
        string export = await platform.ExportAsync("ac11.xlsx");
        string file = platform.PathOf("ac11-translated.xlsx");
        string name = $"Bohrhammer 750W ({Stamp})";
        string description = $"<p>750-W-Motor mit Schlagfunktion ({Stamp}).</p>";
        E2EPlatform.Fill(export, file,
            ("SKU-1043", "name", "de-DE", name),
            ("SKU-1043", "description:FullReview", "de-DE", description));

        CliResult import = await Run("import", file);
        Assert.Equal(0, import.ExitCode);

        // event-based indexing runs as a background job: poll the storefront API
        JsonElement product = default;
        for (int i = 0; i < 60; i++)
        {
            product = await platform.StorefrontProductAsync(HammerDrill, "de-DE");
            output.WriteLine($"poll {i}: {(product.ValueKind == JsonValueKind.Object ? product.GetProperty("name").GetString() : "not indexed")}");
            if (product.ValueKind == JsonValueKind.Object && product.GetProperty("name").GetString() == name)
            {
                break;
            }

            await Task.Delay(TimeSpan.FromSeconds(3));
        }

        Assert.Equal(JsonValueKind.Object, product.ValueKind);
        Assert.Equal(name, product.GetProperty("name").GetString());
        Assert.Contains(product.GetProperty("descriptions").EnumerateArray(), d => d.GetProperty("content").GetString() == description && d.GetProperty("languageCode").GetString() == "de-DE");
        JsonElement english = await platform.StorefrontProductAsync(HammerDrill, "en-US");
        Assert.Equal("Hammer drill 750W", english.GetProperty("name").GetString());
    }
}
