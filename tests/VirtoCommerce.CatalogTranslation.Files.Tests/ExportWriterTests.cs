using System.Text;

using ClosedXML.Excel;

using VirtoCommerce.CatalogTranslation.Core;

namespace VirtoCommerce.CatalogTranslation.Files.Tests;

public class ExportWriterTests
{
    private static readonly string[] Languages = ["de-DE", "fr-FR"];

    private static ExportRow Row(string field, string source, string? de = null, string? fr = null, string code = "SKU-1042") => new()
    {
        ProductCode = code,
        ProductId = "p1",
        ProductName = "Cordless drill",
        CategoryPath = "Tools/Drills",
        Field = FieldKey.Parse(field),
        SourceLanguage = "en-US",
        SourceValue = source,
        SourceDigest = SourceDigest.Compute(source),
        Translations = [new("de-DE", de), new("fr-FR", fr)],
    };

    private static readonly ExportRow[] Rows =
    [
        Row("name", "Cordless drill", de: "Akku-Bohrer"),
        Row("description:FullReview", "<p>Motor, \"quiet\"\nline 2</p>", fr: "<p>Moteur</p>"),
        Row("property:Material", "=1+1 formula-like", de: "-Glasfaser"),
    ];

    private static ExportInfo Info => new()
    {
        PlatformUrl = new Uri("https://admin.example.com/"),
        CatalogId = "cat",
        CatalogName = "Catalog",
        SourceLanguage = "en-US",
        TargetLanguages = Languages,
        Selection = "--catalog cat",
        ExportedAt = new DateTimeOffset(2026, 11, 9, 16, 24, 33, TimeSpan.Zero),
        ExportedBy = "admin",
        ToolVersion = "0.1.0",
        RowCount = 3,
        ProductCount = 1,
    };

    private static XLWorkbook Xlsx(IReadOnlyList<ExportRow> rows, IReadOnlyList<string>? languages = null)
    {
        MemoryStream stream = new();
        XlsxExportWriter.Write(stream, rows, languages ?? Languages, Info);
        stream.Position = 0;
        return new XLWorkbook(stream);
    }

    [Fact]
    public void Workbook_has_the_three_sheets_and_headers()
    {
        using XLWorkbook wb = Xlsx(Rows);

        Assert.Equal(["Translations", "Instructions", "Export Info"], wb.Worksheets.Select(w => w.Name));
        IXLWorksheet ws = wb.Worksheet("Translations");
        Assert.Equal(
            [
                "Product Code", "Product Id", "Product Name", "Category Path", "Field", "Field Type", "Source Language", "Source Value", "Source Digest",
                "Translation: de-DE", "Translation: fr-FR", "Status: de-DE", "Status: fr-FR", "Target Digest: de-DE", "Target Digest: fr-FR",
            ],
            ws.Row(1).CellsUsed().Select(c => c.GetString()));
        Assert.Equal(4, ws.LastRowUsed()!.RowNumber());
    }

    [Fact]
    public void Rows_hold_values_digests_and_statuses()
    {
        using XLWorkbook wb = Xlsx(Rows);
        IXLWorksheet ws = wb.Worksheet("Translations");

        Assert.Equal(
            ["SKU-1042", "p1", "Cordless drill", "Tools/Drills", "name", "Text", "en-US", "Cordless drill", SourceDigest.Compute("Cordless drill"), "Akku-Bohrer", "", "Translated", "Missing"],
            Enumerable.Range(1, 13).Select(c => ws.Cell(2, c).GetString()));
        Assert.Equal("Html", ws.Cell(3, 6).GetString());
        Assert.Equal("<p>Motor, \"quiet\"\nline 2</p>", ws.Cell(3, 8).GetString());
    }

    [Fact]
    public void Formula_like_cells_get_a_quote_prefix_and_keep_their_text()
    {
        using XLWorkbook wb = Xlsx(Rows);
        IXLWorksheet ws = wb.Worksheet("Translations");

        Assert.Equal("=1+1 formula-like", ws.Cell(4, 8).GetString());
        Assert.True(ws.Cell(4, 8).Style.IncludeQuotePrefix);
        Assert.False(ws.Cell(4, 8).HasFormula);
        Assert.Equal("-Glasfaser", ws.Cell(4, 10).GetString());
        Assert.True(ws.Cell(4, 10).Style.IncludeQuotePrefix);
        Assert.False(ws.Cell(2, 8).Style.IncludeQuotePrefix);
        Assert.All(Enumerable.Range(1, 13), c => Assert.Equal("@", ws.Column(c).Style.NumberFormat.Format));
    }

    [Theory]
    [InlineData("'quoted'")]
    [InlineData("'=x")]
    [InlineData("''")]
    [InlineData("@home")]
    public void Leading_apostrophes_survive_the_round_trip(string text)
    {
        using XLWorkbook wb = Xlsx([Row("name", text, de: text)]);
        IXLWorksheet ws = wb.Worksheet("Translations");

        Assert.Equal(text, ws.Cell(2, 8).GetString());
        Assert.Equal(text, ws.Cell(2, 10).GetString());
    }

    [Fact]
    public void Layout_protection_and_visibility()
    {
        using XLWorkbook wb = Xlsx(Rows);
        IXLWorksheet ws = wb.Worksheet("Translations");

        Assert.Equal(1, ws.SheetView.SplitRow);
        Assert.True(ws.AutoFilter.IsEnabled);
        Assert.True(ws.IsProtected);
        Assert.False(ws.Protection.IsPasswordProtected);
        Assert.True(ws.Protection.AllowedElements.HasFlag(XLSheetProtectionElements.AutoFilter));
        Assert.True(ws.Column(9).IsHidden);
        Assert.All(Enumerable.Range(1, 9).Concat([12, 13]), c => Assert.True(ws.Column(c).Style.Protection.Locked, $"column {c} should be locked"));
        Assert.False(ws.Column(10).Style.Protection.Locked);
        Assert.False(ws.Column(11).Style.Protection.Locked);
        Assert.True(ws.Column(8).Style.Alignment.WrapText);
        Assert.True(ws.Column(10).Style.Alignment.WrapText);
        Assert.True(wb.Worksheet("Instructions").IsProtected);
        Assert.True(wb.Worksheet("Export Info").IsProtected);
    }

    [Fact]
    public void Export_info_sheet()
    {
        using XLWorkbook wb = Xlsx(Rows);
        Dictionary<string, string> info = wb.Worksheet("Export Info").RowsUsed().Skip(1).ToDictionary(r => r.Cell(1).GetString(), r => r.Cell(2).GetString());

        Assert.Equal("https://admin.example.com/", info["Platform URL"]);
        Assert.Equal("cat", info["Catalog Id"]);
        Assert.Equal("de-DE, fr-FR", info["Target Languages"]);
        Assert.Equal("--catalog cat", info["Selection"]);
        Assert.Equal("2026-11-09T16:24:33Z", info["Exported At (UTC)"]);
        Assert.Equal("admin", info["Exported By"]);
        Assert.Equal("3", info["Row Count"]);
        Assert.Equal("1", info["Format Version"]);
    }

    [Fact]
    public void Instructions_mention_delete_and_languages()
    {
        using XLWorkbook wb = Xlsx(Rows);
        string text = string.Join("\n", wb.Worksheet("Instructions").CellsUsed().Select(c => c.GetString()));

        Assert.Contains("[DELETE]", text, StringComparison.Ordinal);
        Assert.Contains("de-DE, fr-FR", text, StringComparison.Ordinal);
        Assert.Contains("Stale", text, StringComparison.Ordinal);
        Assert.Contains("--dry-run", text, StringComparison.Ordinal);
    }

    [Fact]
    public void Single_language_workbook()
    {
        using XLWorkbook wb = Xlsx(Rows, ["fr-FR"]);
        IXLWorksheet ws = wb.Worksheet("Translations");

        Assert.Equal("Translation: fr-FR", ws.Cell(1, 10).GetString());
        Assert.Equal("Status: fr-FR", ws.Cell(1, 11).GetString());
        Assert.Equal("<p>Moteur</p>", ws.Cell(3, 10).GetString());
    }

    [Fact]
    public void Empty_export_still_has_headers()
    {
        using XLWorkbook wb = Xlsx([]);

        Assert.Equal("Product Code", wb.Worksheet("Translations").Cell(1, 1).GetString());
    }

    [Fact]
    public void Too_long_cell_suggests_csv()
    {
        ExportRow huge = Row("description:FullReview", new string('x', TranslationColumns.MaxCellLength + 1));

        ExportFormatException ex = Assert.Throws<ExportFormatException>(() => Xlsx([huge]));

        Assert.Contains("SKU-1042 description:FullReview", ex.Message, StringComparison.Ordinal);
        Assert.Contains("--format csv", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Csv_has_bom_quoting_and_escaping()
    {
        using MemoryStream stream = new();
        CsvExportWriter.Write(stream, Rows, Languages);
        byte[] bytes = stream.ToArray();

        Assert.Equal([0xEF, 0xBB, 0xBF], bytes[..3]);
        string text = Encoding.UTF8.GetString(bytes[3..]);
        string[] lines = text.Split("\r\n");
        Assert.Equal("Product Code,Product Id,Product Name,Category Path,Field,Field Type,Source Language,Source Value,Source Digest,Translation: de-DE,Translation: fr-FR,Status: de-DE,Status: fr-FR,Target Digest: de-DE,Target Digest: fr-FR", lines[0]);
        Assert.StartsWith("SKU-1042,p1,Cordless drill,Tools/Drills,name,Text,en-US,Cordless drill,", lines[1], StringComparison.Ordinal);
        Assert.EndsWith(",Akku-Bohrer,,Translated,Missing,,", lines[1], StringComparison.Ordinal);  // rows built by hand carry no target digests
        Assert.Contains("\"<p>Motor, \"\"quiet\"\"\nline 2</p>\"", text, StringComparison.Ordinal);
        Assert.Contains(",'=1+1 formula-like,", text, StringComparison.Ordinal);
        Assert.Contains(",'-Glasfaser,", text, StringComparison.Ordinal);
        Assert.Equal(string.Empty, lines[^1]);
    }

    [Theory]
    [InlineData(null, "")]
    [InlineData("plain", "plain")]
    [InlineData(" lead", "\" lead\"")]
    [InlineData("trail ", "\"trail \"")]
    [InlineData("a,b", "\"a,b\"")]
    [InlineData("say \"hi\"", "\"say \"\"hi\"\"\"")]
    public void Csv_quote(string? value, string expected)
    {
        Assert.Equal(expected, CsvExportWriter.Quote(value));
    }

    [Fact]
    public void Arguments_are_validated()
    {
        Assert.Throws<ArgumentNullException>(() => XlsxExportWriter.Write(null!, Rows, Languages, Info));
        Assert.Throws<ArgumentNullException>(() => CsvExportWriter.Write(new MemoryStream(), null!, Languages));
        Assert.Throws<ArgumentNullException>(() => TranslationColumns.Headers(null!));
    }
}
