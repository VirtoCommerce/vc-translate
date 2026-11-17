using System.Globalization;
using System.Text.Json;

using VirtoCommerce.CatalogTranslation.Core;

namespace VirtoCommerce.CatalogTranslation.Client;

/// <summary>
/// Turns a product read with <c>plenty?respGroup=ItemInfo,ItemProperties,ItemEditorialReviews</c> into
/// <see cref="ProductContent"/>. Export and import use the same mapping, so the field keys always agree.
/// </summary>
/// <remarks>
/// <list type="bullet">
/// <item><c>name</c>: source = default-language localized name, else the base name (story scope table).</item>
/// <item><c>description:{Type}</c>: one field per review type that has a default-language review.</item>
/// <item><c>property:{Name}</c>: multilanguage, non-dictionary properties; multivalue ones get <c>[n]</c>, pairing the
/// n-th value of every language in the order the API returns them. Other properties are mapped with a
/// <see cref="FieldContent.NotTranslatableReason"/> so import reports them as Skipped (BR-5).</item>
/// <item>Ownership (BR-9) comes from the value-level <c>isInherited</c> of the source value (finding S3).</item>
/// <item>A field exists only when its source text isn't empty; there is nothing to translate otherwise.</item>
/// <item>Values without a language code count as the default language.</item>
/// </list>
/// </remarks>
internal static class ProductMapper
{
    public static ProductContent Map(ProductDto product, CatalogLanguages languages, string? mainProductCode)
    {
        List<FieldContent> fields = [];
        AddName(product, languages, fields);
        AddDescriptions(product, languages, fields);
        AddProperties(product, languages, fields);
        return new ProductContent
        {
            Id = product.Id ?? string.Empty,
            Code = product.Code ?? string.Empty,
            MainProductCode = mainProductCode,
            Fields = fields,
        };
    }

    public static string? DefaultName(ProductDto product, CatalogLanguages languages)
    {
        string? localized = Lookup(product.LocalizedName?.Values, languages.Default);
        return string.IsNullOrWhiteSpace(localized) ? product.Name : localized;
    }

    private static void AddName(ProductDto product, CatalogLanguages languages, List<FieldContent> fields)
    {
        string? source = DefaultName(product, languages);
        if (string.IsNullOrWhiteSpace(source))
        {
            return;
        }

        Dictionary<string, string> translations = new(StringComparer.OrdinalIgnoreCase);
        foreach ((string lang, string? text) in product.LocalizedName?.Values ?? [])
        {
            if (!languages.IsDefault(lang) && !string.IsNullOrWhiteSpace(text))
            {
                translations[lang] = text;
            }
        }

        fields.Add(new FieldContent { Key = FieldKey.Name, Source = source, Translations = translations });
    }

    private static void AddDescriptions(ProductDto product, CatalogLanguages languages, List<FieldContent> fields)
    {
        IEnumerable<IGrouping<string, ReviewDto>> byType = (product.Reviews ?? [])
            .Where(r => !string.IsNullOrWhiteSpace(r.ReviewType))
            .GroupBy(r => r.ReviewType!.Trim(), StringComparer.OrdinalIgnoreCase)
            .OrderBy(g => g.Key, StringComparer.OrdinalIgnoreCase);

        foreach (IGrouping<string, ReviewDto> group in byType)
        {
            ReviewDto? source = group.FirstOrDefault(r => IsDefault(r.LanguageCode, languages) && !string.IsNullOrWhiteSpace(r.Content));
            if (source is null)
            {
                continue;
            }

            Dictionary<string, string> translations = new(StringComparer.OrdinalIgnoreCase);
            foreach (ReviewDto r in group.Where(r => !IsDefault(r.LanguageCode, languages) && !string.IsNullOrWhiteSpace(r.Content)))
            {
                translations.TryAdd(r.LanguageCode!.Trim(), r.Content!);
            }

            fields.Add(new FieldContent
            {
                Key = FieldKey.Description(group.Key),
                Source = source.Content,
                Translations = translations,
                IsInherited = source.IsInherited,
            });
        }
    }

    private static void AddProperties(ProductDto product, CatalogLanguages languages, List<FieldContent> fields)
    {
        foreach (PropertyDto property in (product.Properties ?? []).Where(p => !string.IsNullOrWhiteSpace(p.Name)).OrderBy(p => p.Name, StringComparer.OrdinalIgnoreCase))
        {
            string name = property.Name!.Trim();
            string? reason = property.Dictionary
                ? $"Property {name} is a dictionary property; translate its dictionary values in the back office."
                : !property.Multilanguage ? $"Property {name} isn't multilanguage." : null;

            PropertyValueDto[] values = (property.Values ?? []).Where(v => !string.IsNullOrWhiteSpace(Text(v.Value))).ToArray();
            List<PropertyValueDto> source = values.Where(v => reason is not null || IsDefault(v.LanguageCode, languages)).ToList();
            if (source.Count == 0)
            {
                continue;
            }

            // a product that owns the source owns its translations too: inherited values aren't written by import, so
            // counting them would shift [n] against ProductPatchBuilder (empty values are skipped by both)
            bool ownSource = source.Any(v => !v.IsInherited);
            Dictionary<string, List<PropertyValueDto>> byLanguage = new(StringComparer.OrdinalIgnoreCase);
            if (reason is null)
            {
                foreach (PropertyValueDto v in values.Where(v => !IsDefault(v.LanguageCode, languages) && !(ownSource && v.IsInherited)))
                {
                    string lang = v.LanguageCode!.Trim();
                    if (!byLanguage.TryGetValue(lang, out List<PropertyValueDto>? list))
                    {
                        byLanguage[lang] = list = [];
                    }

                    list.Add(v);
                }
            }

            int count = property.Multivalue ? source.Count : 1;
            for (int i = 0; i < count; i++)
            {
                Dictionary<string, string> translations = new(StringComparer.OrdinalIgnoreCase);
                foreach ((string lang, List<PropertyValueDto> list) in byLanguage)
                {
                    if (i < list.Count)
                    {
                        translations[lang] = Text(list[i].Value)!;
                    }
                }

                fields.Add(new FieldContent
                {
                    Key = FieldKey.Property(name, property.Multivalue ? i + 1 : null),
                    Source = Text(source[i].Value),
                    Translations = translations,
                    IsInherited = source[i].IsInherited,
                    NotTranslatableReason = reason,
                });
            }
        }
    }

    internal static string? Text(JsonElement value)
    {
        return value.ValueKind switch
        {
            JsonValueKind.String => value.GetString(),
            JsonValueKind.Number => value.TryGetDecimal(out decimal d) ? d.ToString(CultureInfo.InvariantCulture) : value.GetRawText(),
            JsonValueKind.True => "true",
            JsonValueKind.False => "false",
            JsonValueKind.Undefined or JsonValueKind.Null => null,
            _ => value.GetRawText(),
        };
    }

    private static bool IsDefault(string? language, CatalogLanguages languages) => string.IsNullOrWhiteSpace(language) || languages.IsDefault(language);

    private static string? Lookup(Dictionary<string, string?>? values, string language)
    {
        if (values is null)
        {
            return null;
        }

        foreach ((string lang, string? text) in values)
        {
            if (string.Equals(lang, language, StringComparison.OrdinalIgnoreCase))
            {
                return text;
            }
        }

        return null;
    }
}
