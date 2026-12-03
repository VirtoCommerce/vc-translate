using VirtoCommerce.CatalogTranslation.Core;

namespace VirtoCommerce.CatalogTranslation.Client;

/// <summary>Reads catalogs and categories. Database-backed endpoints only (finding F3), no indexed search.</summary>
public sealed class CatalogReader(VcApiClient client, int pageSize = 200)
{
    private readonly VcApiClient _client = client ?? throw new ArgumentNullException(nameof(client));

    public async Task<IReadOnlyList<CatalogInfo>> GetCatalogsAsync(CancellationToken cancellationToken = default)
    {
        List<CatalogInfo> result = [];
        for (int skip = 0; ; skip += pageSize)
        {
            SearchResultDto<CatalogDto>? page = await _client.QueryAsync<SearchResultDto<CatalogDto>>(
                "api/catalog/catalogs/search", new { skip, take = pageSize, sort = "name" }, cancellationToken).ConfigureAwait(false);
            CatalogDto[] items = page?.Results ?? [];
            result.AddRange(items.Select(Map));
            if (items.Length < pageSize || result.Count >= (page?.TotalCount ?? 0))
            {
                return result;
            }
        }
    }

    /// <summary>Finds a catalog by id, else by exact name (case-insensitive).</summary>
    public async Task<CatalogInfo> ResolveCatalogAsync(string idOrName, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(idOrName);
        string s = idOrName.Trim();
        CatalogDto? byId = await _client.GetOrDefaultAsync<CatalogDto>("api/catalog/catalogs/" + Uri.EscapeDataString(s), cancellationToken).ConfigureAwait(false);
        if (byId?.Id is not null)
        {
            return Map(byId);
        }

        List<CatalogInfo> byName = (await GetCatalogsAsync(cancellationToken).ConfigureAwait(false))
            .Where(c => string.Equals(c.Name, s, StringComparison.OrdinalIgnoreCase)).ToList();
        return byName.Count switch
        {
            1 => byName[0],
            0 => throw new ArgumentException($"No catalog with id or name '{s}'. Run 'vc-translate catalogs' to list them.", nameof(idOrName)),
            _ => throw new ArgumentException($"Several catalogs are named '{s}' ({string.Join(", ", byName.Select(c => c.Id))}). Use the id.", nameof(idOrName)),
        };
    }

    public async Task<CategoryTree> GetCategoriesAsync(string catalogId, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(catalogId);
        List<CategoryNode> nodes = [];
        HashSet<string> seen = new(StringComparer.OrdinalIgnoreCase);
        for (int skip = 0; ; skip += pageSize)
        {
            SearchResultDto<ListEntryDto>? page = await _client.QueryAsync<SearchResultDto<ListEntryDto>>(
                "api/catalog/listentries",
                new { catalogId, objectType = "Category", searchInChildren = true, sort = "id", skip, take = pageSize },
                cancellationToken).ConfigureAwait(false);
            ListEntryDto[] items = page?.Results ?? [];
            foreach (ListEntryDto e in items)
            {
                if (e.Id is not null && seen.Add(e.Id))
                {
                    nodes.Add(MapCategory(e));
                }
            }

            if (items.Length < pageSize || skip + items.Length >= (page?.TotalCount ?? 0))
            {
                return new CategoryTree(nodes);
            }
        }
    }

    private static CategoryNode MapCategory(ListEntryDto e)
    {
        // Outline and path start with the catalog: [catalog, ..., parent, self]
        string[] outline = e.Outline ?? [];
        string[] path = e.Path ?? [];
        string? parentId = outline.Length >= 3 ? outline[^2] : null;
        string name = e.Name ?? e.Code ?? e.Id!;
        IReadOnlyList<string> names = path.Length >= 2 ? path[1..] : [name];
        return new CategoryNode(e.Id!, e.Code, name, parentId, names);
    }

    private static CatalogInfo Map(CatalogDto c)
    {
        CatalogLanguageDto[] languages = c.Languages ?? [];
        string defaultLanguage = c.DefaultLanguage?.LanguageCode
            ?? languages.FirstOrDefault(l => l.IsDefault)?.LanguageCode
            ?? languages.FirstOrDefault()?.LanguageCode
            ?? "en-US";
        IEnumerable<string> others = languages
            .Where(l => !string.IsNullOrWhiteSpace(l.LanguageCode))
            .OrderBy(l => l.Priority)
            .ThenBy(l => l.LanguageCode, StringComparer.OrdinalIgnoreCase)
            .Select(l => l.LanguageCode!);
        return new CatalogInfo(c.Id ?? string.Empty, c.Name ?? c.Id ?? string.Empty, c.IsVirtual, new CatalogLanguages(defaultLanguage, others));
    }
}
