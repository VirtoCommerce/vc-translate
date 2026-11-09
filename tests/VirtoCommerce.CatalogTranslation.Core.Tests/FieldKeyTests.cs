namespace VirtoCommerce.CatalogTranslation.Core.Tests;

public class FieldKeyTests
{
    [Theory]
    [InlineData("name", FieldKind.Name, null, null, "name")]
    [InlineData("  NAME ", FieldKind.Name, null, null, "name")]
    [InlineData("description:FullReview", FieldKind.Description, "FullReview", null, "description:FullReview")]
    [InlineData("Description: QuickReview ", FieldKind.Description, "QuickReview", null, "description:QuickReview")]
    [InlineData("property:Material", FieldKind.Property, "Material", null, "property:Material")]
    [InlineData("property:Features[2]", FieldKind.Property, "Features", 2, "property:Features[2]")]
    [InlineData("PROPERTY:Features [12]", FieldKind.Property, "Features", 12, "property:Features[12]")]
    [InlineData("property:Size [cm]", FieldKind.Property, "Size [cm]", null, "property:Size [cm]")]
    [InlineData("property:Color: primary", FieldKind.Property, "Color: primary", null, "property:Color: primary")]
    public void Parse_and_format(string text, FieldKind kind, string? qualifier, int? index, string formatted)
    {
        FieldKey key = FieldKey.Parse(text);

        Assert.Equal(kind, key.Kind);
        Assert.Equal(qualifier, key.Qualifier);
        Assert.Equal(index, key.Index);
        Assert.Equal(formatted, key.ToString());
        Assert.Equal(key, FieldKey.Parse(key.ToString()));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("title")]
    [InlineData("names")]
    [InlineData("description:")]
    [InlineData("description:   ")]
    [InlineData("property:")]
    [InlineData("property:[2]")]
    [InlineData("property:Features[0]")]
    [InlineData("seo:title")]
    public void TryParse_rejects(string? text)
    {
        Assert.False(FieldKey.TryParse(text, out FieldKey? key));
        Assert.Null(key);
    }

    [Fact]
    public void Parse_throws_with_expected_formats()
    {
        FormatException ex = Assert.Throws<FormatException>(() => FieldKey.Parse("title"));
        Assert.Contains("property:<Name>[n]", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Equality_ignores_qualifier_case_but_not_index()
    {
        Assert.Equal(FieldKey.Property("features", 1), FieldKey.Parse("property:Features[1]"));
        Assert.Equal(FieldKey.Property("features", 1).GetHashCode(), FieldKey.Parse("property:Features[1]").GetHashCode());
        Assert.NotEqual(FieldKey.Property("Features", 1), FieldKey.Property("Features", 2));
        Assert.NotEqual(FieldKey.Property("Features"), FieldKey.Property("Features", 1));
        Assert.NotEqual(FieldKey.Description("Material"), FieldKey.Property("Material"));
        Assert.True(FieldKey.Name == FieldKey.Parse("name"));
        Assert.True(FieldKey.Name != FieldKey.Description("FullReview"));
        Assert.False(FieldKey.Name.Equals(null));
        Assert.False(FieldKey.Name.Equals("name"));
    }

    [Theory]
    [InlineData("name", "Text")]
    [InlineData("description:FullReview", "Html")]
    [InlineData("property:Material", "Property")]
    public void FieldType_column(string text, string fieldType)
    {
        Assert.Equal(fieldType, FieldKey.Parse(text).FieldType);
    }

    [Fact]
    public void Factories_validate_arguments()
    {
        Assert.ThrowsAny<ArgumentException>(() => FieldKey.Description(" "));
        Assert.ThrowsAny<ArgumentException>(() => FieldKey.Property(""));
        Assert.Throws<ArgumentOutOfRangeException>(() => FieldKey.Property("Features", 0));
    }
}
