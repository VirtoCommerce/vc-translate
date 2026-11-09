using System.Text.Json;

using VirtoCommerce.CatalogTranslation.Core;

using static VirtoCommerce.CatalogTranslation.Client.Tests.ProductFixtures;

namespace VirtoCommerce.CatalogTranslation.Client.Tests;

public class ProductMapperTests
{
    private static readonly CatalogLanguages Languages = new("en-US", ["de-DE", "fr-FR"]);

    private static ProductContent Map(object product, string? mainCode = null)
    {
        ProductDto dto = JsonSerializer.Deserialize<ProductDto>(JsonSerializer.Serialize(product), VcApiClient.Json)!;
        return ProductMapper.Map(dto, Languages, mainCode);
    }

    private static FieldContent Field(ProductContent p, string key) => p.GetField(FieldKey.Parse(key)) ?? throw new KeyNotFoundException(key);

    [Fact]
    public void Maps_name_descriptions_and_properties()
    {
        ProductContent p = Map(Drill());

        Assert.Equal(("p1042", "SKU-1042"), (p.Id, p.Code));
        Assert.Equal(
            ["name", "description:FullReview", "description:QuickReview", "property:Features[1]", "property:Features[2]", "property:Material", "property:Voltage"],
            p.Fields.Select(f => f.Key.ToString()));

        FieldContent name = Field(p, "name");
        Assert.Equal("Cordless drill 18V", name.Source);
        Assert.Equal("Akku-Bohrschrauber 18V", name.GetTranslation("de-DE"));
        Assert.Null(name.GetTranslation("en-US"));

        Assert.Equal("<p>Brushless motor</p>", Field(p, "description:FullReview").Source);
        Assert.Equal("<p>Bürstenloser Motor</p>", Field(p, "description:FullReview").GetTranslation("de-DE"));
        Assert.Null(Field(p, "description:QuickReview").GetTranslation("de-DE"));
    }

    [Fact]
    public void Multivalue_pairs_values_by_position_in_api_order()
    {
        ProductContent p = Map(Drill());

        Assert.Equal(("LED work light", "LED-Licht"), (Field(p, "property:Features[1]").Source, Field(p, "property:Features[1]").GetTranslation("de-DE")));
        Assert.Equal(("Brushless motor", null), (Field(p, "property:Features[2]").Source, Field(p, "property:Features[2]").GetTranslation("de-DE")));
    }

    [Fact]
    public void Non_multilanguage_and_dictionary_properties_are_not_translatable()
    {
        ProductContent p = Map(Product("x", "X", "X", properties:
        [
            Property("Voltage", multilanguage: false, values: [Value(null, 18.5)]),
            Property("Colour", dictionary: true, values: [Value("en-US", "Blue")]),
            Property("Sizes", multilanguage: false, multivalue: true, values: [Value(null, "S"), Value(null, "M")]),
        ]));

        Assert.Equal("Property Voltage isn't multilanguage.", Field(p, "property:Voltage").NotTranslatableReason);
        Assert.Equal("18.5", Field(p, "property:Voltage").Source);
        Assert.Contains("dictionary property", Field(p, "property:Colour").NotTranslatableReason, StringComparison.Ordinal);
        Assert.Equal("M", Field(p, "property:Sizes[2]").Source);
    }

    [Fact]
    public void Variation_ownership_comes_from_value_level_isInherited()
    {
        ProductContent v = Map(Variation(), mainCode: "SKU-1042");

        Assert.Equal("SKU-1042", v.MainProductCode);
        Assert.False(Field(v, "name").IsInherited);
        Assert.True(Field(v, "description:FullReview").IsInherited);
        Assert.True(Field(v, "property:Material").IsInherited);
    }

    [Fact]
    public void Name_falls_back_to_the_base_name()
    {
        ProductContent p = Map(Product("x", "X", "Base name", localizedName: new() { ["de-DE"] = "Basisname", ["fr-FR"] = "" }));

        FieldContent name = Field(p, "name");
        Assert.Equal("Base name", name.Source);
        Assert.Equal("Basisname", name.GetTranslation("de-DE"));
        Assert.Null(name.GetTranslation("fr-FR"));
    }

    [Fact]
    public void Fields_without_source_are_left_out()
    {
        ProductContent p = Map(Product("x", "X", "", reviews: [Review("de-DE", "FullReview", "<p>Nur deutsch</p>"), Review("en-US", "Empty", " ")],
            properties: [Property("OnlyGerman", values: [Value("de-DE", "nur")]), Property("NoValues")]));

        Assert.Empty(p.Fields);
    }

    [Fact]
    public void Values_without_language_count_as_default()
    {
        ProductContent p = Map(Product("x", "X", "X",
            reviews: [Review(null!, "FullReview", "<p>no lang</p>")],
            properties: [Property("Material", values: [Value(null, "Steel"), Value("de-DE", "Stahl")])]));

        Assert.Equal("<p>no lang</p>", Field(p, "description:FullReview").Source);
        Assert.Equal(("Steel", "Stahl"), (Field(p, "property:Material").Source, Field(p, "property:Material").GetTranslation("de-DE")));
    }

    [Fact]
    public void Default_name_helper()
    {
        ProductDto dto = JsonSerializer.Deserialize<ProductDto>(JsonSerializer.Serialize(Drill()), VcApiClient.Json)!;

        Assert.Equal("Cordless drill 18V", ProductMapper.DefaultName(dto, Languages));
    }

    [Theory]
    [InlineData("\"text\"", "text")]
    [InlineData("12.50", "12.50")]
    [InlineData("true", "true")]
    [InlineData("false", "false")]
    [InlineData("null", null)]
    [InlineData("{\"a\":1}", "{\"a\":1}")]
    public void Value_text(string json, string? expected)
    {
        Assert.Equal(expected, ProductMapper.Text(JsonDocument.Parse(json).RootElement));
    }
}
