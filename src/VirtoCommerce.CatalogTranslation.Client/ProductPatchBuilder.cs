using System.Text.Json;
using System.Text.Json.Serialization;

using VirtoCommerce.CatalogTranslation.Core;

namespace VirtoCommerce.CatalogTranslation.Client;

/// <summary>One JSON Patch operation. <see cref="Value"/> is always serialized, so <c>"value": null</c> reaches the server.</summary>
public sealed record PatchOperation(
    [property: JsonPropertyName("op")] string Op,
    [property: JsonPropertyName("path")] string Path,
    [property: JsonPropertyName("value"), JsonIgnore(Condition = JsonIgnoreCondition.Never)] object? Value = null);

/// <summary>The changes for one product.</summary>
public sealed record ProductPatch(string ProductId, string ProductCode, IReadOnlyList<PatchOperation> Operations);

/// <summary>
/// Builds the JSON Patch for one product from the merge decisions, against the product as just read
/// (payloads frozen in Phase 0, finding S1):
/// <list type="bullet">
/// <item>Every document starts with <c>replace /id</c> (bulk PATCH needs it) and <c>replace /variations null</c>
/// (finding F8: otherwise saving a product with variations fails with a duplicate key).</item>
/// <item>Names: <c>/localizedName/values/{lang}</c>.</item>
/// <item>Descriptions: <c>replace /reviews/{i}/content</c>, <c>remove /reviews/{i}</c>, <c>add /reviews/-</c>.
/// Replaces first, then removes from the highest index down, then adds, so indices stay valid.</item>
/// <item>Properties: <c>replace /properties/{i}/values</c> with the full merged list of all languages (never the
/// language endpoint, finding F1).</item>
/// <item>Guards: <c>test</c> ops pin each index (review id, property name) and each replaced or removed value to what
/// was read. If the product changed in between, the platform rejects the whole document and nothing is saved.</item>
/// </list>
/// </summary>
internal static class ProductPatchBuilder
{
    public static ProductPatch? Build(ProductDto product, IEnumerable<(FieldKey Field, LanguageDecision Decision)> changes)
    {
        List<(FieldKey Field, LanguageDecision Decision)> writes = changes.Where(c => c.Decision.IsWrite).ToList();
        if (writes.Count == 0)
        {
            return null;
        }

        List<PatchOperation> ops =
        [
            new("replace", "/id", product.Id),
            new("replace", "/variations", null),
        ];
        AddNames(product, writes.Where(w => w.Field.Kind == FieldKind.Name).Select(w => w.Decision).ToList(), ops);
        AddReviews(product, writes.Where(w => w.Field.Kind == FieldKind.Description).ToList(), ops);
        AddProperties(product, writes.Where(w => w.Field.Kind == FieldKind.Property).ToList(), ops);
        return new ProductPatch(product.Id!, product.Code ?? product.Id!, ops);
    }

    private static void AddNames(ProductDto product, List<LanguageDecision> decisions, List<PatchOperation> ops)
    {
        if (decisions.Count == 0)
        {
            return;
        }

        Dictionary<string, string?>? values = product.LocalizedName?.Values;
        if (values is null)
        {
            Dictionary<string, string> all = decisions.Where(d => d.Action == RowAction.Apply).ToDictionary(d => d.Language, d => d.NewValue!);
            ops.Add(new("replace", "/localizedName", new { values = all }));
            return;
        }

        foreach (LanguageDecision d in decisions)
        {
            string? key = values.Keys.FirstOrDefault(k => string.Equals(k, d.Language, StringComparison.OrdinalIgnoreCase));
            string path = "/localizedName/values/" + Escape(key ?? d.Language);
            if (key is not null && values[key] is { } current)
            {
                ops.Add(new("test", path, current));
            }

            if (d.Action == RowAction.Delete)
            {
                if (key is not null)
                {
                    ops.Add(new("remove", path));
                }
            }
            else
            {
                ops.Add(new(key is null ? "add" : "replace", path, d.NewValue));
            }
        }
    }

    private static void AddReviews(ProductDto product, List<(FieldKey Field, LanguageDecision Decision)> writes, List<PatchOperation> ops)
    {
        ReviewDto[] reviews = product.Reviews ?? [];
        List<PatchOperation> replaces = [];
        List<(int Index, List<PatchOperation> Ops)> removes = [];
        List<PatchOperation> adds = [];

        foreach ((FieldKey field, LanguageDecision d) in writes)
        {
            int i = Array.FindIndex(reviews, r => !r.IsInherited
                && string.Equals(r.ReviewType?.Trim(), field.Qualifier, StringComparison.OrdinalIgnoreCase)
                && string.Equals(r.LanguageCode?.Trim(), d.Language, StringComparison.OrdinalIgnoreCase));
            if (i < 0)
            {
                if (d.Action == RowAction.Apply)
                {
                    // the source review's spelling of the type, e.g. FullReview
                    string type = reviews.FirstOrDefault(r => string.Equals(r.ReviewType?.Trim(), field.Qualifier, StringComparison.OrdinalIgnoreCase))?.ReviewType?.Trim() ?? field.Qualifier!;
                    adds.Add(new("add", "/reviews/-", new { languageCode = d.Language, reviewType = type, content = d.NewValue }));
                }

                continue;
            }

            List<PatchOperation> guard = Guard(reviews[i], i);
            if (d.Action == RowAction.Delete)
            {
                removes.Add((i, [.. guard, new("remove", $"/reviews/{i}")]));
            }
            else
            {
                replaces.AddRange(guard);
                replaces.Add(new("replace", $"/reviews/{i}/content", d.NewValue));
            }
        }

        // an index can't be tested for absence: pin the whole list, so a review of the same type and language added
        // in the back office meanwhile fails the save instead of ending up twice (verified on platform 3.1096)
        if (adds.Count > 0)
        {
            ops.Add(new("test", "/reviews", reviews));
        }

        ops.AddRange(replaces);
        ops.AddRange(removes.OrderByDescending(r => r.Index).SelectMany(r => r.Ops));
        ops.AddRange(adds);
    }

    private static List<PatchOperation> Guard(ReviewDto review, int i)
    {
        List<PatchOperation> guard = [];
        if (review.Id is not null)
        {
            guard.Add(new("test", $"/reviews/{i}/id", review.Id));
        }

        if (review.Content is not null)
        {
            guard.Add(new("test", $"/reviews/{i}/content", review.Content));
        }

        return guard;
    }

    private static void AddProperties(ProductDto product, List<(FieldKey Field, LanguageDecision Decision)> writes, List<PatchOperation> ops)
    {
        PropertyDto[] properties = product.Properties ?? [];
        foreach (IGrouping<string, (FieldKey Field, LanguageDecision Decision)> group in writes.GroupBy(w => w.Field.Qualifier!, StringComparer.OrdinalIgnoreCase))
        {
            int pi = Array.FindIndex(properties, p => string.Equals(p.Name?.Trim(), group.Key, StringComparison.OrdinalIgnoreCase));
            if (pi < 0)
            {
                continue;
            }

            PropertyDto property = properties[pi];

            // the whole list is replaced, so pin every own value as read (index in the full list, inherited ones
            // included), before the edits below change the value objects. A test on the whole array fails even when
            // nothing changed (verified on platform 3.1096). A value appended meanwhile can't be detected: JSON Patch
            // has no test for absence.
            ops.Add(new("test", $"/properties/{pi}/name", property.Name));
            PropertyValueDto[] all = property.Values ?? [];
            for (int j = 0; j < all.Length; j++)
            {
                if (!all[j].IsInherited && Id(all[j]) is { } id)
                {
                    ops.Add(new("test", $"/properties/{pi}/values/{j}/id", id));
                    ops.Add(new("test", $"/properties/{pi}/values/{j}/value", all[j].Value.Clone()));
                }
            }

            // inherited values aren't stored on this product; writing them would create owned copies
            List<PropertyValueDto?> values = (property.Values ?? []).Where(v => !v.IsInherited).Cast<PropertyValueDto?>().ToList();
            PropertyValueDto? template = values.FirstOrDefault();
            List<PropertyValueDto?> original = [.. values];

            // [n] is the n-th non-empty value of the language as read (the same count as ProductMapper), so positions
            // come from the read, not from the edited list. MergeEngine.Plan has already rejected writes that would
            // leave a gap or move later values.
            List<(string? Language, bool HasText)> read = values.Select(v => (v!.LanguageCode?.Trim(), !string.IsNullOrWhiteSpace(ProductMapper.Text(v.Value)))).ToList();
            foreach ((FieldKey field, LanguageDecision d) in group.OrderBy(w => w.Field.Index ?? 1))
            {
                List<int> positions = read.Select((x, i) => (x, i))
                    .Where(x => x.x.HasText && string.Equals(x.x.Language, d.Language, StringComparison.OrdinalIgnoreCase))
                    .Select(x => x.i).ToList();
                int n = (field.Index ?? 1) - 1;
                if (d.Action == RowAction.Delete)
                {
                    if (n < positions.Count)
                    {
                        values[positions[n]] = null;
                    }
                }
                else if (n < positions.Count)
                {
                    values[positions[n]]!.Value = JsonSerializer.SerializeToElement(d.NewValue);
                }
                else
                {
                    // the platform returns a property's values sorted by id: the new value's id must sort after the
                    // language's existing values and after the values added before it, or [n] pairs differently next time
                    string? floor = positions.Select(i => Id(values[i]) ?? Id(original[i])).Where(id => id is not null).Max(StringComparer.Ordinal);
                    values.Add(NewValue(property, template, d.Language, d.NewValue!, ValueIds.Next(floor)));
                }
            }

            ops.Add(new("replace", $"/properties/{pi}/values", values.Where(v => v is not null).ToList()));
        }
    }

    private static string? Id(PropertyValueDto? value) =>
        value?.Extra is { } extra && extra.TryGetValue("id", out JsonElement id) && id.ValueKind == JsonValueKind.String ? id.GetString() : null;

    private static PropertyValueDto NewValue(PropertyDto property, PropertyValueDto? template, string language, string text, string id)
    {
        string[] own = ["id", "valueId", "alias", "createdDate", "modifiedDate", "createdBy", "modifiedBy", "outerId"];
        Dictionary<string, JsonElement> extra = template?.Extra?.Where(kv => !own.Contains(kv.Key, StringComparer.OrdinalIgnoreCase))
            .ToDictionary(kv => kv.Key, kv => kv.Value) ?? [];
        extra["id"] = JsonSerializer.SerializeToElement(id);
        extra.TryAdd("propertyId", JsonSerializer.SerializeToElement(property.Id));
        extra.TryAdd("propertyName", JsonSerializer.SerializeToElement(property.Name));
        extra.TryAdd("valueType", JsonSerializer.SerializeToElement(property.ValueType ?? "ShortText"));
        return new PropertyValueDto { LanguageCode = language, Value = JsonSerializer.SerializeToElement(text), Extra = extra };
    }

    /// <summary>JSON Pointer escaping (RFC 6901): <c>~</c> → <c>~0</c>, <c>/</c> → <c>~1</c>.</summary>
    internal static string Escape(string segment) => segment.Replace("~", "~0", StringComparison.Ordinal).Replace("/", "~1", StringComparison.Ordinal);
}

/// <summary>
/// Ids for new property values that sort (ordinally) in the order they are created: UUID version 7 layout with a
/// monotonic 12-bit counter in place of random bits, so two values added in the same millisecond keep their order.
/// </summary>
internal static class ValueIds
{
    private static readonly object Gate = new();
    private static long _lastMs;
    private static int _sequence;

    internal static Func<DateTimeOffset> Clock { get; set; } = static () => DateTimeOffset.UtcNow;

    /// <summary>The next id, greater than <paramref name="floor"/> (an existing id the new one must follow).</summary>
    public static string Next(string? floor)
    {
        long ms;
        int sequence;
        lock (Gate)
        {
            ms = Math.Max(Clock().ToUnixTimeMilliseconds(), _lastMs);
            if (ms == _lastMs)
            {
                if (++_sequence > 0xFFF)
                {
                    ms++;
                    _sequence = 0;
                }
            }
            else
            {
                _sequence = 0;
            }

            _lastMs = ms;
            sequence = _sequence;
        }

        Span<byte> random = stackalloc byte[8];
        System.Security.Cryptography.RandomNumberGenerator.Fill(random);
        random[0] = (byte)(0x80 | (random[0] & 0x3F));
        string id = string.Create(System.Globalization.CultureInfo.InvariantCulture,
            $"{ms >> 16:x8}-{ms & 0xFFFF:x4}-{0x7000 | sequence:x4}-{Convert.ToHexString(random[..2]).ToLowerInvariant()}-{Convert.ToHexString(random[2..]).ToLowerInvariant()}");

        // ids from older platforms (random GUIDs) can sort above a new time-based id: extend the floor instead
        return floor is not null && string.CompareOrdinal(id, floor) <= 0
            ? string.Create(System.Globalization.CultureInfo.InvariantCulture, $"{floor}-{ms & 0xFFFFFF:x6}{sequence:x3}")
            : id;
    }
}
