namespace VirtoCommerce.CatalogTranslation.Cli;

/// <summary>Left-aligned plain-text columns, two spaces apart; the last column isn't padded.</summary>
public static class TextTable
{
    public static void Write(TextWriter writer, IReadOnlyList<string> headers, IEnumerable<IReadOnlyList<string>> rows)
    {
        ArgumentNullException.ThrowIfNull(writer);
        ArgumentNullException.ThrowIfNull(headers);
        ArgumentNullException.ThrowIfNull(rows);

        List<IReadOnlyList<string>> all = [headers, .. rows];
        int[] widths = new int[headers.Count];
        foreach (IReadOnlyList<string> r in all)
        {
            for (int i = 0; i < widths.Length; i++)
            {
                widths[i] = Math.Max(widths[i], i < r.Count ? r[i].Length : 0);
            }
        }

        foreach (IReadOnlyList<string> r in all)
        {
            string line = string.Join("  ", Enumerable.Range(0, widths.Length).Select(i =>
            {
                string cell = i < r.Count ? r[i] : string.Empty;
                return i == widths.Length - 1 ? cell : cell.PadRight(widths[i]);
            }));
            writer.WriteLine(line.TrimEnd());
        }
    }
}
