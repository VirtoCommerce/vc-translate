using System.Net;
using System.Text.Json;

using ClosedXML.Excel;

using VirtoCommerce.CatalogTranslation.Client.Tests;
using VirtoCommerce.CatalogTranslation.Core;
using VirtoCommerce.CatalogTranslation.Files;

namespace VirtoCommerce.CatalogTranslation.Cli.Tests;

/// <summary><c>import</c> end to end against a stub platform holding the seeded SKU-1042 (AC5–AC9).</summary>
public sealed class ImportCommandTests : IDisposable
{
    private const string Catalog = """
        {"id":"vcst6666-test","name":"VCST-6666 Translation Test",
         "languages":[{"languageCode":"en-US","isDefault":true},{"languageCode":"de-DE","priority":1},{"languageCode":"fr-FR","priority":2}]}
        """;

    private static readonly string[] Languages = ["de-DE", "fr-FR"];

    private readonly string _dir = Path.Combine(Path.GetTempPath(), "vc-translate-importcmd-" + Guid.NewGuid().ToString("N"));

    public ImportCommandTests() => Directory.CreateDirectory(_dir);

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    private string Admin { get; set; } = "{\"userName\":\"admin\",\"isAdministrator\":true}";

    private Func<StubRequest, HttpResponseMessage?> WriteResponse { get; set; } = _ => StubHandler.Status(HttpStatusCode.NoContent);

    private Harness Create()
    {
        Harness h = new() { WorkingDirectory = _dir, Now = new DateTimeOffset(2026, 11, 9, 12, 0, 0, TimeSpan.Zero) };
        h.Env["VC_URL"] = "https://admin.example.com";
        h.Env["VC_API_KEY"] = "k";
        h.Platform = r => r.Method == HttpMethod.Patch ? WriteResponse(r)! : r.Path switch
        {
            "/api/platform/security/currentuser" => StubHandler.Json(Admin),
            "/api/catalog/catalogs/vcst6666-test" => StubHandler.Json(Catalog),
            "/api/catalog/catalogs/search" => StubHandler.Json($"{{\"totalCount\":1,\"results\":[{Catalog}]}}"),
            "/api/catalog/vcst6666-test/products-by-codes" => StubHandler.Json(JsonSerializer.Deserialize<string[]>(r.Body!)!.Contains("SKU-1042")
                ? "[{\"id\":\"p1042\",\"code\":\"SKU-1042\"}]"
                : "[]"),
            "/api/catalog/products/plenty" => StubHandler.Json(ProductFixtures.Json(ProductFixtures.Drill())),
            _ => StubHandler.Status(HttpStatusCode.NotFound),
        };
        return h;
    }

    private static ExportRow Row(string field, string source, string? de = null, string? fr = null, string? digest = null) => new()
    {
        ProductCode = "SKU-1042",
        ProductId = "p1042",
        ProductName = "Cordless drill 18V",
        CategoryPath = "Tools/Drills",
        Field = FieldKey.Parse(field),
        SourceLanguage = "en-US",
        SourceValue = source,
        SourceDigest = digest ?? SourceDigest.Compute(source),
        Translations = [new("de-DE", de), new("fr-FR", fr)],
    };

    /// <summary>The exported file after the translator filled it.</summary>
    private string Translated(IReadOnlyList<ExportRow> rows, string catalogId = "vcst6666-test", DateTimeOffset? exportedAt = null, string? formatVersion = null)
    {
        string path = Path.Combine(_dir, "translated.xlsx");
        using FileStream stream = File.Create(path);
        XlsxExportWriter.Write(stream, rows, Languages, new ExportInfo
        {
            PlatformUrl = new Uri("https://admin.example.com/"),
            CatalogId = catalogId,
            CatalogName = "VCST-6666 Translation Test",
            SourceLanguage = "en-US",
            TargetLanguages = Languages,
            Selection = "--catalog vcst6666-test",
            ExportedAt = exportedAt ?? new DateTimeOffset(2026, 11, 9, 9, 46, 0, TimeSpan.Zero),
            ExportedBy = "admin",
            ToolVersion = "t",
            FormatVersion = formatVersion ?? ExportInfo.CurrentFormatVersion,
        });
        return path;
    }

    private static readonly ExportRow[] Filled =
    [
        Row("name", "Cordless drill 18V", fr: "Perceuse sans fil 18V"),
        Row("description:QuickReview", "Compact 18V drill", de: "Kompakt"),
        Row("property:Material", "Glass-fibre reinforced", de: "[DELETE]"),
        Row("property:Features[1]", "LED work light"),
    ];

    private static List<string[]> Results(string path)
    {
        using XLWorkbook wb = new(path);
        IXLWorksheet ws = wb.Worksheet("Results");
        int columns = ws.Row(1).CellsUsed().Count();
        return ws.RowsUsed().Select(r => Enumerable.Range(1, columns).Select(c => r.Cell(c).GetString()).ToArray()).ToList();
    }

    private string ResultsPath => Path.Combine(_dir, "translated.results.xlsx");

    [Fact]
    public async Task Dry_run_writes_only_the_results_workbook()
    {
        Translated(Filled);
        List<StubRequest> patches = [];
        WriteResponse = r =>
        {
            patches.Add(r);
            return StubHandler.Status(HttpStatusCode.NoContent);
        };
        Harness h = Create();

        Assert.Equal(0, await h.Run("import", "translated.xlsx", "--dry-run"));

        Assert.Empty(patches);
        List<string[]> rows = Results(ResultsPath);
        Assert.Equal(["Action: de-DE", "Message: de-DE", "Action: fr-FR", "Message: fr-FR"], rows[0][13..]);
        Assert.Equal(["Unchanged", "Applied"], new[] { rows[1][13], rows[1][15] });
        Assert.Equal(["Applied", "Deleted", "Unchanged"], rows.Skip(2).Select(r => r[13]));
        Assert.Contains("de-DE: 1 Applied, 2 Unchanged, 1 Deleted", h.Out.ToString(), StringComparison.Ordinal);
        Assert.Contains("Dry run: 1 product(s) would be saved; nothing was written.", h.Out.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Import_saves_one_patch_with_the_merged_changes()
    {
        Translated(Filled);
        List<StubRequest> patches = [];
        WriteResponse = r =>
        {
            patches.Add(r);
            return StubHandler.Status(HttpStatusCode.NoContent);
        };
        Harness h = Create();

        Assert.Equal(0, await h.Run("import", "translated.xlsx"));

        StubRequest patch = Assert.Single(patches);
        Assert.Equal("/api/catalog/products/p1042", patch.Path);
        string[] ops = JsonDocument.Parse(patch.Body!).RootElement.EnumerateArray()
            .Select(o => $"{o.GetProperty("op").GetString()} {o.GetProperty("path").GetString()}").ToArray();
        Assert.Equal(
            [
                "replace /id", "replace /variations",
                "add /localizedName/values/fr-FR",
                "test /reviews", "add /reviews/-",
                "test /properties/1/name", "replace /properties/1/values",  // the fixture values have no ids to pin
            ],
            ops);
        Assert.Contains("Saved 1 product(s).", h.Out.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Nothing_to_change_saves_nothing()
    {
        Translated([Row("name", "Cordless drill 18V", de: "Akku-Bohrschrauber 18V"), Row("property:Material", "Glass-fibre reinforced")]);
        int patches = 0;
        WriteResponse = _ =>
        {
            patches++;
            return StubHandler.Status(HttpStatusCode.NoContent);
        };
        Harness h = Create();

        Assert.Equal(0, await h.Run("import", "translated.xlsx"));

        Assert.Equal(0, patches);
        Assert.Contains("de-DE: 2 Unchanged", h.Out.ToString(), StringComparison.Ordinal);
        Assert.Contains("Saved 0 product(s).", h.Out.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Changed_source_is_stale_and_exit_code_2()
    {
        Translated([Row("name", "Cordless drill 18V", de: "Neu", digest: SourceDigest.Compute("Old source"))]);
        int patches = 0;
        WriteResponse = _ =>
        {
            patches++;
            return StubHandler.Status(HttpStatusCode.NoContent);
        };
        Harness h = Create();

        Assert.Equal(ImportCommand.Rejected, await h.Run("import", "translated.xlsx"));

        Assert.Equal(0, patches);
        Assert.Equal("Stale", Results(ResultsPath)[1][13]);
    }

    [Fact]
    public async Task Accept_stale_applies_and_logs_each_override()
    {
        Translated([Row("name", "Cordless drill 18V", de: "Neu", digest: SourceDigest.Compute("Old source"))]);
        Harness h = Create();

        Assert.Equal(0, await h.Run("import", "translated.xlsx", "--accept-stale"));

        Assert.Contains("note: row 2 SKU-1042 name de-DE: source changed after export; applied because of --accept-stale.", h.Error.ToString(), StringComparison.Ordinal);
        Assert.Equal("Applied", Results(ResultsPath)[1][13]);
    }

    [Fact]
    public async Task Without_catalog_update_import_stops_before_writing()
    {
        Translated(Filled);
        Admin = "{\"userName\":\"translator\",\"permissions\":[\"catalog:read\"]}";
        int patches = 0;
        WriteResponse = _ =>
        {
            patches++;
            return StubHandler.Status(HttpStatusCode.NoContent);
        };
        Harness h = Create();

        Assert.Equal(1, await h.Run("import", "translated.xlsx"));
        Assert.Contains("translator lacks the catalog:update permission; nothing was written.", h.Error.ToString(), StringComparison.Ordinal);
        Assert.False(File.Exists(ResultsPath));

        Assert.Equal(0, await h.Run("import", "translated.xlsx", "--dry-run"));
        Assert.Equal(0, patches);
    }

    [Fact]
    public async Task Failed_save_turns_the_products_writes_into_errors()
    {
        Translated(Filled);
        WriteResponse = _ => StubHandler.Status(HttpStatusCode.BadRequest, "{\"x\":[\"The current value 'a' at path 'b' is not equal to the test value 'c'.\"]}");
        Harness h = Create();

        Assert.Equal(ImportCommand.Rejected, await h.Run("import", "translated.xlsx"));

        List<string[]> rows = Results(ResultsPath);
        Assert.Equal(("Error", "Not saved: the product changed in the catalog while importing. Run the import again."), (rows[2][13], rows[2][14]));
        Assert.Equal("Unchanged", rows[4][13]);
        Assert.Contains("Saved 0 product(s); 1 failed.", h.Out.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Unknown_product_is_an_error_row()
    {
        ExportRow unknown = new()
        {
            ProductCode = "SKU-NOPE",
            ProductId = "x",
            ProductName = "x",
            Field = FieldKey.Name,
            SourceLanguage = "en-US",
            SourceValue = "x",
            SourceDigest = SourceDigest.Compute("x"),
            Translations = [new("de-DE", "y"), new("fr-FR", null)],
        };
        Translated([unknown, .. Filled]);
        Harness h = Create();

        Assert.Equal(ImportCommand.Rejected, await h.Run("import", "translated.xlsx"));

        Assert.Equal(("Error", "Unknown product code 'SKU-NOPE'."), (Results(ResultsPath)[1][13], Results(ResultsPath)[1][14]));
    }

    [Fact]
    public async Task Catalog_must_match_the_export_info()
    {
        Translated(Filled, catalogId: "other-catalog");
        Harness h = Create();

        Assert.Equal(1, await h.Run("import", "translated.xlsx", "--catalog", "vcst6666-test"));
        Assert.Contains("exported from catalog other-catalog, not vcst6666-test; nothing was written", h.Error.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Csv_needs_catalog()
    {
        string csv = Path.Combine(_dir, "t.csv");
        using (FileStream stream = File.Create(csv))
        {
            CsvExportWriter.Write(stream, Filled, Languages);
        }

        Harness h = Create();

        Assert.Equal(1, await h.Run("import", "t.csv", "--dry-run"));
        Assert.Contains("pass --catalog", h.Error.ToString(), StringComparison.Ordinal);
        Assert.Equal(0, await h.Run("import", "t.csv", "--dry-run", "--catalog", "vcst6666-test"));
        Assert.Contains("warning: CSV has no Export Info", h.Error.ToString(), StringComparison.Ordinal);
        Assert.True(File.Exists(Path.Combine(_dir, "t.results.xlsx")));
    }

    [Fact]
    public async Task Old_file_and_other_platform_warn()
    {
        Translated(Filled, exportedAt: new DateTimeOffset(2026, 9, 1, 0, 0, 0, TimeSpan.Zero));
        Harness h = Create();
        h.Env["VC_URL"] = "https://staging.example.com";

        Assert.Equal(0, await h.Run("import", "translated.xlsx", "--dry-run"));

        Assert.Contains("exported 69 days ago", h.Error.ToString(), StringComparison.Ordinal);
        Assert.Contains("exported from https://admin.example.com/, not https://staging.example.com/", h.Error.ToString(), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(new[] { "missing.xlsx" }, "doesn't exist")]
    [InlineData(new[] { "translated.xlsx", "--batch-size", "0" }, "--batch-size must be between 1 and 200")]
    public async Task Fatal_input_errors(string[] args, string message)
    {
        Translated(Filled);
        Harness h = Create();

        Assert.Equal(1, await h.Run(["import", .. args]));
        Assert.Contains(message, h.Error.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Unknown_format_version_is_fatal()
    {
        Translated(Filled, formatVersion: "2");
        Harness h = Create();

        Assert.Equal(1, await h.Run("import", "translated.xlsx"));
        Assert.Contains("format version 2", h.Error.ToString(), StringComparison.Ordinal);
    }
}
