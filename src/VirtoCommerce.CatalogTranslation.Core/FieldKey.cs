using System.Diagnostics.CodeAnalysis;
using System.Globalization;

namespace VirtoCommerce.CatalogTranslation.Core;

/// <summary>Which part of a product a translation row belongs to.</summary>
public enum FieldKind
{
    /// <summary><c>name</c>: <c>CatalogProduct.LocalizedName</c>.</summary>
    Name,

    /// <summary><c>description:{ReviewType}</c>: an <c>EditorialReview</c> of that type.</summary>
    Description,

    /// <summary><c>property:{Name}</c> or <c>property:{Name}[n]</c>: a multilanguage property value.</summary>
    Property,
}

/// <summary>
/// The <c>Field</c> column of the Translations sheet: <c>name</c>, <c>description:FullReview</c>,
/// <c>property:Material</c>, <c>property:Features[2]</c>.
/// </summary>
/// <remarks>
/// Prefixes are case-insensitive on parse and lower-case on format. Qualifiers (review type, property name)
/// keep their case but compare case-insensitively. <see cref="Index"/> is 1-based and only used for
/// multivalue properties.
/// </remarks>
public sealed class FieldKey : IEquatable<FieldKey>
{
    private const string NamePrefix = "name";
    private const string DescriptionPrefix = "description:";
    private const string PropertyPrefix = "property:";

    private FieldKey(FieldKind kind, string? qualifier, int? index)
    {
        Kind = kind;
        Qualifier = qualifier;
        Index = index;
    }

    public static FieldKey Name { get; } = new(FieldKind.Name, null, null);

    public FieldKind Kind { get; }

    /// <summary>Review type for descriptions, property name for properties, null for the name.</summary>
    public string? Qualifier { get; }

    /// <summary>1-based position of a multivalue property value; null otherwise.</summary>
    public int? Index { get; }

    /// <summary>The <c>Field Type</c> column: <c>Text</c>, <c>Html</c> or <c>Property</c>.</summary>
    public string FieldType => Kind switch
    {
        FieldKind.Name => "Text",
        FieldKind.Description => "Html",
        _ => "Property",
    };

    public static FieldKey Description(string reviewType)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(reviewType);
        return new FieldKey(FieldKind.Description, reviewType.Trim(), null);
    }

    public static FieldKey Property(string propertyName, int? index = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(propertyName);
        if (index is < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(index), index, "Index is 1-based.");
        }

        return new FieldKey(FieldKind.Property, propertyName.Trim(), index);
    }

    public static FieldKey Parse(string text)
    {
        return TryParse(text, out FieldKey? key)
            ? key
            : throw new FormatException($"'{text}' is not a field key. Expected name, description:<ReviewType>, property:<Name> or property:<Name>[n].");
    }

    public static bool TryParse([NotNullWhen(true)] string? text, [NotNullWhen(true)] out FieldKey? key)
    {
        key = null;
        if (string.IsNullOrWhiteSpace(text))
        {
            return false;
        }

        string s = text.Trim();
        if (s.Equals(NamePrefix, StringComparison.OrdinalIgnoreCase))
        {
            key = Name;
            return true;
        }

        if (s.StartsWith(DescriptionPrefix, StringComparison.OrdinalIgnoreCase))
        {
            string type = s[DescriptionPrefix.Length..].Trim();
            if (type.Length == 0)
            {
                return false;
            }

            key = new FieldKey(FieldKind.Description, type, null);
            return true;
        }

        if (s.StartsWith(PropertyPrefix, StringComparison.OrdinalIgnoreCase))
        {
            string rest = s[PropertyPrefix.Length..].Trim();
            int? index = null;
            int open = rest.LastIndexOf('[');
            if (rest.EndsWith(']') && open >= 0
                && int.TryParse(rest.AsSpan(open + 1, rest.Length - open - 2), NumberStyles.None, CultureInfo.InvariantCulture, out int n))
            {
                if (n < 1)
                {
                    return false;
                }

                index = n;
                rest = rest[..open].TrimEnd();
            }

            if (rest.Length == 0)
            {
                return false;
            }

            key = new FieldKey(FieldKind.Property, rest, index);
            return true;
        }

        return false;
    }

    public override string ToString()
    {
        return Kind switch
        {
            FieldKind.Name => NamePrefix,
            FieldKind.Description => DescriptionPrefix + Qualifier,
            _ => Index is int i
                ? string.Create(CultureInfo.InvariantCulture, $"{PropertyPrefix}{Qualifier}[{i}]")
                : PropertyPrefix + Qualifier,
        };
    }

    public bool Equals(FieldKey? other)
    {
        return other is not null
            && Kind == other.Kind
            && Index == other.Index
            && string.Equals(Qualifier, other.Qualifier, StringComparison.OrdinalIgnoreCase);
    }

    public override bool Equals(object? obj) => Equals(obj as FieldKey);

    public override int GetHashCode()
    {
        return HashCode.Combine(Kind, Index, Qualifier is null ? 0 : StringComparer.OrdinalIgnoreCase.GetHashCode(Qualifier));
    }

    public static bool operator ==(FieldKey? left, FieldKey? right) => left is null ? right is null : left.Equals(right);

    public static bool operator !=(FieldKey? left, FieldKey? right) => !(left == right);
}
