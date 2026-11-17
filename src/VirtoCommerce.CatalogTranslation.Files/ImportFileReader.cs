using System.Globalization;
using System.Text;

using ClosedXML.Excel;

using VirtoCommerce.CatalogTranslation.Core;

namespace VirtoCommerce.CatalogTranslation.Files;

/// <summary>The file can't be imported at all (exit code 1).</summary>
public sealed class ImportFileException : Exception
{
    public ImportFileException()
    {
    }

    public ImportFileException(string message)
        : base(message)
    {
    }

    public ImportFileException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}

/// <summary>A row as read: the parsed <see cref="ImportRow"/> plus every original cell, for the results workbook.</summary>
public sealed record ImportFileRow(ImportRow Row, IReadOnlyList<string?> Cells);

/// <summary>An exported workbook (or CSV) after the translator filled it.</summary>
public sealed class ImportFile
{
    public required string Path { get; init; }

    public required bool IsCsv { get; init; }

    /// <summary>Headers as found in the file, in file order.</summary>
    public required IReadOnlyList<string> Headers { get; init; }

    /// <summary>Languages of the <c>Translation: &lt;lang&gt;</c> columns, in file order.</summary>
    public required IReadOnlyList<string> Languages { get; init; }

    public required IReadOnlyList<ImportFileRow> Rows { get; init; }

    /// <summary>The Export Info sheet as key/value pairs; empty for CSV.</summary>
    public required IReadOnlyDictionary<string, string> Info { get; init; }

    public string? CatalogId => Info.TryGetValue("Catalog Id", out string? v) && v.Length > 0 ? v : null;

    public Uri? PlatformUrl => Info.TryGetValue("Platform URL", out string? v) && Uri.TryCreate(v, UriKind.Absolute, out Uri? u) ? u : null;

    public DateTimeOffset? ExportedAt => Info.TryGetValue("Exported At (UTC)", out string? v)
        && DateTimeOffset.TryParse(v, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out DateTimeOffset d) ? d : null;
}

/// <summary>
/// Reads an import file. Columns are matched by header, so reordered columns still work; a renamed or missing
/// required column (<c>Product Code</c>, <c>Field</c>, <c>Source Digest</c>, at least one <c>Translation:</c>) is fatal.
/// XLSX cells are read as text (Excel's quote prefix is not part of the text); CSV cells get the BR-8 apostrophe removed.
/// Completely empty rows are ignored.
/// </summary>
public static class ImportFileReader
{
    public static ImportFile Read(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        if (!File.Exists(path))
        {
            throw new ImportFileException($"{path} doesn't exist.");
        }

        string extension = System.IO.Path.GetExtension(path);
        try
        {
            using FileStream stream = File.OpenRead(path);
            return extension.Equals(".csv", StringComparison.OrdinalIgnoreCase) ? ReadCsv(path, stream)
                : extension.Equals(".xlsx", StringComparison.OrdinalIgnoreCase) ? ReadXlsx(path, stream)
                : throw new ImportFileException($"{path}: only .xlsx and .csv files can be imported.");
        }
        catch (IOException ex)
        {
            throw new ImportFileException($"Can't read {path}: {ex.Message} Is it open in Excel?", ex);
        }
    }

    public static ImportFile ReadXlsx(string path, Stream stream)
    {
        ArgumentNullException.ThrowIfNull(stream);
        XLWorkbook workbook;
        try
        {
            workbook = new XLWorkbook(stream);
        }
        catch (Exception ex) when (ex is not ImportFileException and not OutOfMemoryException)
        {
            throw new ImportFileException($"{path} isn't a readable Excel workbook ({ex.Message}).", ex);
        }

        using (workbook)
        {
            if (!workbook.TryGetWorksheet(TranslationColumns.TranslationsSheet, out IXLWorksheet? sheet))
            {
                throw new ImportFileException($"{path} has no '{TranslationColumns.TranslationsSheet}' sheet. Import the workbook vc-translate exported.");
            }

            IXLRow? headerRow = sheet.FirstRowUsed();
            if (headerRow is null)
            {
                throw new ImportFileException($"{path}: the {TranslationColumns.TranslationsSheet} sheet is empty.");
            }

            int lastColumn = headerRow.LastCellUsed()!.Address.ColumnNumber;
            List<string> headers = Enumerable.Range(1, lastColumn).Select(c => headerRow.Cell(c).GetString().Trim()).ToList();
            int lastRow = sheet.LastRowUsed()!.RowNumber();
            List<(int, IReadOnlyList<string?>)> raw = [];
            for (int r = headerRow.RowNumber() + 1; r <= lastRow; r++)
            {
                IXLRow row = sheet.Row(r);
                raw.Add((r, Enumerable.Range(1, lastColumn).Select(c => (string?)row.Cell(c).GetString()).ToList()));
            }

            Dictionary<string, string> info = new(StringComparer.OrdinalIgnoreCase);
            if (workbook.TryGetWorksheet(TranslationColumns.ExportInfoSheet, out IXLWorksheet? infoSheet))
            {
                foreach (IXLRow row in infoSheet.RowsUsed().Skip(1))
                {
                    string key = row.Cell(1).GetString().Trim();
                    if (key.Length > 0)
                    {
                        info[key] = row.Cell(2).GetString().Trim();
                    }
                }
            }

            return Build(path, isCsv: false, headers, raw, info);
        }
    }

    public static ImportFile ReadCsv(string path, Stream stream)
    {
        ArgumentNullException.ThrowIfNull(stream);
        string text;
        try
        {
            // strict: Excel's plain "CSV (Comma delimited)" is Windows-1252, which would otherwise turn every ü into U+FFFD
            using StreamReader reader = new(stream, new UTF8Encoding(false, throwOnInvalidBytes: true), detectEncodingFromByteOrderMarks: true);
            text = reader.ReadToEnd();
        }
        catch (DecoderFallbackException ex)
        {
            throw new ImportFileException($"{path} isn't UTF-8 text, so its accented characters can't be read. In Excel, save it with the type \"CSV UTF-8 (Comma delimited)\".", ex);
        }

        // Excel with a German or French regional format saves CSV with semicolons
        string header = text.Split('\n', 2)[0];
        char delimiter = !header.Contains(',', StringComparison.Ordinal) && header.Contains(';', StringComparison.Ordinal) ? ';' : ',';
        List<List<string>> records = ParseCsv(text, path, delimiter);
        if (records.Count == 0)
        {
            throw new ImportFileException($"{path} is empty.");
        }

        List<string> headers = records[0].Select(h => h.Trim()).ToList();
        List<(int, IReadOnlyList<string?>)> raw = records.Skip(1)
            .Select((cells, i) => (i + 2, (IReadOnlyList<string?>)cells.Select(FormulaGuard.Unescape).ToList()))
            .ToList();
        return Build(path, isCsv: true, headers, raw, new Dictionary<string, string>());
    }

    private static ImportFile Build(string path, bool isCsv, List<string> headers, List<(int Number, IReadOnlyList<string?> Cells)> raw, Dictionary<string, string> info)
    {
        Dictionary<string, int> index = new(StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < headers.Count; i++)
        {
            if (headers[i].Length == 0)
            {
                continue;
            }

            if (!index.TryAdd(headers[i], i))
            {
                throw new ImportFileException($"{path}: column '{headers[i]}' appears twice.");
            }
        }

        string[] missing = new[] { TranslationColumns.ProductCode, TranslationColumns.Field, TranslationColumns.SourceDigest }.Where(h => !index.ContainsKey(h)).ToArray();
        if (missing.Length > 0)
        {
            throw new ImportFileException($"{path}: required column(s) {string.Join(", ", missing.Select(m => $"'{m}'"))} are missing or renamed. Don't rename or delete columns; export again if needed.");
        }

        List<(string Language, int Column)> translations = headers
            .Select((h, i) => (Header: h, Column: i))
            .Where(x => x.Header.StartsWith(TranslationColumns.TranslationPrefix, StringComparison.OrdinalIgnoreCase))
            .Select(x => (x.Header[TranslationColumns.TranslationPrefix.Length..].Trim(), x.Column))
            .ToList();
        if (translations.Count == 0 || translations.Any(t => t.Language.Length == 0))
        {
            throw new ImportFileException($"{path}: no '{TranslationColumns.TranslationPrefix}<language>' columns found.");
        }

        List<(string Language, int Column)> targetDigests = headers
            .Select((h, i) => (Header: h, Column: i))
            .Where(x => x.Header.StartsWith(TranslationColumns.TargetDigestPrefix, StringComparison.OrdinalIgnoreCase))
            .Select(x => (x.Header[TranslationColumns.TargetDigestPrefix.Length..].Trim(), x.Column))
            .ToList();

        int code = index[TranslationColumns.ProductCode];
        int field = index[TranslationColumns.Field];
        int digest = index[TranslationColumns.SourceDigest];
        int id = index.TryGetValue(TranslationColumns.ProductId, out int idColumn) ? idColumn : -1;

        List<ImportFileRow> rows = [];
        foreach ((int number, IReadOnlyList<string?> cells) in raw)
        {
            if (cells.All(string.IsNullOrWhiteSpace))
            {
                continue;
            }

            string? Cell(int c) => c >= 0 && c < cells.Count ? cells[c] : null;
            rows.Add(new ImportFileRow(
                new ImportRow
                {
                    RowNumber = number,
                    ProductCode = Cell(code)?.Trim() ?? string.Empty,
                    ProductId = Cell(id)?.Trim() is { Length: > 0 } pid ? pid : null,
                    Field = Cell(field)?.Trim() ?? string.Empty,
                    SourceDigest = Cell(digest)?.Trim(),
                    Translations = translations.ToDictionary(t => t.Language, t => Cell(t.Column), StringComparer.OrdinalIgnoreCase),
                    TargetDigests = targetDigests
                        .Select(t => (t.Language, Digest: Cell(t.Column)?.Trim()))
                        .Where(t => t.Language.Length > 0 && !string.IsNullOrEmpty(t.Digest))
                        .DistinctBy(t => t.Language, StringComparer.OrdinalIgnoreCase)
                        .ToDictionary(t => t.Language, t => t.Digest!, StringComparer.OrdinalIgnoreCase),
                },
                PadTo(cells, headers.Count)));
        }

        return new ImportFile
        {
            Path = path,
            IsCsv = isCsv,
            Headers = headers,
            Languages = translations.Select(t => t.Language).ToList(),
            Rows = rows,
            Info = info,
        };
    }

    private static List<string?> PadTo(IReadOnlyList<string?> cells, int count)
    {
        List<string?> list = [.. cells.Take(count)];
        while (list.Count < count)
        {
            list.Add(null);
        }

        return list;
    }

    /// <summary>RFC 4180: comma-separated (or <paramref name="delimiter"/>), double-quoted fields may contain the delimiter, quotes ("") and line breaks.</summary>
    internal static List<List<string>> ParseCsv(string text, string path, char delimiter = ',')
    {
        List<List<string>> records = [];
        List<string> record = [];
        StringBuilder field = new();
        bool quoted = false;
        bool fieldStarted = false;
        for (int i = 0; i < text.Length; i++)
        {
            char c = text[i];
            if (quoted)
            {
                if (c == '"')
                {
                    if (i + 1 < text.Length && text[i + 1] == '"')
                    {
                        field.Append('"');
                        i++;
                    }
                    else
                    {
                        quoted = false;
                    }
                }
                else
                {
                    field.Append(c);
                }

                continue;
            }

            switch (c)
            {
                case '"' when field.Length == 0:
                    quoted = true;
                    fieldStarted = true;
                    break;
                case var d when d == delimiter:
                    record.Add(field.ToString());
                    field.Clear();
                    fieldStarted = true;
                    break;
                case '\r':
                    break;
                case '\n':
                    record.Add(field.ToString());
                    field.Clear();
                    records.Add(record);
                    record = [];
                    fieldStarted = false;
                    break;
                default:
                    field.Append(c);
                    fieldStarted = true;
                    break;
            }
        }

        if (quoted)
        {
            throw new ImportFileException($"{path}: a quoted CSV field is never closed.");
        }

        if (fieldStarted || field.Length > 0 || record.Count > 0)
        {
            record.Add(field.ToString());
            records.Add(record);
        }

        return records;
    }
}
