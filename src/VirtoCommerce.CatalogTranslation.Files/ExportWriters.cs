using System.Globalization;
using System.Text;

using ClosedXML.Excel;

using VirtoCommerce.CatalogTranslation.Core;

namespace VirtoCommerce.CatalogTranslation.Files;

/// <summary>
/// Writes the export workbook: <c>Translations</c>, <c>Instructions</c>, <c>Export Info</c>.
/// Header frozen with filters; read-only columns grey and locked; sheet protected without a password; every cell is
/// text (number format <c>@</c>) and formula-guarded with Excel's quote prefix (BR-8); Source Value and Translation
/// columns wrap; Source Digest hidden.
/// </summary>
public static class XlsxExportWriter
{
    private static readonly XLColor ReadOnlyFill = XLColor.FromHtml("#F2F2F2");
    private static readonly XLColor HeaderFill = XLColor.FromHtml("#D9D9D9");
    private static readonly XLColor EditableHeaderFill = XLColor.FromHtml("#DDEBF7");

    public static void Write(Stream output, IReadOnlyList<ExportRow> rows, IReadOnlyList<string> languages, ExportInfo info)
    {
        ArgumentNullException.ThrowIfNull(output);
        ArgumentNullException.ThrowIfNull(rows);
        ArgumentNullException.ThrowIfNull(languages);
        ArgumentNullException.ThrowIfNull(info);

        using XLWorkbook workbook = new();
        WriteTranslations(workbook.Worksheets.Add(TranslationColumns.TranslationsSheet), rows, languages);
        WriteInstructions(workbook.Worksheets.Add(TranslationColumns.InstructionsSheet), languages, info);
        WriteExportInfo(workbook.Worksheets.Add(TranslationColumns.ExportInfoSheet), info);
        workbook.Worksheet(1).SetTabActive();
        workbook.SaveAs(output);
    }

    private static void WriteTranslations(IXLWorksheet ws, IReadOnlyList<ExportRow> rows, IReadOnlyList<string> languages)
    {
        IReadOnlyList<string> headers = TranslationColumns.Headers(languages);
        int fixedCount = TranslationColumns.Fixed.Count;
        int firstTranslation = fixedCount + 1;
        int lastTranslation = fixedCount + languages.Count;

        for (int c = 1; c <= headers.Count; c++)
        {
            IXLColumn column = ws.Column(c);
            bool editable = c >= firstTranslation && c <= lastTranslation;
            column.Style.NumberFormat.Format = "@";
            column.Style.Alignment.Vertical = XLAlignmentVerticalValues.Top;
            column.Style.Protection.Locked = !editable;
            if (!editable)
            {
                column.Style.Fill.BackgroundColor = ReadOnlyFill;
            }

            IXLCell header = ws.Cell(1, c);
            header.Value = headers[c - 1];
            header.Style.Font.Bold = true;
            header.Style.Fill.BackgroundColor = editable ? EditableHeaderFill : HeaderFill;
            header.Style.Protection.Locked = true;
        }

        int r = 2;
        foreach (ExportRow row in rows)
        {
            Set(ws, r, 1, row.ProductCode, row);
            Set(ws, r, 2, row.ProductId, row);
            Set(ws, r, 3, row.ProductName, row);
            Set(ws, r, 4, row.CategoryPath, row);
            Set(ws, r, 5, row.Field.ToString(), row);
            Set(ws, r, 6, row.Field.FieldType, row);
            Set(ws, r, 7, row.SourceLanguage, row);
            Set(ws, r, 8, row.SourceValue, row);
            Set(ws, r, 9, row.SourceDigest, row);
            for (int i = 0; i < languages.Count; i++)
            {
                Set(ws, r, firstTranslation + i, Value(row, languages[i]), row);
                Set(ws, r, lastTranslation + 1 + i, row.Status(languages[i]).ToString(), row);
                Set(ws, r, lastTranslation + languages.Count + 1 + i, row.TargetDigest(languages[i]), row);
            }

            r++;
        }

        // widths: code, id, name, path, field, type, lang, source, digest, translations…, statuses…
        double[] widths = [16, 20, 30, 28, 24, 9, 9, 50, 18];
        for (int c = 1; c <= fixedCount; c++)
        {
            ws.Column(c).Width = widths[c - 1];
        }

        for (int c = firstTranslation; c <= headers.Count; c++)
        {
            ws.Column(c).Width = c <= lastTranslation ? 50 : 12;
        }

        foreach (int c in Enumerable.Range(firstTranslation, languages.Count).Prepend(8))
        {
            ws.Column(c).Style.Alignment.WrapText = true;
        }

        for (int c = 1; c <= headers.Count; c++)
        {
            if (TranslationColumns.IsHidden(headers[c - 1]))
            {
                ws.Column(c).Hide();
            }
        }

        ws.SheetView.FreezeRows(1);
        ws.Range(1, 1, Math.Max(r - 1, 1), headers.Count).SetAutoFilter();
        ws.Protect()
            .AllowElement(XLSheetProtectionElements.AutoFilter)
            .AllowElement(XLSheetProtectionElements.FormatColumns)
            .AllowElement(XLSheetProtectionElements.FormatRows)
            .AllowElement(XLSheetProtectionElements.SelectLockedCells)
            .AllowElement(XLSheetProtectionElements.SelectUnlockedCells);
    }

    private static void WriteInstructions(IXLWorksheet ws, IReadOnlyList<string> languages, ExportInfo info)
    {
        string[] lines =
        [
            "How to fill this workbook",
            string.Empty,
            $"1. Type translations only in the white \"{TranslationColumns.TranslationPrefix}<language>\" columns ({string.Join(", ", languages)}). Each row is one text of one product: its name, a description, or a property.",
            "2. The grey columns are context and can't be edited. Translate from Source Value.",
            "3. A cell that already has text holds the current translation: change it only if it needs fixing.",
            "4. Leave a cell empty to keep the current translation. Type [DELETE] to remove it.",
            "5. Descriptions (Field Type Html) contain HTML: translate the text between the tags and keep the tags. Formatting tags such as p, br, strong, em, ul, ol, li, a, h1–h6 and table are fine; scripts and event attributes (onclick…) are rejected.",
            "6. Rows such as property:Features[2] are one value of a list. Translate every value, so each language has the same number of values.",
            "7. Everything is text: a translation starting with = + - or @ never becomes a formula. Excel shows an apostrophe in the formula bar; it isn't part of the text.",
            "8. Don't rename, reorder or delete columns or sheets. Filtering and sorting rows is fine.",
            string.Empty,
            $"The Status columns show Missing or Translated as of {info.ExportedAt.UtcDateTime.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture)} UTC; they don't update while you type.",
            "If a source text changes in the catalog after this export, its row is reported Stale on import and isn't applied, so return the workbook soon.",
            string.Empty,
            "For the catalog manager: run vc-translate import <this file> --dry-run, check <this file>.results.xlsx, then run vc-translate import <this file>.",
        ];
        for (int i = 0; i < lines.Length; i++)
        {
            ws.Cell(i + 1, 1).Value = lines[i];
        }

        ws.Cell(1, 1).Style.Font.Bold = true;
        ws.Cell(1, 1).Style.Font.FontSize = 14;
        ws.Column(1).Width = 120;
        ws.Column(1).Style.Alignment.WrapText = true;
        ws.Protect();
    }

    private static void WriteExportInfo(IXLWorksheet ws, ExportInfo info)
    {
        (string Key, string Value)[] items =
        [
            ("Platform URL", info.PlatformUrl.ToString()),
            ("Catalog Id", info.CatalogId),
            ("Catalog Name", info.CatalogName),
            ("Source Language", info.SourceLanguage),
            ("Target Languages", string.Join(", ", info.TargetLanguages)),
            ("Selection", info.Selection),
            ("Exported At (UTC)", info.ExportedAt.UtcDateTime.ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture)),
            ("Exported By", info.ExportedBy),
            ("Tool Version", info.ToolVersion),
            ("Row Count", info.RowCount.ToString(CultureInfo.InvariantCulture)),
            ("Product Count", info.ProductCount.ToString(CultureInfo.InvariantCulture)),
            ("Format Version", info.FormatVersion),
        ];
        ws.Column(2).Style.NumberFormat.Format = "@";
        ws.Cell(1, 1).Value = "Key";
        ws.Cell(1, 2).Value = "Value";
        ws.Range(1, 1, 1, 2).Style.Font.Bold = true;
        ws.Range(1, 1, 1, 2).Style.Fill.BackgroundColor = HeaderFill;
        for (int i = 0; i < items.Length; i++)
        {
            ws.Cell(i + 2, 1).Value = items[i].Key;
            SetText(ws.Cell(i + 2, 2), items[i].Value);
        }

        ws.Column(1).Width = 20;
        ws.Column(2).Width = 80;
        ws.Protect();
    }

    private static string? Value(ExportRow row, string language) =>
        row.Translations.FirstOrDefault(t => string.Equals(t.Key, language, StringComparison.OrdinalIgnoreCase)).Value;

    private static void Set(IXLWorksheet ws, int r, int c, string? value, ExportRow row)
    {
        if (string.IsNullOrEmpty(value))
        {
            return;
        }

        if (value.Length > TranslationColumns.MaxCellLength)
        {
            throw new ExportFormatException(
                $"{row.ProductCode} {row.Field}: {value.Length:N0} characters don't fit in an Excel cell (max {TranslationColumns.MaxCellLength:N0}). Export with --format csv.");
        }

        SetText(ws.Cell(r, c), value);
    }

    /// <summary>
    /// BR-8 for XLSX: a value starting with a formula trigger (or an apostrophe) gets Excel's quote prefix, which marks
    /// the cell as text without changing its content. ClosedXML strips one leading apostrophe and sets the prefix, so
    /// the apostrophe added here never ends up in the text.
    /// </summary>
    internal static void SetText(IXLCell cell, string value)
    {
        bool prefix = value.Length > 0 && (value[0] == FormulaGuard.EscapeChar || FormulaGuard.NeedsEscape(value));
        cell.Value = prefix ? FormulaGuard.EscapeChar + value : value;
    }
}

/// <summary>CSV with the same Translations columns: UTF-8 with BOM, comma, CRLF, RFC 4180 quoting, formula-escaped.</summary>
public static class CsvExportWriter
{
    public static void Write(Stream output, IReadOnlyList<ExportRow> rows, IReadOnlyList<string> languages)
    {
        ArgumentNullException.ThrowIfNull(output);
        ArgumentNullException.ThrowIfNull(rows);
        ArgumentNullException.ThrowIfNull(languages);

        using StreamWriter writer = new(output, new UTF8Encoding(encoderShouldEmitUTF8Identifier: true), leaveOpen: true) { NewLine = "\r\n" };
        WriteLine(writer, TranslationColumns.Headers(languages));
        foreach (ExportRow row in rows)
        {
            List<string?> cells =
            [
                row.ProductCode, row.ProductId, row.ProductName, row.CategoryPath, row.Field.ToString(), row.Field.FieldType,
                row.SourceLanguage, row.SourceValue, row.SourceDigest,
            ];
            cells.AddRange(languages.Select(l => row.Translations.FirstOrDefault(t => string.Equals(t.Key, l, StringComparison.OrdinalIgnoreCase)).Value));
            cells.AddRange(languages.Select(l => row.Status(l).ToString()));
            cells.AddRange(languages.Select(row.TargetDigest));
            WriteLine(writer, cells.Select(FormulaGuard.Escape).ToList());
        }
    }

    internal static string Quote(string? value)
    {
        if (string.IsNullOrEmpty(value))
        {
            return string.Empty;
        }

        bool quote = value.IndexOfAny([',', '"', '\r', '\n']) >= 0 || value[0] == ' ' || value[^1] == ' ';
        return quote ? "\"" + value.Replace("\"", "\"\"", StringComparison.Ordinal) + "\"" : value;
    }

    private static void WriteLine(TextWriter writer, IReadOnlyList<string?> cells)
    {
        writer.WriteLine(string.Join(",", cells.Select(Quote)));
    }
}
