using System.Globalization;

using ClosedXML.Excel;

using VirtoCommerce.CatalogTranslation.Core;

namespace VirtoCommerce.CatalogTranslation.Files;

/// <summary>Context for the Summary sheet.</summary>
public sealed class ImportRunInfo
{
    public required bool DryRun { get; init; }

    public required string CatalogId { get; init; }

    public required Uri PlatformUrl { get; init; }

    public required DateTimeOffset StartedAt { get; init; }

    public required string ImportedBy { get; init; }

    public bool AcceptStale { get; init; }

    public int ProductsSaved { get; init; }

    public int ProductsFailed { get; init; }

    /// <summary>Products finished by an earlier, interrupted run and taken from its checkpoint (<c>--resume</c>).</summary>
    public int ResumedProducts { get; init; }

    public IReadOnlyList<string> Warnings { get; init; } = [];
}

/// <summary>
/// <c>&lt;file&gt;.results.xlsx</c>: the imported rows with every original column, plus <c>Action: &lt;lang&gt;</c> and
/// <c>Message: &lt;lang&gt;</c>, and a Summary sheet with counts per action and language.
/// </summary>
public static class ResultsWorkbookWriter
{
    public const string ResultsSheet = "Results";
    public const string SummarySheet = "Summary";
    public const string ActionPrefix = "Action: ";
    public const string MessagePrefix = "Message: ";

    private static readonly XLColor HeaderFill = XLColor.FromHtml("#D9D9D9");

    /// <summary>The label shown for an action, as in the story's results workbook (Applied, Deleted…), also for a dry run.</summary>
    public static string Label(RowAction action) => action switch
    {
        RowAction.Apply => "Applied",
        RowAction.Delete => "Deleted",
        _ => action.ToString(),
    };

    public static string ResultsPath(string importPath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(importPath);
        return Path.Combine(Path.GetDirectoryName(Path.GetFullPath(importPath))!, Path.GetFileNameWithoutExtension(importPath) + ".results.xlsx");
    }

    public static void Write(Stream output, ImportFile file, IReadOnlyList<RowDecision> decisions, ImportRunInfo run)
    {
        ArgumentNullException.ThrowIfNull(output);
        ArgumentNullException.ThrowIfNull(file);
        ArgumentNullException.ThrowIfNull(decisions);
        ArgumentNullException.ThrowIfNull(run);

        Dictionary<int, RowDecision> byRow = decisions.ToDictionary(d => d.Row.RowNumber);
        using XLWorkbook workbook = new();
        IXLWorksheet ws = workbook.Worksheets.Add(ResultsSheet);
        // the file's columns as they are, except the Target Digest ones (Q5), which only serve the import
        List<int> kept = Enumerable.Range(0, file.Headers.Count)
            .Where(i => !file.Headers[i].StartsWith(TranslationColumns.TargetDigestPrefix, StringComparison.OrdinalIgnoreCase))
            .ToList();
        int columns = kept.Count;
        List<string> headers = [.. kept.Select(i => file.Headers[i]), .. file.Languages.SelectMany(l => new[] { ActionPrefix + l, MessagePrefix + l })];
        for (int c = 0; c < headers.Count; c++)
        {
            IXLCell cell = ws.Cell(1, c + 1);
            cell.Value = headers[c];
            cell.Style.Font.Bold = true;
            cell.Style.Fill.BackgroundColor = HeaderFill;
            ws.Column(c + 1).Style.NumberFormat.Format = "@";
        }

        int r = 2;
        foreach (ImportFileRow row in file.Rows)
        {
            for (int c = 0; c < columns; c++)
            {
                if (row.Cells[kept[c]] is { Length: > 0 } value)
                {
                    XlsxExportWriter.SetText(ws.Cell(r, c + 1), value.Length > TranslationColumns.MaxCellLength ? value[..TranslationColumns.MaxCellLength] : value);
                }
            }

            if (byRow.TryGetValue(row.Row.RowNumber, out RowDecision? decision))
            {
                for (int i = 0; i < file.Languages.Count; i++)
                {
                    LanguageDecision? d = decision.Languages.FirstOrDefault(x => string.Equals(x.Language, file.Languages[i], StringComparison.OrdinalIgnoreCase));
                    if (d is null)
                    {
                        continue;
                    }

                    IXLCell action = ws.Cell(r, columns + (2 * i) + 1);
                    action.Value = Label(d.Action);
                    action.Style.Font.FontColor = d.Action switch
                    {
                        RowAction.Error or RowAction.Stale => XLColor.FromHtml("#C00000"),
                        RowAction.Apply or RowAction.Delete => XLColor.FromHtml("#00703C"),
                        _ => XLColor.FromHtml("#595959"),
                    };
                    if (d.Message is { Length: > 0 } message)
                    {
                        XlsxExportWriter.SetText(ws.Cell(r, columns + (2 * i) + 2), message);
                    }
                }
            }

            r++;
        }

        for (int c = 1; c <= headers.Count; c++)
        {
            ws.Column(c).Width = c > columns ? (((c - columns) % 2 == 1) ? 12 : 50) : Math.Clamp(headers[c - 1].Length + 4, 12, 40);
        }

        ws.SheetView.FreezeRows(1);
        ws.Range(1, 1, Math.Max(r - 1, 1), headers.Count).SetAutoFilter();
        WriteSummary(workbook.Worksheets.Add(SummarySheet), file, decisions, run);
        workbook.SaveAs(output);
    }

    private static void WriteSummary(IXLWorksheet ws, ImportFile file, IReadOnlyList<RowDecision> decisions, ImportRunInfo run)
    {
        int r = 1;
        void Line(string key, string value)
        {
            ws.Cell(r, 1).Value = key;
            XlsxExportWriter.SetText(ws.Cell(r, 2), value);
            ws.Cell(r, 1).Style.Font.Bold = true;
            r++;
        }

        Line("Mode", run.DryRun ? "Dry run: nothing was written to the catalog" : "Import");
        Line("File", Path.GetFileName(file.Path));
        Line("Platform URL", run.PlatformUrl.ToString());
        Line("Catalog Id", run.CatalogId);
        Line("Started (UTC)", run.StartedAt.UtcDateTime.ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture));
        Line("Imported By", run.ImportedBy);
        Line("Accept Stale", run.AcceptStale ? "yes" : "no");
        Line("Rows", file.Rows.Count.ToString(CultureInfo.InvariantCulture));
        if (!run.DryRun)
        {
            Line("Products Saved", run.ProductsSaved.ToString(CultureInfo.InvariantCulture));
            Line("Products Failed", run.ProductsFailed.ToString(CultureInfo.InvariantCulture));
        }

        if (run.ResumedProducts > 0)
        {
            Line("Resumed", $"{run.ResumedProducts.ToString(CultureInfo.InvariantCulture)} product(s) finished by the interrupted run, taken from its checkpoint");
        }

        foreach (string warning in run.Warnings)
        {
            Line("Warning", warning);
        }

        r++;
        ws.Cell(r, 1).Value = "Action";
        for (int i = 0; i < file.Languages.Count; i++)
        {
            ws.Cell(r, i + 2).Value = file.Languages[i];
        }

        ws.Cell(r, file.Languages.Count + 2).Value = "Total";
        ws.Range(r, 1, r, file.Languages.Count + 2).Style.Font.Bold = true;
        ws.Range(r, 1, r, file.Languages.Count + 2).Style.Fill.BackgroundColor = HeaderFill;
        r++;
        foreach (RowAction action in Enum.GetValues<RowAction>())
        {
            ws.Cell(r, 1).Value = Label(action);
            int total = 0;
            for (int i = 0; i < file.Languages.Count; i++)
            {
                int n = Count(decisions, file.Languages[i], action);
                ws.Cell(r, i + 2).Value = n;
                total += n;
            }

            ws.Cell(r, file.Languages.Count + 2).Value = total;
            r++;
        }

        ws.Column(1).Width = 18;
        ws.Column(2).Width = 60;
    }

    public static int Count(IEnumerable<RowDecision> decisions, string language, RowAction action)
    {
        ArgumentNullException.ThrowIfNull(decisions);
        return decisions.Sum(d => d.Languages.Count(l => l.Action == action && string.Equals(l.Language, language, StringComparison.OrdinalIgnoreCase)));
    }
}
