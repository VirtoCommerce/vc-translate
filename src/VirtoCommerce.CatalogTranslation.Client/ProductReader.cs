using VirtoCommerce.CatalogTranslation.Core;

namespace VirtoCommerce.CatalogTranslation.Client;

/// <summary>What to export. Category ids are already resolved (see <see cref="CategoryTree.Resolve"/>).</summary>
public sealed class ProductSelection
{
    public required string CatalogId { get; init; }

    /// <summary>Empty together with <see cref="Skus"/> = the whole catalog.</summary>
    public IReadOnlyList<string> CategoryIds { get; init; } = [];

    public bool IncludeSubcategories { get; init; }

    public bool IncludeVariations { get; init; }

    /// <summary>Product codes; added to the category selection (union).</summary>
    public IReadOnlyList<string> Skus { get; init; } = [];

    /// <summary>Products in these categories or any of their sub-categories are left out.</summary>
    public IReadOnlyList<string> ExcludeCategoryIds { get; init; } = [];
}

/// <summary>A product ready for export: its content plus the read-only context columns.</summary>
public sealed record LoadedProduct(ProductContent Content, string Name, string? CategoryId, string? CategoryPath, string? MainProductId)
{
    public bool IsVariation => MainProductId is not null;
}

public sealed record SelectionResult(IReadOnlyList<LoadedProduct> Products, IReadOnlyList<string> Warnings, int ExcludedCount);

/// <summary>
/// Selects and loads products, database-backed (F3): <c>listentries</c> for catalog/category selection,
/// <c>products-by-codes</c> for SKUs, <c>products/plenty</c> for details.
/// </summary>
public sealed class ProductReader(VcApiClient client, int pageSize = 200, int chunkSize = 50)
{
    public const string ResponseGroup = "ItemInfo,ItemProperties,ItemEditorialReviews";

    private readonly VcApiClient _client = client ?? throw new ArgumentNullException(nameof(client));

    /// <summary>Called as product content arrives during <see cref="SelectAsync"/>: (loaded so far, total). May run on several threads.</summary>
    public Action<int, int>? Progress { get; init; }

    public async Task<SelectionResult> SelectAsync(ProductSelection selection, CatalogLanguages languages, CategoryTree tree, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(selection);
        ArgumentNullException.ThrowIfNull(languages);
        ArgumentNullException.ThrowIfNull(tree);

        List<string> warnings = [];
        List<string> ids = [];
        bool wholeCatalog = selection.CategoryIds.Count == 0 && selection.Skus.Count == 0;
        if (wholeCatalog || selection.CategoryIds.Count > 0)
        {
            ids.AddRange(await ListAsync(selection, wholeCatalog, cancellationToken).ConfigureAwait(false));
        }

        if (selection.Skus.Count > 0)
        {
            ids.AddRange(await LookupSkusAsync(selection, warnings, cancellationToken).ConfigureAwait(false));
        }

        IReadOnlyList<ProductDto> loaded = await LoadAsync(ids.Distinct(StringComparer.OrdinalIgnoreCase).ToList(), cancellationToken, progress: Progress).ConfigureAwait(false);

        HashSet<string> excluded = new(StringComparer.OrdinalIgnoreCase);
        foreach (string id in selection.ExcludeCategoryIds)
        {
            excluded.Add(id);
            excluded.UnionWith(tree.Descendants(id).Select(n => n.Id));
        }

        Dictionary<string, string> codes = loaded.Where(p => p.Id is not null).ToDictionary(p => p.Id!, p => p.Code ?? p.Id!, StringComparer.OrdinalIgnoreCase);
        List<ProductDto> mainsToFind = loaded.Where(p => p.MainProductId is not null && !codes.ContainsKey(p.MainProductId)).ToList();
        if (mainsToFind.Count > 0)
        {
            // variation selected without its main product: fetch the main codes for the context and messages
            foreach (ProductDto main in await LoadAsync(mainsToFind.Select(p => p.MainProductId!).Distinct().ToList(), cancellationToken, "ItemInfo").ConfigureAwait(false))
            {
                codes[main.Id!] = main.Code ?? main.Id!;
            }
        }

        int excludedCount = 0;
        List<LoadedProduct> products = [];
        foreach (ProductDto p in loaded)
        {
            if (p.CategoryId is not null && excluded.Contains(p.CategoryId))
            {
                excludedCount++;
                continue;
            }

            string? mainCode = p.MainProductId is not null && codes.TryGetValue(p.MainProductId, out string? c) ? c : null;
            string? path = p.CategoryId is not null && tree.TryGet(p.CategoryId, out CategoryNode? node) ? node.Path : null;
            products.Add(new LoadedProduct(
                ProductMapper.Map(p, languages, mainCode),
                ProductMapper.DefaultName(p, languages) ?? p.Code ?? string.Empty,
                p.CategoryId,
                path,
                p.MainProductId));
        }

        return new SelectionResult(Order(products), warnings, excludedCount);
    }

    /// <summary>Fresh read of products by id (import re-reads right before writing).</summary>
    public async Task<IReadOnlyList<ProductContent>> ReadContentAsync(IReadOnlyList<string> productIds, CatalogLanguages languages, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(productIds);
        ArgumentNullException.ThrowIfNull(languages);
        IReadOnlyList<ProductDto> loaded = await LoadAsync(productIds, cancellationToken).ConfigureAwait(false);
        return loaded.Select(p => ProductMapper.Map(p, languages, null)).ToList();
    }

    /// <summary>Main products first (by category path, then code), each followed by its variations.</summary>
    private static List<LoadedProduct> Order(List<LoadedProduct> products)
    {
        Dictionary<string, LoadedProduct> mains = products.Where(p => !p.IsVariation).ToDictionary(p => p.Content.Id, StringComparer.OrdinalIgnoreCase);
        return products
            .OrderBy(p => (p.IsVariation && mains.TryGetValue(p.MainProductId!, out LoadedProduct? m) ? m : p).CategoryPath ?? string.Empty, StringComparer.OrdinalIgnoreCase)
            .ThenBy(p => p.IsVariation && mains.TryGetValue(p.MainProductId!, out LoadedProduct? m) ? m.Content.Code : p.IsVariation ? p.Content.MainProductCode ?? p.Content.Code : p.Content.Code, StringComparer.OrdinalIgnoreCase)
            .ThenBy(p => p.IsVariation ? 1 : 0)
            .ThenBy(p => p.Content.Code, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    private async Task<List<string>> ListAsync(ProductSelection s, bool wholeCatalog, CancellationToken cancellationToken)
    {
        List<string> ids = [];
        for (int skip = 0; ; skip += pageSize)
        {
            object body = wholeCatalog
                ? new { catalogId = s.CatalogId, objectType = "CatalogProduct", searchInChildren = true, searchInVariations = s.IncludeVariations, sort = "id", skip, take = pageSize }
                : new { catalogId = s.CatalogId, categoryIds = s.CategoryIds, objectType = "CatalogProduct", searchInChildren = s.IncludeSubcategories, searchInVariations = s.IncludeVariations, sort = "id", skip, take = pageSize };
            SearchResultDto<ListEntryDto>? page = await _client.QueryAsync<SearchResultDto<ListEntryDto>>("api/catalog/listentries", body, cancellationToken).ConfigureAwait(false);
            ListEntryDto[] items = page?.Results ?? [];
            ids.AddRange(items.Where(e => e.Id is not null).Select(e => e.Id!));
            if (items.Length < pageSize || skip + items.Length >= (page?.TotalCount ?? 0))
            {
                return ids;
            }
        }
    }

    private async Task<List<string>> LookupSkusAsync(ProductSelection s, List<string> warnings, CancellationToken cancellationToken)
    {
        List<string> codes = s.Skus.Select(c => c.Trim()).Where(c => c.Length > 0).Distinct(StringComparer.Ordinal).ToList();
        List<ProductDto> found = [];
        foreach (string[] chunk in codes.Chunk(chunkSize))
        {
            ProductDto[]? page = await _client.QueryAsync<ProductDto[]>(
                $"api/catalog/{Uri.EscapeDataString(s.CatalogId)}/products-by-codes?responseGroup=ItemInfo", chunk, cancellationToken).ConfigureAwait(false);
            found.AddRange(page ?? []);
        }

        // products-by-codes drops unknown codes silently (finding S2): report them (AC3)
        HashSet<string> foundCodes = new(found.Select(p => p.Code ?? string.Empty), StringComparer.Ordinal);
        warnings.AddRange(codes.Where(c => !foundCodes.Contains(c)).Select(c => $"SKU {c} isn't in catalog {s.CatalogId}; skipped."));

        List<string> ids = found.Where(p => p.Id is not null).Select(p => p.Id!).ToList();
        if (s.IncludeVariations)
        {
            List<string> mains = found.Where(p => p.MainProductId is null && p.Id is not null).Select(p => p.Id!).ToList();
            foreach (ProductDto main in await LoadAsync(mains, cancellationToken, "ItemInfo,Variations").ConfigureAwait(false))
            {
                ids.AddRange((main.Variations ?? []).Where(v => v.Id is not null).Select(v => v.Id!));
            }
        }

        return ids;
    }

    private async Task<IReadOnlyList<ProductDto>> LoadAsync(IReadOnlyList<string> ids, CancellationToken cancellationToken, string responseGroup = ResponseGroup, Action<int, int>? progress = null)
    {
        if (ids.Count == 0)
        {
            return [];
        }

        string path = "api/catalog/products/plenty?respGroup=" + Uri.EscapeDataString(responseGroup).Replace("%2C", ",", StringComparison.Ordinal);
        int done = 0;
        ProductDto[]?[] chunks = await Task.WhenAll(ids.Chunk(chunkSize).Select(async chunk =>
        {
            ProductDto[]? result = await _client.QueryAsync<ProductDto[]>(path, chunk, cancellationToken).ConfigureAwait(false);
            progress?.Invoke(Interlocked.Add(ref done, chunk.Length), ids.Count);
            return result;
        })).ConfigureAwait(false);

        // keep the requested order; the API may return fewer (deleted meanwhile)
        Dictionary<string, ProductDto> byId = new(StringComparer.OrdinalIgnoreCase);
        foreach (ProductDto p in chunks.SelectMany(c => c ?? []).Where(p => p.Id is not null))
        {
            byId.TryAdd(p.Id!, p);
        }

        return ids.Where(byId.ContainsKey).Select(id => byId[id]).ToList();
    }
}
