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

    /// <summary>The read-only context columns A–I, in order.</summary>
    public static IReadOnlyList<string> Fixed { get; } =
        [ProductCode, ProductId, ProductName, CategoryPath, Field, FieldType, SourceLanguage, SourceValue, SourceDigest];

    /// <summary>Fixed columns, then one <c>Translation:</c> column per language, then one <c>Status:</c> column per language.</summary>
    public static IReadOnlyList<string> Headers(IReadOnlyList<string> languages)
    {
        ArgumentNullException.ThrowIfNull(languages);
        return [.. Fixed, .. languages.Select(l => TranslationPrefix + l), .. languages.Select(l => StatusPrefix + l)];
    }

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
