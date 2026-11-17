namespace VirtoCommerce.CatalogTranslation.Core;

/// <summary><c>--fields</c>: which field groups to export.</summary>
[Flags]
public enum FieldGroups
{
    None = 0,
    Name = 1,
    Description = 2,
    Properties = 4,
    All = Name | Description | Properties,
}

public static class FieldGroupsParser
{
    /// <summary>Parses <c>name,description,properties</c> (singular/plural accepted) or <c>all</c>.</summary>
    public static FieldGroups Parse(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return FieldGroups.All;
        }

        FieldGroups result = FieldGroups.None;
        foreach (string part in text.Split([',', ';', ' '], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            result |= part.ToUpperInvariant() switch
            {
                "ALL" => FieldGroups.All,
                "NAME" or "NAMES" => FieldGroups.Name,
                "DESCRIPTION" or "DESCRIPTIONS" => FieldGroups.Description,
                "PROPERTY" or "PROPERTIES" => FieldGroups.Properties,
                _ => throw new ArgumentException($"Unknown field group '{part}'. Use name, description, properties or all.", nameof(text)),
            };
        }

        return result;
    }

    public static bool Includes(this FieldGroups groups, FieldKind kind) => kind switch
    {
        FieldKind.Name => groups.HasFlag(FieldGroups.Name),
        FieldKind.Description => groups.HasFlag(FieldGroups.Description),
        _ => groups.HasFlag(FieldGroups.Properties),
    };
}

/// <summary>The <c>Status: &lt;lang&gt;</c> column. <c>Outdated</c> needs the server-side core, so it isn't produced.</summary>
public enum TranslationStatus
{
    Missing,
    Translated,
}

/// <summary>A product to export plus its read-only context.</summary>
public sealed record ExportProduct(ProductContent Content, string Name, string? CategoryPath);

/// <summary>One row of the Translations sheet.</summary>
public sealed class ExportRow
{
    public required string ProductCode { get; init; }

    public required string ProductId { get; init; }

    public required string ProductName { get; init; }

    public string? CategoryPath { get; init; }

    public required FieldKey Field { get; init; }

    public required string SourceLanguage { get; init; }

    public required string SourceValue { get; init; }

    public required string SourceDigest { get; init; }

    /// <summary>Current value per target language, in column order; null = not translated.</summary>
    public required IReadOnlyList<KeyValuePair<string, string?>> Translations { get; init; }

    /// <summary>
    /// Q5: <see cref="Core.SourceDigest"/> of each current target value (by language), written to the hidden
    /// <c>Target Digest:</c> columns. Null leaves those cells empty, which turns the check off for the row.
    /// </summary>
    public IReadOnlyDictionary<string, string>? TargetDigests { get; init; }

    public string? TargetDigest(string language) =>
        TargetDigests is not null && TargetDigests.TryGetValue(language, out string? digest) ? digest : null;

    public TranslationStatus Status(string language)
    {
        string? value = Translations.FirstOrDefault(t => string.Equals(t.Key, language, StringComparison.OrdinalIgnoreCase)).Value;
        return string.IsNullOrWhiteSpace(value) ? TranslationStatus.Missing : TranslationStatus.Translated;
    }
}

public sealed class ExportOptions
{
    /// <summary>Target languages, in column order. Must be non-default catalog languages.</summary>
    public required IReadOnlyList<string> Languages { get; init; }

    public FieldGroups Fields { get; init; } = FieldGroups.All;

    /// <summary><c>--status missing</c>: keep only rows with an empty target in at least one selected language (AC4).</summary>
    public bool OnlyMissing { get; init; }
}

/// <summary>Builds the Translations rows: one per product × translatable, owned field with a source text (AC1).</summary>
public static class ExportRowBuilder
{
    /// <summary>Checks <c>--languages</c> against the catalog (BR-1). <c>all</c> or empty = all non-default languages.</summary>
    public static IReadOnlyList<string> ResolveLanguages(string? option, CatalogLanguages catalog)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        if (string.IsNullOrWhiteSpace(option) || option.Trim().Equals("all", StringComparison.OrdinalIgnoreCase))
        {
            return catalog.Targets.Count > 0
                ? catalog.Targets
                : throw new ArgumentException($"The catalog has no languages besides {catalog.Default}; there is nothing to translate.", nameof(option));
        }

        List<string> result = [];
        foreach (string part in option.Split([',', ';', ' '], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (catalog.IsDefault(part))
            {
                throw new ArgumentException($"{part} is the catalog's default (source) language; it can't be a target.", nameof(option));
            }

            string? match = catalog.Targets.FirstOrDefault(t => t.Equals(part, StringComparison.OrdinalIgnoreCase))
                ?? throw new ArgumentException($"Language {part} isn't a language of this catalog. Catalog languages: {string.Join(", ", catalog.Targets)}.", nameof(option));
            if (!result.Contains(match, StringComparer.OrdinalIgnoreCase))
            {
                result.Add(match);
            }
        }

        return result;
    }

    public static IReadOnlyList<ExportRow> Build(IEnumerable<ExportProduct> products, CatalogLanguages catalog, ExportOptions options)
    {
        ArgumentNullException.ThrowIfNull(products);
        ArgumentNullException.ThrowIfNull(catalog);
        ArgumentNullException.ThrowIfNull(options);

        List<ExportRow> rows = [];
        foreach (ExportProduct product in products)
        {
            IEnumerable<FieldContent> fields = product.Content.Fields
                .Where(f => f.NotTranslatableReason is null && !f.IsInherited && !string.IsNullOrWhiteSpace(f.Source) && options.Fields.Includes(f.Key.Kind))
                .OrderBy(f => f.Key.Kind)
                .ThenBy(f => f.Key.Qualifier, StringComparer.OrdinalIgnoreCase)
                .ThenBy(f => f.Key.Index ?? 0);

            foreach (FieldContent field in fields)
            {
                List<KeyValuePair<string, string?>> translations = options.Languages
                    .Select(lang => new KeyValuePair<string, string?>(lang, field.GetTranslation(lang)))
                    .ToList();
                if (options.OnlyMissing && translations.All(t => !string.IsNullOrWhiteSpace(t.Value)))
                {
                    continue;
                }

                rows.Add(new ExportRow
                {
                    ProductCode = product.Content.Code,
                    ProductId = product.Content.Id,
                    ProductName = product.Name,
                    CategoryPath = product.CategoryPath,
                    Field = field.Key,
                    SourceLanguage = catalog.Default,
                    SourceValue = field.Source!,
                    SourceDigest = SourceDigest.Compute(field.Source),
                    Translations = translations,
                    TargetDigests = translations.ToDictionary(t => t.Key, t => SourceDigest.Compute(t.Value), StringComparer.OrdinalIgnoreCase),
                });
            }
        }

        return rows;
    }
}

/// <summary>The <c>Export Info</c> sheet. Import checks <see cref="CatalogId"/> and warns when the file is old.</summary>
public sealed class ExportInfo
{
    public const string CurrentFormatVersion = "1";

    public required Uri PlatformUrl { get; init; }

    public required string CatalogId { get; init; }

    public required string CatalogName { get; init; }

    public required string SourceLanguage { get; init; }

    public required IReadOnlyList<string> TargetLanguages { get; init; }

    /// <summary>The selection options as typed, for the record.</summary>
    public required string Selection { get; init; }

    public required DateTimeOffset ExportedAt { get; init; }

    public required string ExportedBy { get; init; }

    public required string ToolVersion { get; init; }

    public int RowCount { get; init; }

    public int ProductCount { get; init; }

    public string FormatVersion { get; init; } = CurrentFormatVersion;
}
