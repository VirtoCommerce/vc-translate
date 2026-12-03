using System.Text.Json;

namespace VirtoCommerce.CatalogTranslation.Client;

// Wire shapes of the platform REST API (only the fields this tool reads).
#pragma warning disable CA1812 // instantiated by System.Text.Json
#pragma warning disable CA1819 // arrays mirror the JSON

internal sealed class SearchResultDto<T>
{
    public int TotalCount { get; set; }

    public T[]? Results { get; set; }
}

internal sealed class CatalogDto
{
    public string? Id { get; set; }

    public string? Name { get; set; }

    public bool IsVirtual { get; set; }

    public CatalogLanguageDto? DefaultLanguage { get; set; }

    public CatalogLanguageDto[]? Languages { get; set; }
}

internal sealed class CatalogLanguageDto
{
    public string? LanguageCode { get; set; }

    public bool IsDefault { get; set; }

    public int Priority { get; set; }
}

internal sealed class ListEntryDto
{
    public string? Id { get; set; }

    public string? Code { get; set; }

    public string? Name { get; set; }

    public string? Type { get; set; }

    /// <summary>Ids from the catalog down to this entry, catalog id first.</summary>
    public string[]? Outline { get; set; }

    /// <summary>Names from the catalog down to this entry, catalog name first.</summary>
    public string[]? Path { get; set; }
}

internal sealed class CurrentUserDto
{
    public string? Id { get; set; }

    public string? UserName { get; set; }

    public bool IsAdministrator { get; set; }

    /// <summary>Strings in current platforms; objects with <c>name</c> are accepted too.</summary>
    public JsonElement[]? Permissions { get; set; }
}
#pragma warning restore CA1819
#pragma warning restore CA1812

#pragma warning disable CA1812
#pragma warning disable CA1819
#pragma warning disable CA2227 // DTO collections are set by the serializer

internal sealed class ProductDto
{
    public string? Id { get; set; }

    public string? Code { get; set; }

    public string? Name { get; set; }

    public string? MainProductId { get; set; }

    public string? CategoryId { get; set; }

    public string? CatalogId { get; set; }

    public LocalizedStringDto? LocalizedName { get; set; }

    public ReviewDto[]? Reviews { get; set; }

    public PropertyDto[]? Properties { get; set; }

    public ProductDto[]? Variations { get; set; }
}

/// <summary><c>LocalizedString</c> on the wire: <c>{"values": {"en-US": "..."}}</c> (finding S3).</summary>
internal sealed class LocalizedStringDto
{
    public Dictionary<string, string?>? Values { get; set; }
}

internal sealed class ReviewDto
{
    public string? Id { get; set; }

    public string? LanguageCode { get; set; }

    public string? ReviewType { get; set; }

    public string? Content { get; set; }

    public bool IsInherited { get; set; }

    /// <summary>Every other field (createdDate, modifiedBy…), kept so <c>test /reviews</c> can send the list back as read.</summary>
    [System.Text.Json.Serialization.JsonExtensionData]
    public Dictionary<string, JsonElement>? Extra { get; set; }
}

internal sealed class PropertyDto
{
    public string? Id { get; set; }

    public string? Name { get; set; }

    public string? ValueType { get; set; }

    public bool Multivalue { get; set; }

    public bool Multilanguage { get; set; }

    public bool Dictionary { get; set; }

    public PropertyValueDto[]? Values { get; set; }
}

internal sealed class PropertyValueDto
{
    public string? LanguageCode { get; set; }

    public JsonElement Value { get; set; }

    public bool IsInherited { get; set; }

    /// <summary>Every other field (id, propertyId, propertyName, valueType, valueId, alias…), kept so a value
    /// written back with <c>replace /properties/{i}/values</c> is unchanged apart from its text.</summary>
    [System.Text.Json.Serialization.JsonExtensionData]
    public Dictionary<string, JsonElement>? Extra { get; set; }
}
#pragma warning restore CA2227
#pragma warning restore CA1819
#pragma warning restore CA1812
