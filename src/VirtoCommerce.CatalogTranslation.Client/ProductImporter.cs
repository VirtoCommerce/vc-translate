using VirtoCommerce.CatalogTranslation.Core;

namespace VirtoCommerce.CatalogTranslation.Client;

/// <summary>Products read fresh for one import batch, looked up by code.</summary>
public sealed class ImportBatch
{
    private readonly Dictionary<string, (ProductDto Dto, ProductContent Content)> _byCode;

    internal ImportBatch(Dictionary<string, (ProductDto Dto, ProductContent Content)> byCode)
    {
        _byCode = byCode;
    }

    public int Count => _byCode.Count;

    public ProductContent? Find(string code) => _byCode.TryGetValue(code.Trim(), out (ProductDto Dto, ProductContent Content) p) ? p.Content : null;

    internal ProductDto? FindDto(string code) => _byCode.TryGetValue(code.Trim(), out (ProductDto Dto, ProductContent Content) p) ? p.Dto : null;
}

/// <summary>Outcome of saving one product.</summary>
public sealed record PatchResult(string ProductId, string ProductCode, bool Success, string? Error = null);

/// <summary>
/// The import's platform side: read products by code right before merging, turn decisions into JSON Patch documents,
/// and save them in batches (bulk PATCH; a failed batch is retried one product at a time so the failure lands on the
/// right rows, finding F2).
/// </summary>
public sealed class ProductImporter(VcApiClient client, string catalogId, CatalogLanguages languages, int chunkSize = 50)
{
    private readonly VcApiClient _client = client ?? throw new ArgumentNullException(nameof(client));

    public async Task<ImportBatch> LoadAsync(IEnumerable<string> productCodes, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(productCodes);
        List<string> codes = productCodes.Select(c => c.Trim()).Where(c => c.Length > 0).Distinct(StringComparer.Ordinal).ToList();
        List<string> ids = [];
        foreach (string[] chunk in codes.Chunk(chunkSize))
        {
            ProductDto[]? found = await _client.QueryAsync<ProductDto[]>(
                $"api/catalog/{Uri.EscapeDataString(catalogId)}/products-by-codes?responseGroup=ItemInfo", chunk, cancellationToken).ConfigureAwait(false);
            ids.AddRange((found ?? []).Where(p => p.Id is not null).Select(p => p.Id!));
        }

        List<ProductDto> products = await PlentyAsync(ids, ProductReader.ResponseGroup, cancellationToken).ConfigureAwait(false);
        Dictionary<string, string> mainCodes = products.Where(p => p.Id is not null).ToDictionary(p => p.Id!, p => p.Code ?? p.Id!, StringComparer.OrdinalIgnoreCase);
        List<string> missingMains = products.Where(p => p.MainProductId is not null && !mainCodes.ContainsKey(p.MainProductId)).Select(p => p.MainProductId!).Distinct().ToList();
        foreach (ProductDto main in await PlentyAsync(missingMains, "ItemInfo", cancellationToken).ConfigureAwait(false))
        {
            mainCodes[main.Id!] = main.Code ?? main.Id!;
        }

        Dictionary<string, (ProductDto, ProductContent)> byCode = new(StringComparer.Ordinal);
        foreach (ProductDto p in products.Where(p => p.Code is not null))
        {
            string? mainCode = p.MainProductId is not null && mainCodes.TryGetValue(p.MainProductId, out string? c) ? c : null;
            byCode[p.Code!] = (p, ProductMapper.Map(p, languages, mainCode));
        }

        return new ImportBatch(byCode);
    }

    /// <summary>One patch per product that has at least one Apply or Delete (products with nothing to write aren't saved, AC8).</summary>
    public static IReadOnlyList<ProductPatch> BuildPatches(ImportBatch batch, IEnumerable<RowDecision> decisions)
    {
        ArgumentNullException.ThrowIfNull(batch);
        ArgumentNullException.ThrowIfNull(decisions);

        List<ProductPatch> patches = [];
        foreach (IGrouping<string, RowDecision> product in decisions.Where(d => d.Product is not null && d.Field is not null && d.HasWrites).GroupBy(d => d.Product!.Code, StringComparer.Ordinal))
        {
            ProductDto? dto = batch.FindDto(product.Key);
            if (dto is null)
            {
                continue;
            }

            ProductPatch? patch = ProductPatchBuilder.Build(dto, product.SelectMany(r => r.Languages.Select(l => (r.Field!, l))));
            if (patch is not null)
            {
                patches.Add(patch);
            }
        }

        return patches;
    }

    public async Task<IReadOnlyList<PatchResult>> WriteAsync(IReadOnlyList<ProductPatch> patches, int batchSize = 20, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(patches);
        ArgumentOutOfRangeException.ThrowIfLessThan(batchSize, 1);

        List<PatchResult> results = [];
        foreach (ProductPatch[] chunk in patches.Chunk(batchSize))
        {
            if (chunk.Length > 1)
            {
                try
                {
                    await _client.WriteAsync<object>(HttpMethod.Patch, "api/catalog/products", chunk.Select(p => p.Operations).ToArray(), cancellationToken).ConfigureAwait(false);
                    results.AddRange(chunk.Select(p => new PatchResult(p.ProductId, p.ProductCode, true)));
                    continue;
                }
                catch (VcApiException)
                {
                    // bulk PATCH is all-or-nothing (F2): nothing was saved; retry one by one to find the failing product
                }
            }

            foreach (ProductPatch p in chunk)
            {
                try
                {
                    await _client.WriteAsync<object>(HttpMethod.Patch, "api/catalog/products/" + Uri.EscapeDataString(p.ProductId), p.Operations, cancellationToken).ConfigureAwait(false);
                    results.Add(new PatchResult(p.ProductId, p.ProductCode, true));
                }
                catch (VcApiException ex)
                {
                    results.Add(new PatchResult(p.ProductId, p.ProductCode, false, Explain(ex)));
                }
            }
        }

        return results;
    }

    internal static string Explain(VcApiException ex)
    {
        if (ex.Message.Contains("not equal to the test value", StringComparison.Ordinal))
        {
            return "Not saved: the product changed in the catalog while importing. Run the import again.";
        }

        return ex.StatusCode switch
        {
            System.Net.HttpStatusCode.Forbidden => "Not saved: no permission to update this product (catalog scope?).",
            System.Net.HttpStatusCode.NotFound => "Not saved: the product no longer exists.",
            _ => "Not saved: " + ex.Message,
        };
    }

    private async Task<List<ProductDto>> PlentyAsync(IReadOnlyList<string> ids, string responseGroup, CancellationToken cancellationToken)
    {
        List<ProductDto> result = [];
        foreach (string[] chunk in ids.Chunk(chunkSize))
        {
            ProductDto[]? page = await _client.QueryAsync<ProductDto[]>("api/catalog/products/plenty?respGroup=" + responseGroup, chunk, cancellationToken).ConfigureAwait(false);
            result.AddRange((page ?? []).Where(p => p.Id is not null));
        }

        return result;
    }
}
