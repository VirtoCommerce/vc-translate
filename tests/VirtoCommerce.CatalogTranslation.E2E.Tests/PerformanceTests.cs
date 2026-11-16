using System.Diagnostics;
using System.Globalization;
using System.Text.Json;

using ClosedXML.Excel;

using Xunit.Abstractions;

namespace VirtoCommerce.CatalogTranslation.E2E.Tests;

/// <summary>
/// AC10: 10,000 products × 3 target languages exported in under 10 minutes. Generates the catalog
/// <c>vcst6666-perf</c> once (en-US source; de-DE, fr-FR, es-ES targets; 6 translatable texts per product), then
/// times export, dry run, import and re-import. Only the export has a target; the rest is reported.
/// </summary>
[Collection(E2EGroup.Name)]
public sealed class PerformanceTests(E2EPlatform platform, ITestOutputHelper output)
{
    public const string CatalogId = "vcst6666-perf";
    public const int ProductCount = 10_000;
    private const int CategoryCount = 20;

    private static readonly string[] Targets = ["de-DE", "fr-FR", "es-ES"];
    private static readonly string[] AllLanguages = ["en-US", .. Targets];

    [PerfFact]
    public async Task AC10_ten_thousand_products_export_in_under_ten_minutes()
    {
        Stopwatch watch = Stopwatch.StartNew();
        int created = await EnsureCatalogAsync();
        Report("generate", watch.Elapsed, created == 0 ? "catalog already there" : $"{created} products created");

        watch.Restart();
        CliResult export = await platform.RunAsync("export", "--catalog", CatalogId, "-o", "perf.xlsx", "--force");
        TimeSpan exportTime = watch.Elapsed;
        Assert.True(export.ExitCode == 0, export.ToString());
        Report("export", exportTime, export.Out.Trim());
        Assert.Contains($"Selected {ProductCount:N0} products".Replace(",", string.Empty, StringComparison.Ordinal), export.Out.Replace(",", string.Empty, StringComparison.Ordinal), StringComparison.Ordinal);
        Assert.True(exportTime < TimeSpan.FromMinutes(10), $"Export took {exportTime}.");

        // a translator fills every German cell
        watch.Restart();
        string file = platform.PathOf("perf-translated.xlsx");
        int filled = FillAll(platform.PathOf("perf.xlsx"), file, "de-DE");
        Report("fill (ClosedXML, not the tool)", watch.Elapsed, $"{filled} cells");

        watch.Restart();
        CliResult dryRun = await platform.RunAsync("import", file, "--dry-run");
        Report("import --dry-run", watch.Elapsed, dryRun.Out.Trim());
        Assert.Equal(0, dryRun.ExitCode);

        watch.Restart();
        CliResult import = await platform.RunAsync("import", file);
        Report("import", watch.Elapsed, import.Out.Trim());
        Assert.Equal(0, import.ExitCode);

        watch.Restart();
        CliResult again = await platform.RunAsync("import", file);
        Report("re-import (all Unchanged)", watch.Elapsed, again.Out.Trim());
        Assert.Contains("Saved 0 product(s).", again.Out, StringComparison.Ordinal);
    }

    private void Report(string step, TimeSpan time, string detail) =>
        output.WriteLine($"{step,-32} {time.TotalSeconds,8:0.0} s   {detail.ReplaceLineEndings(" | ")}");

    /// <summary>Puts "[de-DE] &lt;source&gt;" in every empty cell of the language; returns the count.</summary>
    private static int FillAll(string source, string target, string language)
    {
        using XLWorkbook wb = new(source);
        IXLWorksheet ws = wb.Worksheet("Translations");
        List<string> headers = ws.Row(1).CellsUsed().Select(c => c.GetString()).ToList();
        int column = headers.IndexOf("Translation: " + language) + 1;
        int sourceColumn = headers.IndexOf("Source Value") + 1;
        int count = 0;
        foreach (IXLRow row in ws.RowsUsed().Skip(1))
        {
            string text = row.Cell(sourceColumn).GetString();
            row.Cell(column).SetValue(text.StartsWith('<') ? text.Replace("<p>", $"<p>[{language}] ", StringComparison.Ordinal) : $"[{language}] {text}");
            count++;
        }

        wb.SaveAs(target);
        return count;
    }

    /// <summary>Creates the catalog unless it already has all products; returns how many products were created.</summary>
    private async Task<int> EnsureCatalogAsync()
    {
        if (await platform.Admin.GetOrDefaultAsync<JsonElement>("api/catalog/catalogs/" + CatalogId) is { ValueKind: JsonValueKind.Object })
        {
            JsonElement count = await platform.Admin.QueryAsync<JsonElement>("api/catalog/listentries", new { catalogId = CatalogId, objectType = "CatalogProduct", searchInChildren = true, take = 0 });
            if (count.GetProperty("totalCount").GetInt32() >= ProductCount)
            {
                return 0;
            }

            await platform.Admin.WriteAsync<JsonElement>(HttpMethod.Delete, "api/catalog/catalogs/" + CatalogId, new { });
        }

        await platform.Admin.WriteAsync<JsonElement>(HttpMethod.Post, "api/catalog/catalogs", new
        {
            id = CatalogId,
            name = "VCST-6666 Performance (10k)",
            isVirtual = false,
            languages = AllLanguages.Select((l, i) => new { catalogId = CatalogId, languageCode = l, isDefault = i == 0, priority = i }).ToArray(),
        });

        for (int c = 0; c < CategoryCount; c++)
        {
            await platform.Admin.WriteAsync<JsonElement>(HttpMethod.Post, "api/catalog/categories", new { id = Category(c), catalogId = CatalogId, code = $"perf-cat-{c:00}", name = $"Category {c:00}", isActive = true });
        }

        var material = new { id = CatalogId + "-material", name = "Material", valueType = "ShortText", multilanguage = true, multivalue = false };
        var features = new { id = CatalogId + "-features", name = "Features", valueType = "ShortText", multilanguage = true, multivalue = true };
        foreach (var p in new[] { material, features })
        {
            await platform.Admin.WriteAsync<JsonElement>(HttpMethod.Post, "api/catalog/properties", new { p.id, p.name, p.valueType, p.multilanguage, p.multivalue, catalogId = CatalogId, type = "Product", dictionary = false, required = false });
        }

        object Value(string propertyId, string propertyName, string text) => new { propertyId, propertyName, valueType = "ShortText", value = text, languageCode = "en-US" };
        object Product(int n) => new
        {
            id = $"{CatalogId}-{n:00000}",
            code = $"PERF-{n:00000}",
            name = $"Cordless drill model {n}",
            catalogId = CatalogId,
            categoryId = Category(n % CategoryCount),
            productType = "Physical",
            isActive = true,
            isBuyable = true,
            localizedName = new { values = new Dictionary<string, string> { ["en-US"] = $"Cordless drill model {n}" } },
            reviews = new object[]
            {
                new { languageCode = "en-US", reviewType = "FullReview", content = $"<p>Model {n}: brushless motor, two speeds and an <strong>LED</strong> work light.</p>" },
                new { languageCode = "en-US", reviewType = "QuickReview", content = $"Compact drill number {n} for everyday jobs." },
            },
            properties = new object[]
            {
                new { material.id, material.name, type = "Product", material.valueType, material.multilanguage, material.multivalue, values = new[] { Value(material.id, material.name, $"Glass-fibre reinforced {n % 7}") } },
                new { features.id, features.name, type = "Product", features.valueType, features.multilanguage, features.multivalue, values = new[] { Value(features.id, features.name, "LED work light"), Value(features.id, features.name, $"Two speeds, {n % 5 + 1} gears") } },
            },
        };

        // batches of 100, 2 at a time (each saved product also queues an indexing job on the platform)
        int[][] batches = Enumerable.Range(1, ProductCount).Chunk(100).ToArray();
        await Parallel.ForEachAsync(batches, new ParallelOptions { MaxDegreeOfParallelism = 2 }, async (batch, ct) =>
            await platform.Admin.WriteAsync<JsonElement>(HttpMethod.Post, "api/catalog/products/batch", batch.Select(Product).ToArray(), ct));
        return ProductCount;
    }

    private static string Category(int c) => string.Create(CultureInfo.InvariantCulture, $"{CatalogId}-cat-{c:00}");
}
