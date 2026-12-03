namespace VirtoCommerce.CatalogTranslation.Core.Tests;

public class ModelTests
{
    [Fact]
    public void Catalog_languages()
    {
        CatalogLanguages langs = new(" en-US ", ["de-DE", "EN-us", "fr-FR", " ", "de-de"]);

        Assert.Equal("en-US", langs.Default);
        Assert.Equal(["de-DE", "fr-FR"], langs.Targets);
        Assert.True(langs.IsDefault("EN-US"));
        Assert.True(langs.Contains("en-us"));
        Assert.True(langs.IsTarget("DE-DE"));
        Assert.False(langs.IsTarget("en-US"));
        Assert.False(langs.IsTarget("es-ES"));
        Assert.False(langs.Contains(null!));
    }

    [Fact]
    public void Field_translations_are_case_insensitive()
    {
        FieldContent f = new() { Key = FieldKey.Name, Translations = new Dictionary<string, string> { ["de-DE"] = "x" } };

        Assert.Equal("x", f.GetTranslation("DE-de"));
        Assert.Null(f.GetTranslation("fr-FR"));
    }

    [Fact]
    public void Product_fields_are_looked_up_by_key()
    {
        ProductContent p = new()
        {
            Id = "1",
            Code = "A",
            Fields = [new FieldContent { Key = FieldKey.Property("Features", 2) }],
        };

        Assert.NotNull(p.GetField(FieldKey.Parse("property:features[2]")));
        Assert.Null(p.GetField(FieldKey.Property("Features", 1)));
        Assert.Single(p.Fields);
    }

    [Fact]
    public void Text_normalizer()
    {
        Assert.Equal(string.Empty, TextNormalizer.Normalize(null));
        Assert.Equal("a\nb\nc", TextNormalizer.Normalize("  a\r\nb\rc \t"));
        Assert.True(TextNormalizer.AreEquivalent(null, ""));
        Assert.True(TextNormalizer.AreEquivalent("é", "é"));
        Assert.False(TextNormalizer.AreEquivalent("a", "A"));
    }
}
