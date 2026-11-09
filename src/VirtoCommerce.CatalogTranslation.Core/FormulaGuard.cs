namespace VirtoCommerce.CatalogTranslation.Core;

/// <summary>
/// BR-8 formula-injection guard for CSV. On export a cell that starts with <c>= + - @</c> (or tab / CR, per OWASP) gets a
/// leading apostrophe; the CSV reader removes it again. XLSX uses Excel's quote prefix instead, which keeps the text unchanged.
/// </summary>
/// <remarks>
/// A value that already starts with an apostrophe followed by a trigger character or another apostrophe is escaped
/// too, so <c>Unescape(Escape(x)) == x</c> for every string.
/// </remarks>
public static class FormulaGuard
{
    public const char EscapeChar = '\'';

    private static bool IsTrigger(char c) => c is '=' or '+' or '-' or '@' or '\t' or '\r';

    private static bool IsEscapedPrefix(string value) => value.Length > 1 && value[0] == EscapeChar && (IsTrigger(value[1]) || value[1] == EscapeChar);

    public static bool NeedsEscape(string? value)
    {
        return !string.IsNullOrEmpty(value) && (IsTrigger(value[0]) || IsEscapedPrefix(value));
    }

    public static string? Escape(string? value)
    {
        return NeedsEscape(value) ? EscapeChar + value : value;
    }

    public static string? Unescape(string? value)
    {
        return value is not null && IsEscapedPrefix(value) ? value[1..] : value;
    }
}
