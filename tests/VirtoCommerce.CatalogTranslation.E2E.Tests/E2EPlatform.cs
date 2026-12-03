using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;

using ClosedXML.Excel;

using VirtoCommerce.CatalogTranslation.Cli;
using VirtoCommerce.CatalogTranslation.Client;

namespace VirtoCommerce.CatalogTranslation.E2E.Tests;

/// <summary>Runs only when <c>VC_E2E_URL</c> and <c>VC_E2E_API_KEY</c> point at a disposable test platform.</summary>
public sealed class E2EFactAttribute : FactAttribute
{
    public E2EFactAttribute()
    {
        if (!E2EPlatform.Configured)
        {
            Skip = "Set VC_E2E_URL and VC_E2E_API_KEY to run the end-to-end checks against a test platform.";
        }
    }
}

/// <summary>The 10k-product run (AC10): also needs <c>VC_E2E_PERF=1</c>.</summary>
public sealed class PerfFactAttribute : FactAttribute
{
    public PerfFactAttribute()
    {
        if (!E2EPlatform.Configured || Environment.GetEnvironmentVariable("VC_E2E_PERF") != "1")
        {
            Skip = "Set VC_E2E_URL, VC_E2E_API_KEY and VC_E2E_PERF=1 to run the 10k-product performance check.";
        }
    }
}

public sealed record CliResult(int ExitCode, string Out, string Error)
{
    public override string ToString() => $"exit {ExitCode}\n{Out}\n{Error}";
}

/// <summary>The test platform: admin API access, the CLI run in-process, and workbook helpers.</summary>
public sealed class E2EPlatform : IDisposable
{
    public const string CatalogId = "vcst6666-test";
    public const string StoreId = "vcst6666-store";
    public const string ReaderUser = "vcst6666-e2e-reader";
    public const string ReaderRole = "vcst6666-e2e-reader";

    private static readonly string[] StoreLanguages = ["en-US", "de-DE", "fr-FR"];
    private static readonly string[] StoreCurrencies = ["USD"];

    public E2EPlatform()
    {
        // xUnit may build the fixture even when every test is skipped: don't fail without configuration
        Url = ConnectionResolver.ParseUrl(Environment.GetEnvironmentVariable("VC_E2E_URL") is { Length: > 0 } url ? url : "http://localhost");
        ApiKey = Environment.GetEnvironmentVariable("VC_E2E_API_KEY") ?? string.Empty;
        Admin = new VcApiClient(new VcConnection(Url, ApiKey));
        WorkDir = Path.Combine(Path.GetTempPath(), "vc-translate-e2e", DateTime.UtcNow.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture) + "-" + Guid.NewGuid().ToString("N")[..6]);
        Directory.CreateDirectory(WorkDir);
    }

    public static bool Configured =>
        !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("VC_E2E_URL"))
        && !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("VC_E2E_API_KEY"));

    public Uri Url { get; }

    public string ApiKey { get; }

    public VcApiClient Admin { get; }

    /// <summary>Exports, results and logs of this run; kept for inspection.</summary>
    public string WorkDir { get; }

    /// <summary>A value no earlier run wrote, so a translation is always a real change.</summary>
    public static string Stamp { get; } = DateTime.UtcNow.ToString("MMdd-HHmmss", CultureInfo.InvariantCulture);

    private readonly HttpClient _graphql = new();

    public void Dispose()
    {
        Admin.Dispose();
        _graphql.Dispose();
    }

    public async Task<CliResult> RunWithKeyAsync(string? apiKey, params string[] args)
    {
        using StringWriter output = new();
        using StringWriter error = new();
        Dictionary<string, string> variables = new()
        {
            [ConnectionResolver.UrlVariable] = Url.ToString(),
            [ConnectionResolver.KeyVariable] = apiKey ?? ApiKey,
        };
        CliEnvironment env = new()
        {
            Out = output,
            Error = error,
            GetEnvironmentVariable = n => variables.TryGetValue(n, out string? v) ? v : null,
            Secrets = new NoSecrets(),
            Settings = new NoSettings(),
            ReadSecret = _ => null,
            WorkingDirectory = WorkDir,
            ToolVersion = "e2e",
        };
        int code = await Commands.RunAsync(args, env);
        return new CliResult(code, output.ToString(), error.ToString());
    }

    public Task<CliResult> RunAsync(params string[] args) => RunWithKeyAsync(null, args);

    public string PathOf(string file) => Path.Combine(WorkDir, file);

    /// <summary>Exports the whole test catalog with variations to <paramref name="file"/>.</summary>
    public async Task<string> ExportAsync(string file)
    {
        CliResult r = await RunAsync("export", "--catalog", CatalogId, "--include-variations", "-o", file, "--force");
        Assert.True(r.ExitCode == 0, r.ToString());
        return PathOf(file);
    }

    /// <summary>Types translations into an exported workbook, as a translator would: (product code, field, language) → text.</summary>
    public static void Fill(string source, string target, params (string Code, string Field, string Language, string Text)[] cells)
    {
        using XLWorkbook wb = new(source);
        IXLWorksheet ws = wb.Worksheet("Translations");
        List<string> headers = ws.Row(1).CellsUsed().Select(c => c.GetString()).ToList();
        foreach ((string code, string field, string language, string text) in cells)
        {
            int column = headers.IndexOf("Translation: " + language) + 1;
            Assert.True(column > 0, $"No column for {language}");
            IXLRow row = ws.RowsUsed().Skip(1).FirstOrDefault(r => r.Cell(1).GetString() == code && r.Cell(5).GetString() == field)
                ?? throw new InvalidOperationException($"No row {code} {field} in {source}");
            row.Cell(column).SetValue(text);
        }

        wb.SaveAs(target);
    }

    /// <summary>The Action of a row in <c>&lt;file&gt;.results.xlsx</c>.</summary>
    public static string ResultAction(string resultsPath, string code, string field, string language)
    {
        using XLWorkbook wb = new(resultsPath);
        IXLWorksheet ws = wb.Worksheet("Results");
        List<string> headers = ws.Row(1).CellsUsed().Select(c => c.GetString()).ToList();
        int column = headers.IndexOf("Action: " + language) + 1;
        IXLRow row = ws.RowsUsed().Skip(1).First(r => r.Cell(1).GetString() == code && r.Cell(5).GetString() == field);
        return row.Cell(column).GetString();
    }

    public async Task<JsonElement> ProductAsync(string id) =>
        await Admin.GetAsync<JsonElement>("api/catalog/products/" + id + "?respGroup=ItemInfo,ItemProperties,ItemEditorialReviews");

    public static string? ModifiedDate(JsonElement product) =>
        product.TryGetProperty("modifiedDate", out JsonElement m) ? m.GetString() : null;

    public static string? LocalizedName(JsonElement product, string language) =>
        product.TryGetProperty("localizedName", out JsonElement ln) && ln.TryGetProperty("values", out JsonElement v) && v.TryGetProperty(language, out JsonElement s) ? s.GetString() : null;

    public static string? Review(JsonElement product, string type, string language) =>
        product.GetProperty("reviews").EnumerateArray()
            .Where(r => r.GetProperty("reviewType").GetString() == type && Lang(r) == language)
            .Select(r => r.GetProperty("content").GetString()).FirstOrDefault();

    public static IReadOnlyList<string?> PropertyValues(JsonElement product, string property, string language) =>
        product.GetProperty("properties").EnumerateArray()
            .Where(p => p.GetProperty("name").GetString() == property)
            .SelectMany(p => p.GetProperty("values").EnumerateArray())
            .Where(v => Lang(v) == language)
            .Select(v => v.GetProperty("value").ToString())
            .ToList();

    private static string? Lang(JsonElement e) => e.TryGetProperty("languageCode", out JsonElement l) ? l.GetString() : null;

    /// <summary>A user whose role has only catalog:access and catalog:read, and its API key (AC9). Created once.</summary>
    public async Task<string> ReaderKeyAsync()
    {
        await Admin.WriteAsync<JsonElement>(HttpMethod.Put, "api/platform/security/roles", new
        {
            name = ReaderRole,
            description = "vc-translate E2E: catalog read only",
            permissions = new[] { new { name = "catalog:access" }, new { name = "catalog:read" } },
        });
        JsonElement role = await Admin.GetAsync<JsonElement>("api/platform/security/roles/" + ReaderRole);

        JsonElement user = await Admin.GetAsync<JsonElement>("api/platform/security/users/" + ReaderUser);
        if (user.ValueKind != JsonValueKind.Object)
        {
            JsonElement created = await Admin.WriteAsync<JsonElement>(HttpMethod.Post, "api/platform/security/users/create", new
            {
                userName = ReaderUser,
                email = ReaderUser + "@example.test",
                password = "E2e!" + Convert.ToHexString(RandomNumberGenerator.GetBytes(12)) + "a",
                userType = "Manager",
                roles = new[] { new { id = role.GetProperty("id").GetString(), name = ReaderRole } },
            });
            Assert.True(created.GetProperty("succeeded").GetBoolean(), created.ToString());
            user = await Admin.GetAsync<JsonElement>("api/platform/security/users/" + ReaderUser);
        }

        string userId = user.GetProperty("id").GetString()!;
        JsonElement keys = await Admin.GetAsync<JsonElement>($"api/platform/security/users/{userId}/apikeys");
        if (keys.ValueKind == JsonValueKind.Array && keys.EnumerateArray().FirstOrDefault(k => k.GetProperty("isActive").GetBoolean()) is { ValueKind: JsonValueKind.Object } key)
        {
            return key.GetProperty("apiKey").GetString()!;
        }

        string apiKey = Guid.NewGuid().ToString("N");
        await Admin.WriteAsync<JsonElement>(HttpMethod.Post, "api/platform/security/users/apikeys", new { userId, userName = ReaderUser, apiKey, isActive = true });
        return apiKey;
    }

    /// <summary>
    /// What the storefront needs to show the catalog (AC11): a USD currency, a store on the test catalog with its three
    /// languages, event-based catalog indexing, and a full product index.
    /// </summary>
    public async Task EnsureStorefrontAsync(string probeId)
    {
        JsonElement currencies = await Admin.GetAsync<JsonElement>("api/currencies");
        if (!currencies.EnumerateArray().Any(c => c.GetProperty("code").GetString() == "USD"))
        {
            await Admin.WriteAsync<JsonElement>(HttpMethod.Post, "api/currencies", new { code = "USD", name = "US dollar", symbol = "$", exchangeRate = 1, isPrimary = true, roundingType = "Rounding001" });
        }

        if (await Admin.GetOrDefaultAsync<JsonElement>("api/stores/" + StoreId) is not { ValueKind: JsonValueKind.Object })
        {
            await Admin.WriteAsync<JsonElement>(HttpMethod.Post, "api/stores", new
            {
                id = StoreId,
                name = "VCST-6666 Store",
                catalog = CatalogId,
                storeState = "Open",
                defaultLanguage = "en-US",
                languages = StoreLanguages,
                defaultCurrency = "USD",
                currencies = StoreCurrencies,
            });
        }

        await Admin.WriteAsync<JsonElement>(HttpMethod.Post, "api/platform/settings", new[] { new { name = "Catalog.Search.EventBasedIndexation.Enable", value = (object)true } });

        // index the catalog once (a re-seeded catalog isn't in the index yet); wait until the storefront finds it
        if (await StorefrontProductAsync(probeId, "en-US") is { ValueKind: JsonValueKind.Object })
        {
            return;
        }

        await Admin.WriteAsync<JsonElement>(HttpMethod.Post, "api/search/indexes/index", new[] { new { documentType = "Product", deleteExistingIndex = false } });
        for (int i = 0; i < 60; i++)
        {
            await Task.Delay(TimeSpan.FromSeconds(3));
            if (await StorefrontProductAsync(probeId, "en-US") is { ValueKind: JsonValueKind.Object })
            {
                return;
            }
        }

        throw new InvalidOperationException($"{probeId} didn't appear in the storefront index within 3 minutes.");
    }

    /// <summary>The product as the storefront's xAPI returns it for <paramref name="culture"/>; default when it isn't indexed.</summary>
    public async Task<JsonElement> StorefrontProductAsync(string id, string culture)
    {
        string query = "query($id:String!,$store:String!,$culture:String){product(id:$id,storeId:$store,cultureName:$culture){id code name descriptions{content languageCode reviewType}}}";
        // anonymous, like a storefront; xAPI rejects "application/json; charset=utf-8", so not through VcApiClient
        using StringContent body = new(JsonSerializer.Serialize(new { query, variables = new { id, store = StoreId, culture } }));
        body.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("application/json");
        using HttpResponseMessage response = await _graphql.PostAsync(new Uri(Url, "graphql"), body);
        response.EnsureSuccessStatusCode();
        JsonElement result = JsonSerializer.Deserialize<JsonElement>(await response.Content.ReadAsStringAsync());
        if (result.TryGetProperty("errors", out JsonElement errors))
        {
            throw new InvalidOperationException("xAPI error: " + errors);
        }

        return result.TryGetProperty("data", out JsonElement data) && data.GetProperty("product") is { ValueKind: JsonValueKind.Object } p
            ? p
            : default;
    }

    private sealed class NoSecrets : ISecretStore
    {
        public string? GetApiKey(Uri url) => null;

        public void SaveApiKey(Uri url, string apiKey)
        {
        }

        public bool RemoveApiKey(Uri url) => false;
    }

    private sealed class NoSettings : ISettingsStore
    {
        public Uri? DefaultUrl { get; set; }
    }
}

/// <summary>One platform connection and work folder for all end-to-end tests.</summary>
[CollectionDefinition(Name)]
public sealed class E2EGroup : ICollectionFixture<E2EPlatform>
{
    public const string Name = "e2e";
}
