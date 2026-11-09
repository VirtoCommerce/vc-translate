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
