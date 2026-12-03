using System.Text.Json;

namespace VirtoCommerce.CatalogTranslation.Client.Tests;

/// <summary>Product JSON in the shape <c>products/plenty</c> returns (checked against platform 3.1096 / Catalog 3.1051).</summary>
internal static class ProductFixtures
{
    public static object Review(string lang, string type, string content, bool inherited = false) =>
        new { id = inherited ? null : Guid.NewGuid().ToString(), languageCode = lang, reviewType = type, content, isInherited = inherited };

    public static object Value(string? lang, object value, bool inherited = false) =>
        new { languageCode = lang, value, isInherited = inherited };

    public static object Property(string name, bool multilanguage = true, bool multivalue = false, bool dictionary = false, params object[] values) =>
        new { id = name.ToUpperInvariant(), name, type = "Product", valueType = "ShortText", multilanguage, multivalue, dictionary, isInherited = true, values };

    public static object Product(
        string id,
        string code,
        string name,
        string? categoryId = "drills",
        string? mainProductId = null,
        Dictionary<string, string>? localizedName = null,
        object[]? reviews = null,
        object[]? properties = null) =>
        new { id, code, name, categoryId, mainProductId, catalogId = "cat", localizedName = new { values = localizedName ?? [] }, reviews = reviews ?? [], properties = properties ?? [] };

    public static string Json(params object[] products) => JsonSerializer.Serialize(products);

    /// <summary>The seeded test catalog's SKU-1042 and its variation.</summary>
    public static object Drill() => Product(
        "p1042", "SKU-1042", "Cordless drill 18V",
        localizedName: new() { ["en-US"] = "Cordless drill 18V", ["de-DE"] = "Akku-Bohrschrauber 18V" },
        reviews:
        [
            Review("en-US", "QuickReview", "Compact 18V drill"),
            Review("de-DE", "FullReview", "<p>Bürstenloser Motor</p>"),
            Review("en-US", "FullReview", "<p>Brushless motor</p>"),
        ],
        properties:
        [
            Property("Features", multivalue: true, values: [Value("en-US", "LED work light"), Value("en-US", "Brushless motor"), Value("de-DE", "LED-Licht")]),
            Property("Material", values: [Value("en-US", "Glass-fibre reinforced"), Value("de-DE", "Glasfaserverstärkt")]),
            Property("Voltage", multilanguage: false, values: [Value(null, 18.0)]),
        ]);

    public static object Variation() => Product(
        "p1042b", "SKU-1042-B", "Cordless drill 18V, blue", mainProductId: "p1042",
        localizedName: new() { ["en-US"] = "Cordless drill 18V, blue" },
        reviews: [Review("en-US", "FullReview", "<p>Brushless motor</p>", inherited: true)],
        properties: [Property("Material", values: [Value("en-US", "Glass-fibre reinforced", inherited: true)])]);
}
