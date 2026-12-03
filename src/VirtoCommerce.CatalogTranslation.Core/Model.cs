namespace VirtoCommerce.CatalogTranslation.Core;

/// <summary>The catalog's languages: the default (source) language and all others.</summary>
public sealed class CatalogLanguages
{
    private readonly HashSet<string> _all;

    public CatalogLanguages(string defaultLanguage, IEnumerable<string> otherLanguages)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(defaultLanguage);
        ArgumentNullException.ThrowIfNull(otherLanguages);

        Default = defaultLanguage.Trim();
        _all = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { Default };
        Targets = otherLanguages.Select(l => l.Trim()).Where(l => l.Length > 0 && _all.Add(l)).ToList();
    }

    public string Default { get; }

    /// <summary>All non-default languages, in catalog order.</summary>
    public IReadOnlyList<string> Targets { get; }

    public bool IsDefault(string language) => string.Equals(language?.Trim(), Default, StringComparison.OrdinalIgnoreCase);

    public bool Contains(string language) => language is not null && _all.Contains(language.Trim());

    public bool IsTarget(string language) => Contains(language) && !IsDefault(language);
}

/// <summary>
/// One translatable field of a product as it is now in the catalog: the source (default-language) text and the
/// values per target language that the product itself owns.
/// </summary>
public sealed class FieldContent
{
    private readonly Dictionary<string, string> _translations = new(StringComparer.OrdinalIgnoreCase);

    public required FieldKey Key { get; init; }

    /// <summary>Default-language text. For <c>name</c>: the localized default-language name, else the base name.</summary>
    public string? Source { get; init; }

    /// <summary>Current values by language code (case-insensitive). Missing or empty = not translated.</summary>
    public IReadOnlyDictionary<string, string> Translations
    {
        get => _translations;
        init
        {
            ArgumentNullException.ThrowIfNull(value);
            foreach ((string lang, string text) in value)
            {
                _translations[lang] = text;
            }
        }
    }

    /// <summary>
    /// BR-9: the variation shows this value only because it inherits it from its main product
    /// (value-level <c>isInherited</c>). Writing would create an owned copy, so import skips it.
    /// </summary>
    public bool IsInherited { get; init; }

    /// <summary>BR-5: set when the field can't be translated (dictionary or non-multilanguage property).</summary>
    public string? NotTranslatableReason { get; init; }

    public string? GetTranslation(string language) => _translations.TryGetValue(language, out string? v) ? v : null;
}

/// <summary>A product's translatable content, read fresh from the catalog right before merging.</summary>
public sealed class ProductContent
{
    private readonly Dictionary<FieldKey, FieldContent> _fields = [];

    public required string Id { get; init; }

    public required string Code { get; init; }

    /// <summary>Code of the main product when this product is a variation.</summary>
    public string? MainProductCode { get; init; }

    public IReadOnlyCollection<FieldContent> Fields
    {
        get => _fields.Values;
        init
        {
            ArgumentNullException.ThrowIfNull(value);
            foreach (FieldContent f in value)
            {
                _fields[f.Key] = f;
            }
        }
    }

    public FieldContent? GetField(FieldKey key) => _fields.TryGetValue(key, out FieldContent? f) ? f : null;
}

/// <summary>One row of an imported Translations sheet.</summary>
public sealed class ImportRow
{
    private readonly Dictionary<string, string?> _translations = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, string> _targetDigests = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>1-based row number in the file, for messages.</summary>
    public int RowNumber { get; init; }

    public required string ProductCode { get; init; }

    public string? ProductId { get; init; }

    /// <summary>The raw <c>Field</c> cell; parsed by the merge engine so a bad value becomes a row error.</summary>
    public required string Field { get; init; }

    public string? SourceDigest { get; init; }

    /// <summary>Cells of the <c>Translation: &lt;lang&gt;</c> columns as literal text (the reader has already undone any CSV formula escape). Null or blank = empty.</summary>
    public IReadOnlyDictionary<string, string?> Translations
    {
        get => _translations;
        init
        {
            ArgumentNullException.ThrowIfNull(value);
            foreach ((string lang, string? text) in value)
            {
                _translations[lang.Trim()] = text;
            }
        }
    }

    /// <summary>
    /// Optional (refinement Q5): digest of each target value at export time. When present and the current target has
    /// a different digest, the row is <see cref="RowAction.Stale"/>.
    /// </summary>
    public IReadOnlyDictionary<string, string> TargetDigests
    {
        get => _targetDigests;
        init
        {
            ArgumentNullException.ThrowIfNull(value);
            foreach ((string lang, string digest) in value)
            {
                _targetDigests[lang.Trim()] = digest;
            }
        }
    }
}
