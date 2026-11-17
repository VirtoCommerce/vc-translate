namespace VirtoCommerce.CatalogTranslation.Core;

/// <summary>What import does with one cell (row × language). The results workbook shows these per language.</summary>
public enum RowAction
{
    /// <summary>The new value is written.</summary>
    Apply,

    /// <summary>Nothing to write: empty cell, identical value, or nothing to delete.</summary>
    Unchanged,

    /// <summary><c>[DELETE]</c>: the current value is removed.</summary>
    Delete,

    /// <summary>BR-3: the source (or, with Q5, the target) changed since export; not applied.</summary>
    Stale,

    /// <summary>The row or cell is invalid; not applied. Counts toward exit code 2.</summary>
    Error,

    /// <summary>BR-5 / BR-9: the field can't be written by this tool.</summary>
    Skipped,
}

/// <summary>The decision for one language of one row.</summary>
public sealed record LanguageDecision(string Language, RowAction Action, string? NewValue = null, string? Message = null)
{
    /// <summary>True when the row was stale but <see cref="MergeOptions.AcceptStale"/> let it through; the CLI logs these.</summary>
    public bool StaleOverridden { get; init; }

    /// <summary>True when the catalog must be written for this cell.</summary>
    public bool IsWrite => Action is RowAction.Apply or RowAction.Delete;
}

/// <summary>The decisions for one imported row.</summary>
public sealed record RowDecision(ImportRow Row, ProductContent? Product, FieldKey? Field, IReadOnlyList<LanguageDecision> Languages)
{
    public bool HasWrites => Languages.Any(l => l.IsWrite);
}

public sealed class MergeOptions
{
    public static MergeOptions Default { get; } = new();

    /// <summary><c>--accept-stale</c>: apply rows whose source changed since export (BR-3). Each override is flagged.</summary>
    public bool AcceptStale { get; init; }

    public HtmlAllowList Html { get; init; } = HtmlAllowList.Default;
}

/// <summary>
/// Import merge rules as a pure function of (row, current product, catalog languages, options).
/// No I/O: the caller reads products and writes the resulting changes.
/// </summary>
/// <remarks>
/// Order of checks for each language cell:
/// <list type="number">
/// <item>Row errors (BR-4): bad field key, unknown product, id/code mismatch, unknown field, duplicate row → Error.</item>
/// <item>BR-1: default language or a language the catalog doesn't have → Error (only when the cell isn't empty).</item>
/// <item>BR-2: empty cell → Unchanged (keep the current value).</item>
/// <item>BR-5: not translatable → Skipped. BR-9: inherited by a variation → Skipped.</item>
/// <item>BR-3: missing or mismatching Source Digest → Error / Stale (unless <see cref="MergeOptions.AcceptStale"/>); Q5 target digest likewise.</item>
/// <item>BR-2: <c>[DELETE]</c> → Delete, or Unchanged when there is nothing to delete.</item>
/// <item>BR-6: description HTML outside the allow-list → Error.</item>
/// <item>BR-2/BR-7: equal to the current value after normalization → Unchanged; otherwise Apply.</item>
/// </list>
/// Cell text is normalized (<see cref="TextNormalizer"/>) before comparison and writing. It must already be literal:
/// undoing the BR-8 formula escape is the file reader's job (CSV only; XLSX uses Excel's quote prefix).
/// </remarks>
public static class MergeEngine
{
    public const string DeleteMarker = "[DELETE]";

    /// <summary>Evaluates many rows, resolving each row's product with <paramref name="resolveProduct"/>, and flags duplicate rows.</summary>
    public static IReadOnlyList<RowDecision> Plan(
        IEnumerable<ImportRow> rows,
        Func<ImportRow, ProductContent?> resolveProduct,
        CatalogLanguages languages,
        MergeOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(rows);
        ArgumentNullException.ThrowIfNull(resolveProduct);

        Dictionary<(string Code, FieldKey Field), int> seen = new(new CodeFieldComparer());
        List<RowDecision> result = [];
        foreach (ImportRow row in rows)
        {
            if (FieldKey.TryParse(row.Field, out FieldKey? key))
            {
                (string, FieldKey) id = (row.ProductCode.Trim(), key);
                if (seen.TryGetValue(id, out int firstRow))
                {
                    result.Add(RowError(row, null, key, $"Duplicate row: product {row.ProductCode}, field {key} already appears in row {firstRow}."));
                    continue;
                }

                seen[id] = row.RowNumber;
            }

            result.Add(Evaluate(row, resolveProduct(row), languages, options));
        }

        RejectListGaps(result);
        return result;
    }

    /// <summary>
    /// <c>property:Name[n]</c> pairs the n-th value of each language with the n-th source value by position: a
    /// language's values must stay a gap-free prefix. A write that would leave a gap (filling [3] while [2] stays
    /// empty) or move later values up (deleting [1] while [2] stays) would pair them with other source values on the
    /// next export, so it becomes an Error. Needs all rows of a product, as <see cref="Plan"/> gets them.
    /// </summary>
    private static void RejectListGaps(List<RowDecision> decisions)
    {
        List<IGrouping<string, int>> groups = Enumerable.Range(0, decisions.Count)
            .Where(i => decisions[i].Product is not null && decisions[i].Field is { Kind: FieldKind.Property, Index: not null })
            .GroupBy(i => decisions[i].Product!.Code + "\u0001" + decisions[i].Field!.Qualifier, StringComparer.OrdinalIgnoreCase)
            .ToList();
        foreach (IGrouping<string, int> group in groups)
        {
            ProductContent product = decisions[group.First()].Product!;
            string property = decisions[group.First()].Field!.Qualifier!;
            int count = 0;
            while (product.GetField(FieldKey.Property(property, count + 1)) is not null)
            {
                count++;
            }

            foreach (string language in group.SelectMany(i => decisions[i].Languages).Where(l => l.IsWrite).Select(l => l.Language).Distinct(StringComparer.OrdinalIgnoreCase).ToList())
            {
                // repeat: rejecting one write can expose a gap for another
                bool changed = true;
                while (changed)
                {
                    changed = false;
                    bool[] present = new bool[count + 1];
                    for (int k = 1; k <= count; k++)
                    {
                        present[k] = !string.IsNullOrWhiteSpace(product.GetField(FieldKey.Property(property, k))!.GetTranslation(language));
                    }

                    List<(int ListIndex, int Position, LanguageDecision Decision)> writes = [];
                    foreach (int i in group)
                    {
                        RowDecision d = decisions[i];
                        if (d.Languages.FirstOrDefault(l => l.IsWrite && string.Equals(l.Language, language, StringComparison.OrdinalIgnoreCase)) is { } w && d.Field!.Index <= count)
                        {
                            writes.Add((i, d.Field!.Index!.Value, w));
                            present[d.Field.Index.Value] = w.Action == RowAction.Apply;
                        }
                    }

                    foreach ((int i, int k, LanguageDecision w) in writes)
                    {
                        string? message = w.Action == RowAction.Apply
                            ? Enumerable.Range(1, k - 1).FirstOrDefault(j => !present[j]) is int gap and > 0
                                ? $"{language} has no value for {property}[{gap}], so this one can't be stored as {property}[{k}]: list values are paired with the source by position. Translate the earlier values too."
                                : null
                            : Enumerable.Range(k + 1, count - k).Any(j => present[j])
                                ? $"Deleting {property}[{k}] would move the later {language} values up a position, pairing them with other source values. Delete from the last value, or type the corrected text instead."
                                : null;
                        if (message is not null)
                        {
                            RowDecision d = decisions[i];
                            decisions[i] = d with
                            {
                                Languages = d.Languages.Select(l => ReferenceEquals(l, w) ? l with { Action = RowAction.Error, NewValue = null, Message = message } : l).ToList(),
                            };
                            changed = true;
                            break;
                        }
                    }
                }
            }
        }
    }

    public static RowDecision Evaluate(ImportRow row, ProductContent? product, CatalogLanguages languages, MergeOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(row);
        ArgumentNullException.ThrowIfNull(languages);
        options ??= MergeOptions.Default;

        if (!FieldKey.TryParse(row.Field, out FieldKey? key))
        {
            return RowError(row, product, null, $"Unknown field '{row.Field}'. Expected name, description:<ReviewType> or property:<Name>[n].");
        }

        if (product is null)
        {
            return RowError(row, null, key, $"Unknown product code '{row.ProductCode}'.");
        }

        if (!string.IsNullOrWhiteSpace(row.ProductId) && !string.Equals(row.ProductId.Trim(), product.Id, StringComparison.OrdinalIgnoreCase))
        {
            return RowError(row, product, key, $"Product Id '{row.ProductId}' doesn't belong to product code '{row.ProductCode}' (id {product.Id}).");
        }

        FieldContent? field = product.GetField(key);
        if (field is null)
        {
            string what = key.Kind == FieldKind.Property ? "property" : "field";
            return RowError(row, product, key, $"Product {product.Code} has no {what} {key}.");
        }

        List<LanguageDecision> decisions = [];
        foreach ((string language, string? cell) in row.Translations)
        {
            decisions.Add(EvaluateCell(row, product, field, language, cell, languages, options));
        }

        return new RowDecision(row, product, key, decisions);
    }

    private static LanguageDecision EvaluateCell(
        ImportRow row, ProductContent product, FieldContent field, string language, string? cell, CatalogLanguages languages, MergeOptions options)
    {
        bool empty = string.IsNullOrWhiteSpace(cell);

        // BR-1
        if (!languages.IsTarget(language))
        {
            if (empty)
            {
                return new LanguageDecision(language, RowAction.Unchanged, Message: "Empty cell");
            }

            return languages.IsDefault(language)
                ? new LanguageDecision(language, RowAction.Error, Message: $"{language} is the catalog's default (source) language and can't be written by import.")
                : new LanguageDecision(language, RowAction.Error, Message: $"Language {language} isn't a language of this catalog.");
        }

        // BR-2: empty keeps
        if (empty)
        {
            return new LanguageDecision(language, RowAction.Unchanged, Message: "Empty cell: current value kept");
        }

        // BR-5, BR-9
        if (field.NotTranslatableReason is not null)
        {
            return new LanguageDecision(language, RowAction.Skipped, Message: field.NotTranslatableReason);
        }

        if (field.IsInherited)
        {
            string from = product.MainProductCode is null ? "the main product" : $"parent {product.MainProductCode}";
            return new LanguageDecision(language, RowAction.Skipped, Message: $"Inherited from {from}; translate it on the main product.");
        }

        string? current = field.GetTranslation(language);

        // BR-3 (+ Q5)
        bool staleOverridden = false;
        if (string.IsNullOrWhiteSpace(row.SourceDigest))
        {
            return new LanguageDecision(language, RowAction.Error, Message: "Source Digest is missing; export the file again.");
        }

        if (!SourceDigest.Matches(row.SourceDigest, field.Source))
        {
            if (!options.AcceptStale)
            {
                return new LanguageDecision(language, RowAction.Stale, Message: "The source text changed after export; check the translation or use --accept-stale.");
            }

            staleOverridden = true;
        }

        // Q5: checked only when the cell would change the value, so re-importing a file that was already applied
        // (the target now differs from export time because of that import) stays Unchanged
        bool targetChanged = row.TargetDigests.TryGetValue(language, out string? targetDigest) && !string.IsNullOrWhiteSpace(targetDigest)
            && !SourceDigest.Matches(targetDigest, current);
        string value = TextNormalizer.Normalize(cell);
        bool delete = string.Equals(value, DeleteMarker, StringComparison.OrdinalIgnoreCase);
        bool noChange = delete ? string.IsNullOrWhiteSpace(current) : TextNormalizer.AreEquivalent(value, current);
        if (targetChanged && !noChange)
        {
            if (!options.AcceptStale)
            {
                return new LanguageDecision(language, RowAction.Stale, Message: $"The {language} value was changed in the catalog after export; use --accept-stale to overwrite it.");
            }

            staleOverridden = true;
        }

        string staleNote = staleOverridden ? " (stale, accepted with --accept-stale)" : string.Empty;

        // BR-2: [DELETE]
        if (delete)
        {
            return noChange
                ? new LanguageDecision(language, RowAction.Unchanged, Message: "Nothing to delete" + staleNote) { StaleOverridden = staleOverridden }
                : new LanguageDecision(language, RowAction.Delete, Message: staleOverridden ? staleNote.Trim() : null) { StaleOverridden = staleOverridden };
        }

        // BR-6
        if (field.Key.Kind == FieldKind.Description)
        {
            HtmlValidationResult html = options.Html.Validate(value);
            if (!html.IsValid)
            {
                return new LanguageDecision(language, RowAction.Error, Message: html.ToString());
            }
        }

        // BR-2 / BR-7
        if (noChange)
        {
            return new LanguageDecision(language, RowAction.Unchanged, Message: "Same as the current value" + staleNote) { StaleOverridden = staleOverridden };
        }

        return new LanguageDecision(language, RowAction.Apply, value, staleOverridden ? staleNote.Trim() : null) { StaleOverridden = staleOverridden };
    }

    private static RowDecision RowError(ImportRow row, ProductContent? product, FieldKey? key, string message)
    {
        List<LanguageDecision> decisions = row.Translations.Keys
            .Select(lang => new LanguageDecision(lang, RowAction.Error, Message: message))
            .ToList();
        return new RowDecision(row, product, key, decisions);
    }

    private sealed class CodeFieldComparer : IEqualityComparer<(string Code, FieldKey Field)>
    {
        public bool Equals((string Code, FieldKey Field) x, (string Code, FieldKey Field) y)
        {
            return string.Equals(x.Code, y.Code, StringComparison.OrdinalIgnoreCase) && x.Field.Equals(y.Field);
        }

        public int GetHashCode((string Code, FieldKey Field) obj)
        {
            return HashCode.Combine(StringComparer.OrdinalIgnoreCase.GetHashCode(obj.Code), obj.Field);
        }
    }
}
