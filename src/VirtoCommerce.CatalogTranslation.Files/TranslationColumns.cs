namespace VirtoCommerce.CatalogTranslation.Files;

/// <summary>Sheet and column names of the exchange format. The import reader matches on these headers.</summary>
public static class TranslationColumns
{
    public const string TranslationsSheet = "Translations";
    public const string InstructionsSheet = "Instructions";
    public const string ExportInfoSheet = "Export Info";

    public const string ProductCode = "Product Code";
    public const string ProductId = "Product Id";
    public const string ProductName = "Product Name";
    public const string CategoryPath = "Category Path";
    public const string Field = "Field";
    public const string FieldType = "Field Type";
    public const string SourceLanguage = "Source Language";
    public const string SourceValue = "Source Value";
    public const string SourceDigest = "Source Digest";
    public const string TranslationPrefix = "Translation: ";
    public const string StatusPrefix = "Status: ";

    /// <summary>
    /// Refinement Q5, hidden: digest of each target value at export time. Import reports a row Stale when the value in
    /// the catalog has changed since and the cell would change it again. Optional on import: older files lack it.
    /// </summary>
    public const string TargetDigestPrefix = "Target Digest: ";

    /// <summary>The read-only context columns A–I, in order.</summary>
    public static IReadOnlyList<string> Fixed { get; } =
        [ProductCode, ProductId, ProductName, CategoryPath, Field, FieldType, SourceLanguage, SourceValue, SourceDigest];

    /// <summary>Fixed columns, then per language one <c>Translation:</c>, one <c>Status:</c> and one <c>Target Digest:</c> column, grouped by kind.</summary>
    public static IReadOnlyList<string> Headers(IReadOnlyList<string> languages)
    {
        ArgumentNullException.ThrowIfNull(languages);
        return [.. Fixed, .. languages.Select(l => TranslationPrefix + l), .. languages.Select(l => StatusPrefix + l), .. languages.Select(l => TargetDigestPrefix + l)];
    }

    /// <summary>Columns kept out of sight in the workbooks: Source Digest and the Target Digest columns.</summary>
    public static bool IsHidden(string header) =>
        string.Equals(header, SourceDigest, StringComparison.OrdinalIgnoreCase) || header.StartsWith(TargetDigestPrefix, StringComparison.OrdinalIgnoreCase);

    /// <summary>Excel's limit for the text in one cell.</summary>
    public const int MaxCellLength = 32_767;
}

/// <summary>A value can't be written in the requested format.</summary>
public sealed class ExportFormatException : Exception
{
    public ExportFormatException()
    {
    }

    public ExportFormatException(string message)
        : base(message)
    {
    }

    public ExportFormatException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}
