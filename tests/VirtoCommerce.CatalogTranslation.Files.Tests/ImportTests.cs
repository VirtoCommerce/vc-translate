using System.Text;

using ClosedXML.Excel;

using VirtoCommerce.CatalogTranslation.Core;

namespace VirtoCommerce.CatalogTranslation.Files.Tests;

public sealed class ImportFileReaderTests : IDisposable
{
    private static readonly string[] Languages = ["de-DE", "fr-FR"];

    private readonly string _dir = Path.Combine(Path.GetTempPath(), "vc-translate-import-" + Guid.NewGuid().ToString("N"));

    public ImportFileReaderTests() => Directory.CreateDirectory(_dir);

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    private static ExportRow Row(string code, string field, string source, string? de = null) => new()
    {
        ProductCode = code,
        ProductId = "id-" + code,
        ProductName = code,
        CategoryPath = "Tools",
        Field = FieldKey.Parse(field),
        SourceLanguage = "en-US",
        SourceValue = source,
        SourceDigest = SourceDigest.Compute(source),
        Translations = [new("de-DE", de), new("fr-FR", null)],
    };

    private static readonly ExportRow[] Rows =
    [
        Row("SKU-1", "name", "Drill", de: "Bohrer"),
        Row("SKU-1", "property:Material", "=1+1", de: "'quoted'"),
        Row("SKU-2", "description:FullReview", "<p>a,\"b\"\nc</p>"),
    ];

    private string Export(string name = "export.xlsx")
    {
        string path = Path.Combine(_dir, name);
        using FileStream stream = File.Create(path);
        XlsxExportWriter.Write(stream, Rows, Languages, new ExportInfo
        {
            PlatformUrl = new Uri("https://admin.example.com/"),
            CatalogId = "cat",
            CatalogName = "Catalog",
            SourceLanguage = "en-US",
            TargetLanguages = Languages,
            Selection = "--catalog cat",
            ExportedAt = new DateTimeOffset(2026, 11, 9, 9, 46, 0, TimeSpan.Zero),
            ExportedBy = "admin",
            ToolVersion = "t",
        });
        return path;
    }

    private string Csv(string text, string name = "file.csv")
    {
        string path = Path.Combine(_dir, name);
        File.WriteAllText(path, text, new UTF8Encoding(true));
        return path;
    }

    [Fact]
    public void Exported_workbook_reads_back()
    {
        ImportFile file = ImportFileReader.Read(Export());

        Assert.False(file.IsCsv);
        Assert.Equal(Languages, file.Languages);
        Assert.Equal(15, file.Headers.Count);
        Assert.Equal(3, file.Rows.Count);
        ImportRow first = file.Rows[0].Row;
        Assert.Equal((2, "SKU-1", "id-SKU-1", "name", SourceDigest.Compute("Drill")), (first.RowNumber, first.ProductCode, first.ProductId, first.Field, first.SourceDigest));
        Assert.Equal("Bohrer", first.Translations["de-DE"]);
        Assert.Equal(string.Empty, first.Translations["fr-FR"]);
        Assert.Equal("'quoted'", file.Rows[1].Row.Translations["de-DE"]);
        Assert.Equal("=1+1", file.Rows[1].Cells[7]);
        Assert.Equal("<p>a,\"b\"\nc</p>", file.Rows[2].Cells[7]);

        Assert.Equal("cat", file.CatalogId);
        Assert.Equal(new Uri("https://admin.example.com/"), file.PlatformUrl);
        Assert.Equal(new DateTimeOffset(2026, 11, 9, 9, 46, 0, TimeSpan.Zero), file.ExportedAt);
    }

    [Fact]
    public void Translator_edits_in_Excel_are_read_as_text()
    {
        string path = Export();
        using (XLWorkbook wb = new(path))
        {
            IXLWorksheet ws = wb.Worksheet("Translations");
            ws.Cell(3, 11).Value = "'=Fibre de verre";
            ws.Cell(4, 10).Value = "<p>Neu</p>";
            ws.Row(10).Cell(1).Value = " ";
            wb.Save();
        }

        ImportFile file = ImportFileReader.Read(path);

        Assert.Equal("=Fibre de verre", file.Rows[1].Row.Translations["fr-FR"]);
        Assert.Equal("<p>Neu</p>", file.Rows[2].Row.Translations["de-DE"]);
        Assert.Equal(3, file.Rows.Count);
    }

    [Fact]
    public void Reordered_columns_are_matched_by_header()
    {
        string path = Csv("Translation: de-DE,Field,Source Digest,Product Code,Notes\r\nBohrer,name,abc,SKU-1,x\r\n");

        ImportRow row = ImportFileReader.Read(path).Rows.Single().Row;

        Assert.Equal(("SKU-1", "name", "abc", "Bohrer", null), (row.ProductCode, row.Field, row.SourceDigest, row.Translations["de-DE"], row.ProductId));
    }

    [Fact]
    public void Csv_written_by_the_exporter_reads_back()
    {
        string path = Path.Combine(_dir, "export.csv");
        using (FileStream stream = File.Create(path))
        {
            CsvExportWriter.Write(stream, Rows, Languages);
        }

        ImportFile file = ImportFileReader.Read(path);

        Assert.True(file.IsCsv);
        Assert.Empty(file.Info);
        Assert.Null(file.CatalogId);
        Assert.Equal("=1+1", file.Rows[1].Cells[7]);
        Assert.Equal("'quoted'", file.Rows[1].Row.Translations["de-DE"]);
        Assert.Equal("<p>a,\"b\"\nc</p>", file.Rows[2].Cells[7]);
    }

    [Theory]
    [InlineData("Product Code,Field,Translation: de-DE\r\n", "'Source Digest'")]
    [InlineData("Product Code,Field,Source Digest\r\n", "no 'Translation: <language>' columns")]
    [InlineData("Product Code,Field,Source Digest,Translation: \r\n", "no 'Translation: <language>' columns")]
    [InlineData("Product Code,Field,Field,Source Digest,Translation: de-DE\r\n", "column 'Field' appears twice")]
    [InlineData("", "is empty")]
    [InlineData("Product Code,\"unterminated\r\n", "never closed")]
    public void Bad_csv_is_fatal(string text, string message)
    {
        ImportFileException ex = Assert.Throws<ImportFileException>(() => ImportFileReader.Read(Csv(text)));

        Assert.Contains(message, ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Bad_files_are_fatal()
    {
        string notXlsx = Path.Combine(_dir, "x.xlsx");
        File.WriteAllText(notXlsx, "nope");
        string other = Path.Combine(_dir, "x.txt");
        File.WriteAllText(other, "nope");
        string noSheet = Path.Combine(_dir, "nosheet.xlsx");
        using (XLWorkbook wb = new())
        {
            wb.AddWorksheet("Other");
            wb.SaveAs(noSheet);
        }

        string empty = Path.Combine(_dir, "empty.xlsx");
        using (XLWorkbook wb = new())
        {
            wb.AddWorksheet("Translations");
            wb.SaveAs(empty);
        }

        Assert.Contains("isn't a readable Excel workbook", Assert.Throws<ImportFileException>(() => ImportFileReader.Read(notXlsx)).Message, StringComparison.Ordinal);
        Assert.Contains("only .xlsx and .csv", Assert.Throws<ImportFileException>(() => ImportFileReader.Read(other)).Message, StringComparison.Ordinal);
        Assert.Contains("has no 'Translations' sheet", Assert.Throws<ImportFileException>(() => ImportFileReader.Read(noSheet)).Message, StringComparison.Ordinal);
        Assert.Contains("sheet is empty", Assert.Throws<ImportFileException>(() => ImportFileReader.Read(empty)).Message, StringComparison.Ordinal);
        Assert.Contains("doesn't exist", Assert.Throws<ImportFileException>(() => ImportFileReader.Read(Path.Combine(_dir, "missing.xlsx"))).Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Csv_parser_handles_quotes_line_breaks_and_a_missing_final_newline()
    {
        List<List<string>> records = ImportFileReader.ParseCsv("a,\"b,\"\"c\"\"\r\nd\",\r\n,x", "f");

        Assert.Equal(2, records.Count);
        Assert.Equal(["a", "b,\"c\"\r\nd", ""], records[0]);
        Assert.Equal(["", "x"], records[1]);
    }

    [Fact]
    public void Csv_that_is_not_utf8_is_fatal_instead_of_garbled()
    {
        // what Excel's plain "CSV (Comma delimited)" writes on Windows: Windows-1252, no BOM
        string path = Path.Combine(_dir, "ansi.csv");
        File.WriteAllBytes(path, [.. Encoding.ASCII.GetBytes("Product Code,Field,Source Digest,Translation: de-DE\r\nSKU-1,name,abc,B"), 0xFC, .. Encoding.ASCII.GetBytes("rste\r\n")]);

        ImportFileException ex = Assert.Throws<ImportFileException>(() => ImportFileReader.Read(path));

        Assert.Contains("isn't UTF-8 text", ex.Message, StringComparison.Ordinal);
        Assert.Contains("CSV UTF-8 (Comma delimited)", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Csv_saved_with_semicolons_is_read()
    {
        // Excel with a German regional format separates with ';', and a comma inside a text then needs no quotes
        ImportRow row = ImportFileReader.Read(Csv("Product Code;Field;Source Digest;Translation: de-DE\r\nSKU-1;name;abc;Bohrer, blau\r\n")).Rows.Single().Row;

        Assert.Equal(("SKU-1", "name", "Bohrer, blau"), (row.ProductCode, row.Field, row.Translations["de-DE"]));
    }

    [Fact]
    public void Target_digests_travel_through_the_file()
    {
        ExportRow exported = ExportRowBuilder.Build(
            [new ExportProduct(new ProductContent { Id = "p", Code = "SKU-1", Fields = [new FieldContent { Key = FieldKey.Name, Source = "Drill", Translations = new Dictionary<string, string> { ["de-DE"] = "Bohrer" } }] }, "Drill", null)],
            new CatalogLanguages("en-US", Languages),
            new ExportOptions { Languages = Languages }).Single();
        string xlsx = Path.Combine(_dir, "digests.xlsx");
        using (FileStream stream = File.Create(xlsx))
        {
            XlsxExportWriter.Write(stream, [exported], Languages, new ExportInfo
            {
                PlatformUrl = new Uri("https://admin.example.com/"), CatalogId = "cat", CatalogName = "Catalog", SourceLanguage = "en-US", TargetLanguages = Languages,
                Selection = "--catalog cat", ExportedAt = DateTimeOffset.UnixEpoch, ExportedBy = "admin", ToolVersion = "t",
            });
        }

        string csv = Path.Combine(_dir, "digests.csv");
        using (FileStream stream = File.Create(csv))
        {
            CsvExportWriter.Write(stream, [exported], Languages);
        }

        foreach (string path in new[] { xlsx, csv })
        {
            ImportRow row = ImportFileReader.Read(path).Rows.Single().Row;
            Assert.Equal(SourceDigest.Compute("Bohrer"), row.TargetDigests["de-DE"]);
            Assert.Equal(SourceDigest.Compute(null), row.TargetDigests["fr-FR"]);
        }

        using XLWorkbook wb = new(xlsx);
        IXLWorksheet ws = wb.Worksheet("Translations");
        Assert.True(ws.Column(9).IsHidden && ws.Column(14).IsHidden && ws.Column(15).IsHidden);
    }

    [Fact]
    public void Short_rows_are_padded()
    {
        ImportFile file = ImportFileReader.Read(Csv("Product Code,Field,Source Digest,Translation: de-DE\r\nSKU-1,name\r\n"));

        Assert.Equal(4, file.Rows[0].Cells.Count);
        Assert.Null(file.Rows[0].Row.Translations["de-DE"]);
    }
}

public sealed class ResultsWorkbookWriterTests
{
    private static ImportFile File(params ImportRow[] rows) => new()
    {
        Path = Path.Combine(Path.GetTempPath(), "file.xlsx"),
        IsCsv = false,
        Headers = ["Product Code", "Field", "Source Digest", "Translation: de-DE", "Translation: fr-FR"],
        Languages = ["de-DE", "fr-FR"],
        Rows = rows.Select(r => new ImportFileRow(r, [r.ProductCode, r.Field, r.SourceDigest, r.Translations["de-DE"], r.Translations["fr-FR"]])).ToList(),
        Info = new Dictionary<string, string>(),
    };

    private static ImportRow Row(int n, string de) => new()
    {
        RowNumber = n,
        ProductCode = "SKU-" + n,
        Field = "name",
        SourceDigest = "d",
        Translations = new Dictionary<string, string?> { ["de-DE"] = de, ["fr-FR"] = null },
    };

    private static XLWorkbook Write(bool dryRun = true)
    {
        ImportFile file = File(Row(2, "Bohrer"), Row(3, "=x"), Row(4, "[DELETE]"));
        RowDecision[] decisions =
        [
            new(file.Rows[0].Row, null, FieldKey.Name, [new("de-DE", RowAction.Apply, "Bohrer"), new("fr-FR", RowAction.Unchanged, Message: "Empty cell: current value kept")]),
            new(file.Rows[1].Row, null, FieldKey.Name, [new("de-DE", RowAction.Error, Message: "HTML not allowed: <script>"), new("fr-FR", RowAction.Unchanged)]),
            new(file.Rows[2].Row, null, FieldKey.Name, [new("de-DE", RowAction.Delete), new("fr-FR", RowAction.Stale, Message: "=changed")]),
        ];
        MemoryStream stream = new();
        ResultsWorkbookWriter.Write(stream, file, decisions, new ImportRunInfo
        {
            DryRun = dryRun,
            CatalogId = "cat",
            PlatformUrl = new Uri("https://admin.example.com/"),
            StartedAt = DateTimeOffset.UnixEpoch,
            ImportedBy = "admin",
            ProductsSaved = 2,
            ProductsFailed = 1,
            Warnings = ["old file"],
        });
        stream.Position = 0;
        return new XLWorkbook(stream);
    }

    [Fact]
    public void Results_have_the_original_columns_plus_action_and_message()
    {
        using XLWorkbook wb = Write();
        IXLWorksheet ws = wb.Worksheet("Results");

        Assert.Equal(
            ["Product Code", "Field", "Source Digest", "Translation: de-DE", "Translation: fr-FR", "Action: de-DE", "Message: de-DE", "Action: fr-FR", "Message: fr-FR"],
            ws.Row(1).CellsUsed().Select(c => c.GetString()));
        int[] columns = [1, 6, 7, 8, 9];
        Assert.Equal(["SKU-2", "Applied", "", "Unchanged", "Empty cell: current value kept"], columns.Select(c => ws.Cell(2, c).GetString()));
        Assert.Equal(("=x", "Error", "HTML not allowed: <script>"), (ws.Cell(3, 4).GetString(), ws.Cell(3, 6).GetString(), ws.Cell(3, 7).GetString()));
        Assert.Equal(("Deleted", "Stale", "=changed"), (ws.Cell(4, 6).GetString(), ws.Cell(4, 8).GetString(), ws.Cell(4, 9).GetString()));
        Assert.False(ws.Cell(3, 4).HasFormula);
    }

    [Theory]
    [InlineData(true, "Dry run: nothing was written to the catalog")]
    [InlineData(false, "Import")]
    public void Summary_counts_actions_per_language(bool dryRun, string mode)
    {
        using XLWorkbook wb = Write(dryRun);
        IXLWorksheet ws = wb.Worksheet("Summary");
        Dictionary<string, string> keys = ws.RowsUsed().Where(r => r.Cell(2).GetString().Length > 0 && !r.Cell(2).GetString().StartsWith("de", StringComparison.Ordinal))
            .GroupBy(r => r.Cell(1).GetString()).ToDictionary(g => g.Key, g => g.First().Cell(2).GetString());

        Assert.Equal(mode, keys["Mode"]);
        Assert.Equal("file.xlsx", keys["File"]);
        Assert.Equal("old file", keys["Warning"]);
        Assert.Equal(dryRun, !keys.ContainsKey("Products Saved"));
        IXLRow applied = ws.RowsUsed().Single(r => r.Cell(1).GetString() == "Applied");
        IXLRow unchanged = ws.RowsUsed().Single(r => r.Cell(1).GetString() == "Unchanged");
        Assert.Equal((1, 0, 1), (applied.Cell(2).GetValue<int>(), applied.Cell(3).GetValue<int>(), applied.Cell(4).GetValue<int>()));
        Assert.Equal((0, 2, 2), (unchanged.Cell(2).GetValue<int>(), unchanged.Cell(3).GetValue<int>(), unchanged.Cell(4).GetValue<int>()));
    }

    [Theory]
    [InlineData(RowAction.Apply, "Applied")]
    [InlineData(RowAction.Delete, "Deleted")]
    [InlineData(RowAction.Stale, "Stale")]
    [InlineData(RowAction.Skipped, "Skipped")]
    public void Labels(RowAction action, string label)
    {
        Assert.Equal(label, ResultsWorkbookWriter.Label(action));
    }

    [Fact]
    public void Results_path_sits_next_to_the_file()
    {
        string path = Path.Combine(Path.GetTempPath(), "a", "B2B_06f59_translated.xlsx");

        Assert.Equal(Path.Combine(Path.GetTempPath(), "a", "B2B_06f59_translated.results.xlsx"), ResultsWorkbookWriter.ResultsPath(path));
    }
}
