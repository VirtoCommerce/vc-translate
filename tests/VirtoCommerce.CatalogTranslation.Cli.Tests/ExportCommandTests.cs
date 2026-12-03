using System.Net;
using System.Text;
using System.Text.Json;

using ClosedXML.Excel;

using VirtoCommerce.CatalogTranslation.Client;
using VirtoCommerce.CatalogTranslation.Client.Tests;

namespace VirtoCommerce.CatalogTranslation.Cli.Tests;

/// <summary>Runs <c>export</c> end to end against a stub platform with the seeded test catalog's shape.</summary>
public sealed class ExportCommandTests : IDisposable
{
    private const string Catalog = """
        {"id":"vcst6666-test","name":"VCST-6666 Translation Test",
         "languages":[{"languageCode":"en-US","isDefault":true,"priority":0},{"languageCode":"de-DE","priority":1},{"languageCode":"fr-FR","priority":2}]}
        """;

    private static readonly object[] CategoryEntries =
    [
        new { id = "tools", code = "tools", name = "Tools", outline = new[] { "vcst6666-test", "tools" }, path = new[] { "Cat", "Tools" } },
        new { id = "drills", code = "drills", name = "Drills", outline = new[] { "vcst6666-test", "tools", "drills" }, path = new[] { "Cat", "Tools", "Drills" } },
        new { id = "garden", code = "garden", name = "Garden", outline = new[] { "vcst6666-test", "garden" }, path = new[] { "Cat", "Garden" } },
    ];

    private static readonly Dictionary<string, object> Products = new()
    {
        ["p1042"] = ProductFixtures.Drill(),
        ["p1042b"] = ProductFixtures.Variation(),
        ["p1043"] = ProductFixtures.Product("p1043", "SKU-1043", "Hammer drill", localizedName: new() { ["en-US"] = "Hammer drill", ["de-DE"] = "Schlagbohrer", ["fr-FR"] = "Perceuse à percussion" }),
        ["p3001"] = ProductFixtures.Product("p3001", "SKU-3001", "Garden hose", categoryId: "garden"),
    };

    private readonly string _dir = Path.Combine(Path.GetTempPath(), "vc-translate-export-" + Guid.NewGuid().ToString("N"));

    public ExportCommandTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        if (Directory.Exists(_dir))
        {
            Directory.Delete(_dir, recursive: true);
        }
    }

    private Harness Create(string permissions = "{\"userName\":\"admin\",\"isAdministrator\":true}")
    {
        Harness h = new() { WorkingDirectory = _dir };
        h.Env["VC_URL"] = "https://admin.example.com";
        h.Env["VC_API_KEY"] = "k";
        h.Platform = r => Respond(r, permissions);
        return h;
    }

    private static HttpResponseMessage Respond(StubRequest r, string permissions)
    {
        switch (r.Path)
        {
            case "/api/platform/security/currentuser":
                return StubHandler.Json(permissions);
            case "/api/catalog/catalogs/vcst6666-test":
                return StubHandler.Json(Catalog);
            case "/api/catalog/catalogs/search":
                return StubHandler.Json($"{{\"totalCount\":1,\"results\":[{Catalog}]}}");
            case "/api/catalog/listentries":
                JsonElement body = JsonDocument.Parse(r.Body!).RootElement;
                if (body.GetProperty("objectType").GetString() == "Category")
                {
                    return StubHandler.Json(JsonSerializer.Serialize(new { totalCount = CategoryEntries.Length, results = CategoryEntries }));
                }

                bool variations = body.GetProperty("searchInVariations").GetBoolean();
                string[] ids = body.TryGetProperty("categoryIds", out JsonElement cats)
                    ? cats.EnumerateArray().Any(c => c.GetString() == "garden") ? ["p3001"] : ["p1042", "p1043"]
                    : ["p1042", "p1043", "p3001"];
                if (variations && ids.Contains("p1042"))
                {
                    ids = [.. ids, "p1042b"];
                }

                return StubHandler.Json(JsonSerializer.Serialize(new { totalCount = ids.Length, results = ids.Select(id => new { id }) }));
            case "/api/catalog/vcst6666-test/products-by-codes":
                string[] codes = JsonSerializer.Deserialize<string[]>(r.Body!)!;
                return StubHandler.Json(ProductFixtures.Json(Products.Values.Where(p => codes.Contains(JsonSerializer.SerializeToElement(p).GetProperty("code").GetString())).ToArray()));
            case "/api/catalog/products/plenty":
                string[] wanted = JsonSerializer.Deserialize<string[]>(r.Body!)!;
                return StubHandler.Json(ProductFixtures.Json(wanted.Where(Products.ContainsKey).Select(id => Products[id]).ToArray()));
            default:
                return StubHandler.Status(HttpStatusCode.NotFound);
        }
    }

    private static List<string[]> Rows(string path)
    {
        using XLWorkbook wb = new(path);
        IXLWorksheet ws = wb.Worksheet("Translations");
        int columns = ws.Row(1).CellsUsed().Count();
        return ws.RowsUsed().Select(r => Enumerable.Range(1, columns).Select(c => r.Cell(c).GetString()).ToArray()).ToList();
    }

    private static Dictionary<string, string> Info(string path)
    {
        using XLWorkbook wb = new(path);
        return wb.Worksheet("Export Info").RowsUsed().Skip(1).ToDictionary(r => r.Cell(1).GetString(), r => r.Cell(2).GetString());
    }

    private string Single(string pattern) => Assert.Single(Directory.GetFiles(_dir, pattern));

    [Fact]
    public async Task Whole_catalog_export_has_a_row_per_product_and_field_with_current_values()
    {
        Harness h = Create();

        Assert.Equal(0, await h.Run("export", "--catalog", "vcst6666-test"));

        string file = Single("*.xlsx");
        Assert.Equal("VCST-6666-Translation-Test_20261109-0946.xlsx", Path.GetFileName(file));
        List<string[]> rows = Rows(file);
        Assert.Equal(["Translation: de-DE", "Translation: fr-FR"], rows[0][9..11]);
        Assert.Equal(
            [
                "SKU-3001 name",
                "SKU-1042 name", "SKU-1042 description:FullReview", "SKU-1042 description:QuickReview",
                "SKU-1042 property:Features[1]", "SKU-1042 property:Features[2]", "SKU-1042 property:Material",
                "SKU-1043 name",
            ],
            rows.Skip(1).Select(r => $"{r[0]} {r[4]}"));
        string[] material = rows.Single(r => r[4] == "property:Material");
        Assert.Equal(("Glass-fibre reinforced", "Glasfaserverstärkt", "Translated", "Missing"), (material[7], material[9], material[11], material[12]));
        Assert.Equal("Perceuse à percussion", rows.Single(r => r[0] == "SKU-1043")[10]);

        Dictionary<string, string> info = Info(file);
        Assert.Equal("vcst6666-test", info["Catalog Id"]);
        Assert.Equal("--catalog vcst6666-test", info["Selection"]);
        Assert.Equal("admin", info["Exported By"]);
        Assert.Equal("9.9.9-test", info["Tool Version"]);
        Assert.Equal("8", info["Row Count"]);
        Assert.Equal("3", info["Product Count"]);
        Assert.Contains("Selected 3 products from VCST-6666 Translation Test.", h.Out.ToString(), StringComparison.Ordinal);
        Assert.Contains("Wrote 8 rows (de-DE, fr-FR) to ", h.Out.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Category_with_subcategories_and_variations()
    {
        Harness h = Create();

        Assert.Equal(0, await h.Run("export", "--catalog", "VCST-6666 Translation Test", "--category", "Tools", "--include-subcategories", "--include-variations", "--fields", "name"));

        string file = Single("*.xlsx");
        Assert.Equal("VCST-6666-Translation-Test_tools_20261109-0946.xlsx", Path.GetFileName(file));
        Assert.Equal(["SKU-1042", "SKU-1042-B", "SKU-1043"], Rows(file).Skip(1).Select(r => r[0]));
        Assert.Contains("(1 variation)", h.Out.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Status_missing_and_language_selection()
    {
        Harness h = Create();

        Assert.Equal(0, await h.Run("export", "--catalog", "vcst6666-test", "--languages", "de-DE", "--status", "missing"));

        List<string[]> rows = Rows(Single("*.xlsx"));
        Assert.Equal(["Translation: de-DE", "Status: de-DE", "Target Digest: de-DE"], rows[0][9..]);
        Assert.DoesNotContain(rows, r => r[4] == "property:Material" || (r[0] == "SKU-1043" && r[4] == "name"));
        Assert.All(rows.Skip(1), r => Assert.Equal("Missing", r[10]));
    }

    [Fact]
    public async Task Sku_file_with_unknown_codes_warns()
    {
        Harness h = Create();
        await File.WriteAllTextAsync(Path.Combine(_dir, "skus.txt"), "# list\nSKU-1043\nSKU-9999, SKU-3001\n\n");

        Assert.Equal(0, await h.Run("export", "--catalog", "vcst6666-test", "--sku-file", "skus.txt", "--sku", "NOPE"));

        Assert.Equal(["SKU-3001", "SKU-1043"], Rows(Single("*.xlsx")).Skip(1).Select(r => r[0]).Distinct());
        Assert.Contains("warning: SKU SKU-9999 isn't in catalog vcst6666-test; skipped.", h.Error.ToString(), StringComparison.Ordinal);
        Assert.Contains("warning: SKU NOPE isn't in catalog vcst6666-test; skipped.", h.Error.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Exclude_category()
    {
        Harness h = Create();

        Assert.Equal(0, await h.Run("export", "--catalog", "vcst6666-test", "--exclude-category", "tools"));

        Assert.Equal(["SKU-3001"], Rows(Single("*.xlsx")).Skip(1).Select(r => r[0]));
        Assert.Contains("2 left out by --exclude-category", h.Out.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Split_by_language_writes_one_file_per_language()
    {
        Harness h = Create();

        Assert.Equal(0, await h.Run("export", "--catalog", "vcst6666-test", "--split-by-language", "-o", "out"));

        string[] files = Directory.GetFiles(Path.Combine(_dir, "out")).Select(Path.GetFileName).Order().ToArray()!;
        Assert.Equal(["VCST-6666-Translation-Test_20261109-0946_de-DE.xlsx", "VCST-6666-Translation-Test_20261109-0946_fr-FR.xlsx"], files);
        Assert.Equal("Translation: fr-FR", Rows(Path.Combine(_dir, "out", files[1]))[0][9]);
    }

    [Fact]
    public async Task Csv_format()
    {
        Harness h = Create();

        Assert.Equal(0, await h.Run("export", "--catalog", "vcst6666-test", "--format", "csv", "-o", "export.csv"));

        string text = Encoding.UTF8.GetString(await File.ReadAllBytesAsync(Path.Combine(_dir, "export.csv")));
        Assert.StartsWith("﻿Product Code,", text, StringComparison.Ordinal);
        Assert.Contains("SKU-1042,p1042,Cordless drill 18V,Tools/Drills,name,Text,en-US,Cordless drill 18V,", text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Existing_file_needs_force()
    {
        Harness h = Create();

        Assert.Equal(0, await h.Run("export", "--catalog", "vcst6666-test", "-o", "a.xlsx"));
        Assert.Equal(1, await h.Run("export", "--catalog", "vcst6666-test", "-o", "a.xlsx"));
        Assert.Contains("already exists. Use --force", h.Error.ToString(), StringComparison.Ordinal);
        Assert.Equal(0, await h.Run("export", "--catalog", "vcst6666-test", "-o", "a.xlsx", "--force"));
    }

    [Theory]
    [InlineData(new[] { "--languages", "en-US" }, "default (source) language")]
    [InlineData(new[] { "--languages", "es-ES" }, "isn't a language of this catalog")]
    [InlineData(new[] { "--category", "Kitchen" }, "No category 'Kitchen'")]
    [InlineData(new[] { "--include-subcategories" }, "--include-subcategories needs --category")]
    [InlineData(new[] { "--fields", "seo" }, "Unknown field group 'seo'")]
    [InlineData(new[] { "--sku-file", "missing.txt" }, "doesn't exist")]
    [InlineData(new[] { "-o", "x.csv" }, "doesn't match --format xlsx")]
    public async Task Bad_options_fail_with_a_message(string[] extra, string message)
    {
        Harness h = Create();

        Assert.Equal(1, await h.Run(["export", "--catalog", "vcst6666-test", .. extra]));

        Assert.Contains(message, h.Error.ToString(), StringComparison.Ordinal);
        Assert.Empty(Directory.GetFiles(_dir));
    }

    [Fact]
    public async Task Needs_catalog_read()
    {
        Harness h = Create("{\"userName\":\"nobody\",\"permissions\":[\"catalog:access\"]}");

        Assert.Equal(1, await h.Run("export", "--catalog", "vcst6666-test"));
        Assert.Contains("nobody lacks the catalog:read permission", h.Error.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Invalid_status_value_is_a_parse_error()
    {
        Harness h = Create();

        Assert.NotEqual(0, await h.Run("export", "--catalog", "vcst6666-test", "--status", "outdated"));
    }

    [Theory]
    [InlineData("VCST-6666 Translation Test", "VCST-6666-Translation-Test")]
    [InlineData("  B2B Demo / Catalog ä ", "B2B-Demo-Catalog")]
    [InlineData("äöü", "catalog")]
    public void Slug(string name, string slug)
    {
        Assert.Equal(slug, ExportCommand.Slug(name));
    }

    [Fact]
    public void Describe_selection_drops_connection_and_output_options()
    {
        Assert.Equal(
            "--catalog \"My catalog\" --category tools --include-variations",
            ExportCommand.DescribeSelection(["export", "--catalog", "My catalog", "--url", "https://x", "--category", "tools", "-o", "f.xlsx", "--include-variations", "--force"]));
    }

    [Fact]
    public void Output_path_rules()
    {
        CliEnvironment env = new()
        {
            Out = TextWriter.Null,
            Error = TextWriter.Null,
            GetEnvironmentVariable = _ => null,
            Secrets = new FakeSecrets(),
            Settings = new FakeSettings(),
            ReadSecret = _ => null,
            WorkingDirectory = _dir,
        };
        CatalogInfo info = new("c", "My Catalog", false, new Core.CatalogLanguages("en-US", ["de-DE"]));
        DateTimeOffset now = new(2026, 1, 2, 3, 4, 0, TimeSpan.Zero);

        Assert.Equal(Path.Combine(_dir, "My-Catalog_20260102-0304.xlsx"), ExportCommand.OutputPath(env, null, info, [], now, ".xlsx"));
        Assert.Equal(Path.Combine(_dir, "sub", "My-Catalog_20260102-0304.csv"), ExportCommand.OutputPath(env, "sub", info, [], now, ".csv"));
        Assert.Equal(Path.Combine(_dir, "f.XLSX"), ExportCommand.OutputPath(env, "f.XLSX", info, [], now, ".xlsx"));
        Assert.Equal(Path.Combine(_dir, "a", "b_de-DE.xlsx"), ExportCommand.InsertSuffix(Path.Combine(_dir, "a", "b.xlsx"), "_de-DE"));
    }

    [Fact]
    public async Task Verbose_writes_a_log_next_to_the_output()
    {
        Harness h = Create();

        Assert.Equal(0, await h.Run("export", "--catalog", "vcst6666-test", "--verbose", "-o", "out.xlsx"));

        string log = await File.ReadAllTextAsync(Path.Combine(_dir, "out.log"));
        Assert.Contains("Z vc-translate 9.9.9-test export --catalog vcst6666-test" + Environment.NewLine, log, StringComparison.Ordinal);
        Assert.Contains("POST api/catalog/products/plenty?respGroup=ItemInfo,ItemProperties,ItemEditorialReviews -> 200", log, StringComparison.Ordinal);
        Assert.Contains("selected 3 products", log, StringComparison.Ordinal);
        Assert.Contains("wrote ", log, StringComparison.Ordinal);
        Assert.Contains("Log: " + Path.Combine(_dir, "out.log"), h.Out.ToString(), StringComparison.Ordinal);
    }
}
