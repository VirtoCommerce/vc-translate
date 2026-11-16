using System.Net;
using System.Text.Json;

using ClosedXML.Excel;

using VirtoCommerce.CatalogTranslation.Client.Tests;
using VirtoCommerce.CatalogTranslation.Core;
using VirtoCommerce.CatalogTranslation.Files;

namespace VirtoCommerce.CatalogTranslation.Cli.Tests;

/// <summary><c>import</c> checkpoint, <c>--resume</c> and <c>--verbose</c> (Phase 5).</summary>
public sealed class ImportResumeTests : IDisposable
{
    private const string Catalog = """
        {"id":"vcst6666-test","name":"VCST-6666 Translation Test",
         "languages":[{"languageCode":"en-US","isDefault":true},{"languageCode":"de-DE","priority":1},{"languageCode":"fr-FR","priority":2}]}
        """;

    private const string ApiKey = "secret-api-key-0123456789";

    private static readonly string[] Languages = ["de-DE", "fr-FR"];

    private readonly string _dir = Path.Combine(Path.GetTempPath(), "vc-translate-resume-" + Guid.NewGuid().ToString("N"));

    public ImportResumeTests() => Directory.CreateDirectory(_dir);

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    /// <summary>While true, looking up SKU-2000 fails with 500 (after retries): the run stops in its second batch.</summary>
    private bool Broken { get; set; }

    private List<string[]> CodeLookups { get; } = [];

    private List<StubRequest> Patches { get; } = [];

    private string FilePath => Path.Combine(_dir, "translated.xlsx");

    private string CheckpointPath => Path.Combine(_dir, "translated.checkpoint.json");

    private string ResultsPath => Path.Combine(_dir, "translated.results.xlsx");

    private Harness Create()
    {
        Harness h = new() { WorkingDirectory = _dir, Now = new DateTimeOffset(2026, 11, 9, 12, 0, 0, TimeSpan.Zero) };
        h.Env["VC_URL"] = "https://admin.example.com";
        h.Env["VC_API_KEY"] = ApiKey;
        h.Platform = r =>
        {
            if (r.Method == HttpMethod.Patch)
            {
                Patches.Add(r);
                return StubHandler.Status(HttpStatusCode.NoContent);
            }

            switch (r.Path)
            {
                case "/api/platform/security/currentuser":
                    return StubHandler.Json("{\"userName\":\"admin\",\"isAdministrator\":true}");
                case "/api/catalog/catalogs/vcst6666-test":
                    return StubHandler.Json(Catalog);
                case "/api/catalog/vcst6666-test/products-by-codes":
                    string[] codes = JsonSerializer.Deserialize<string[]>(r.Body!)!;
                    CodeLookups.Add(codes);
                    if (Broken && codes.Contains("SKU-2000"))
                    {
                        return StubHandler.Status(HttpStatusCode.InternalServerError);
                    }

                    return StubHandler.Json(codes.Contains("SKU-1042") ? "[{\"id\":\"p1042\",\"code\":\"SKU-1042\"}]" : "[]");
                case "/api/catalog/products/plenty":
                    return StubHandler.Json(ProductFixtures.Json(ProductFixtures.Drill()));
                default:
                    return StubHandler.Status(HttpStatusCode.NotFound);
            }
        };
        return h;
    }

    private static ExportRow Row(string code, string field, string source, string? de = null, string? fr = null, string? digest = null) => new()
    {
        ProductCode = code,
        ProductId = code == "SKU-1042" ? "p1042" : "p" + code,
        ProductName = "Cordless drill 18V",
        CategoryPath = "Tools/Drills",
        Field = FieldKey.Parse(field),
        SourceLanguage = "en-US",
        SourceValue = source,
        SourceDigest = digest ?? SourceDigest.Compute(source),
        Translations = [new("de-DE", de), new("fr-FR", fr)],
    };

    private void WriteFile(params ExportRow[] rows)
    {
        using FileStream stream = File.Create(FilePath);
        XlsxExportWriter.Write(stream, rows, Languages, new ExportInfo
        {
            PlatformUrl = new Uri("https://admin.example.com/"),
            CatalogId = "vcst6666-test",
            CatalogName = "VCST-6666 Translation Test",
            SourceLanguage = "en-US",
            TargetLanguages = Languages,
            Selection = "--catalog vcst6666-test",
            ExportedAt = new DateTimeOffset(2026, 11, 9, 9, 46, 0, TimeSpan.Zero),
            ExportedBy = "admin",
            ToolVersion = "t",
        });
    }

    private void WriteTwoProducts() => WriteFile(
        Row("SKU-1042", "name", "Cordless drill 18V", fr: "Perceuse sans fil 18V"),
        Row("SKU-2000", "name", "Hammer", de: "Hammer"));

    private static List<string[]> Sheet(string path, string sheet)
    {
        using XLWorkbook wb = new(path);
        IXLWorksheet ws = wb.Worksheet(sheet);
        int columns = ws.Row(1).CellsUsed().Count();
        return ws.RowsUsed().Select(r => Enumerable.Range(1, Math.Max(columns, 2)).Select(c => r.Cell(c).GetString()).ToArray()).ToList();
    }

    [Fact]
    public async Task Interrupted_import_keeps_a_checkpoint_of_the_finished_batches()
    {
        WriteTwoProducts();
        Broken = true;
        Harness h = Create();

        Assert.Equal(Commands.Fatal, await h.Run("import", "translated.xlsx", "--batch-size", "1"));

        Assert.Single(Patches);
        Assert.False(File.Exists(ResultsPath));
        Assert.Contains("1 of 2 products are finished and recorded in", h.Error.ToString(), StringComparison.Ordinal);
        Assert.Contains("--resume", h.Error.ToString(), StringComparison.Ordinal);

        ImportCheckpoint checkpoint = ImportCheckpoint.Load(CheckpointPath)!;
        Assert.Equal(ImportCheckpoint.Hash(FilePath), checkpoint.FileSha256);
        Assert.Equal("vcst6666-test", checkpoint.CatalogId);
        CheckpointProduct done = Assert.Single(checkpoint.Products);
        Assert.Equal(("SKU-1042", CheckpointProduct.Saved), (done.Code, done.Status));
        Assert.Equal(RowAction.Apply, done.Rows.Single().Languages.Single(l => l.Language == "fr-FR").Action);
    }

    [Fact]
    public async Task Resume_skips_finished_products_and_reports_the_whole_file()
    {
        WriteTwoProducts();
        Broken = true;
        await Create().Run("import", "translated.xlsx", "--batch-size", "1");
        Broken = false;
        Patches.Clear();
        CodeLookups.Clear();
        Harness h = Create();

        Assert.Equal(ImportCommand.Rejected, await h.Run("import", "translated.xlsx", "--batch-size", "1", "--resume"));

        Assert.Empty(Patches);
        Assert.DoesNotContain(CodeLookups, c => c.Contains("SKU-1042"));
        Assert.Contains("Resuming: 1 of 2 products were finished by the interrupted run", h.Out.ToString(), StringComparison.Ordinal);
        Assert.Contains("Saved 1 product(s).", h.Out.ToString(), StringComparison.Ordinal);
        Assert.False(File.Exists(CheckpointPath));

        List<string[]> rows = Sheet(ResultsPath, "Results");
        Assert.Equal(["SKU-1042", "SKU-2000"], rows.Skip(1).Select(r => r[0]));
        Assert.Equal("Applied", rows[1][15]);
        Assert.Equal("Error", rows[2][13]);
        Assert.Contains(Sheet(ResultsPath, "Summary"), r => r[0] == "Resumed" && r[1].StartsWith("1 product(s)", StringComparison.Ordinal));
        Assert.Contains(Sheet(ResultsPath, "Summary"), r => r[0] == "Products Saved" && r[1] == "1");
    }

    [Fact]
    public async Task A_left_over_checkpoint_needs_resume_or_deleting()
    {
        WriteTwoProducts();
        Broken = true;
        await Create().Run("import", "translated.xlsx", "--batch-size", "1");
        Broken = false;
        Patches.Clear();
        Harness h = Create();

        Assert.Equal(Commands.Fatal, await h.Run("import", "translated.xlsx"));

        Assert.Empty(Patches);
        Assert.Contains("left from an interrupted import", h.Error.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Changed_file_cannot_resume()
    {
        WriteTwoProducts();
        Broken = true;
        await Create().Run("import", "translated.xlsx", "--batch-size", "1");
        WriteFile(Row("SKU-1042", "name", "Cordless drill 18V", fr: "Autre"));
        Harness h = Create();

        Assert.Equal(Commands.Fatal, await h.Run("import", "translated.xlsx", "--resume"));

        Assert.Contains("changed after the interrupted import", h.Error.ToString(), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(new[] { "--resume" }, "nothing to resume")]
    [InlineData(new[] { "--resume", "--dry-run" }, "--resume can't be combined with --dry-run")]
    public async Task Resume_errors(string[] extra, string message)
    {
        WriteTwoProducts();
        Harness h = Create();

        Assert.Equal(Commands.Fatal, await h.Run(["import", "translated.xlsx", .. extra]));

        Assert.Contains(message, h.Error.ToString(), StringComparison.Ordinal);
        Assert.Empty(Patches);
    }

    [Fact]
    public async Task Finished_and_dry_runs_leave_no_checkpoint()
    {
        WriteTwoProducts();

        Assert.Equal(ImportCommand.Rejected, await Create().Run("import", "translated.xlsx", "--dry-run", "--batch-size", "1"));
        Assert.False(File.Exists(CheckpointPath));

        Assert.Equal(ImportCommand.Rejected, await Create().Run("import", "translated.xlsx", "--batch-size", "1"));
        Assert.False(File.Exists(CheckpointPath));
        Assert.Single(Patches);
    }

    [Fact]
    public async Task Verbose_logs_requests_batches_and_decisions_without_the_key()
    {
        WriteTwoProducts();
        Harness h = Create();

        Assert.Equal(ImportCommand.Rejected, await h.Run("import", "translated.xlsx", "--verbose"));

        string logPath = Path.Combine(_dir, "translated.log");
        Assert.Contains("Log: " + logPath, h.Out.ToString(), StringComparison.Ordinal);
        string log = await File.ReadAllTextAsync(logPath);
        Assert.Contains("2026-11-09T12:00:00.000Z vc-translate 9.9.9-test import translated.xlsx: 2 rows", log, StringComparison.Ordinal);
        Assert.Contains("GET api/platform/security/currentuser -> 200", log, StringComparison.Ordinal);
        Assert.Contains("PATCH api/catalog/products/p1042 -> 204", log, StringComparison.Ordinal);
        Assert.Contains("batch 1/1: 2 products, 1 to save, 1 saved, 0 failed", log, StringComparison.Ordinal);
        Assert.Contains("row 2 SKU-1042 name fr-FR: Applied", log, StringComparison.Ordinal);
        Assert.Contains("row 3 SKU-2000 name de-DE: Error", log, StringComparison.Ordinal);
        Assert.DoesNotContain(ApiKey, log, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Verbose_logs_each_accept_stale_override()
    {
        WriteFile(Row("SKU-1042", "name", "Cordless drill 18V", fr: "Perceuse", digest: SourceDigest.Compute("Old")));
        Harness h = Create();

        Assert.Equal(0, await h.Run("import", "translated.xlsx", "--accept-stale", "--verbose"));

        string log = await File.ReadAllTextAsync(Path.Combine(_dir, "translated.log"));
        Assert.Contains("accept-stale override: row 2 SKU-1042 name fr-FR: source changed after export; applied because of --accept-stale.", log, StringComparison.Ordinal);
        Assert.Contains("row 2 SKU-1042 name fr-FR: Applied (stale, accepted)", log, StringComparison.Ordinal);
    }
}
