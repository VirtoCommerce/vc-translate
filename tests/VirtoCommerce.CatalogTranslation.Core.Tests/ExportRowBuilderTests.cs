namespace VirtoCommerce.CatalogTranslation.Core.Tests;

public class ExportRowBuilderTests
{
    private static readonly CatalogLanguages Catalog = new("en-US", ["de-DE", "fr-FR"]);

    private static ExportProduct Drill() => new(
        new ProductContent
        {
            Id = "p1",
            Code = "SKU-1042",
            Fields =
            [
                new FieldContent { Key = FieldKey.Property("Material"), Source = "Glass-fibre", Translations = new Dictionary<string, string> { ["de-DE"] = "Glasfaser", ["fr-FR"] = "Fibre" } },
                new FieldContent { Key = FieldKey.Property("Features", 2), Source = "LED" },
                new FieldContent { Key = FieldKey.Property("Features", 1), Source = "Brushless" },
                new FieldContent { Key = FieldKey.Description("QuickReview"), Source = "Compact" },
                new FieldContent { Key = FieldKey.Description("FullReview"), Source = "<p>Motor</p>", Translations = new Dictionary<string, string> { ["de-DE"] = "<p>Motor</p>" } },
                new FieldContent { Key = FieldKey.Name, Source = "Cordless drill", Translations = new Dictionary<string, string> { ["de-DE"] = "Akku-Bohrer", ["fr-FR"] = " " } },
                new FieldContent { Key = FieldKey.Property("Voltage"), Source = "18", NotTranslatableReason = "not ML" },
                new FieldContent { Key = FieldKey.Property("Empty"), Source = "  " },
            ],
        },
        "Cordless drill",
        "Tools/Drills");

    private static ExportProduct Variation() => new(
        new ProductContent
        {
            Id = "v1",
            Code = "SKU-1042-B",
            MainProductCode = "SKU-1042",
            Fields =
            [
                new FieldContent { Key = FieldKey.Name, Source = "Blue drill" },
                new FieldContent { Key = FieldKey.Description("FullReview"), Source = "<p>Motor</p>", IsInherited = true },
            ],
        },
        "Blue drill",
        "Tools/Drills");

    private static ExportOptions All => new() { Languages = ["de-DE", "fr-FR"] };

    [Fact]
    public void One_row_per_owned_translatable_field_in_a_stable_order()
    {
        IReadOnlyList<ExportRow> rows = ExportRowBuilder.Build([Drill(), Variation()], Catalog, All);

        Assert.Equal(
            [
                "SKU-1042 name", "SKU-1042 description:FullReview", "SKU-1042 description:QuickReview",
                "SKU-1042 property:Features[1]", "SKU-1042 property:Features[2]", "SKU-1042 property:Material",
                "SKU-1042-B name",
            ],
            rows.Select(r => $"{r.ProductCode} {r.Field}"));
    }

    [Fact]
    public void Row_carries_context_digest_and_current_values()
    {
        ExportRow name = ExportRowBuilder.Build([Drill()], Catalog, All)[0];

        Assert.Equal(("SKU-1042", "p1", "Cordless drill", "Tools/Drills"), (name.ProductCode, name.ProductId, name.ProductName, name.CategoryPath));
        Assert.Equal(("en-US", "Cordless drill"), (name.SourceLanguage, name.SourceValue));
        Assert.Equal(SourceDigest.Compute("Cordless drill"), name.SourceDigest);
        Assert.Equal(["de-DE", "fr-FR"], name.Translations.Select(t => t.Key));
        Assert.Equal("Akku-Bohrer", name.Translations[0].Value);
        Assert.Equal(TranslationStatus.Translated, name.Status("de-DE"));
        Assert.Equal(TranslationStatus.Missing, name.Status("FR-fr"));
        Assert.Equal(TranslationStatus.Missing, name.Status("es-ES"));
    }

    [Fact]
    public void Only_missing_keeps_rows_with_an_empty_selected_target()
    {
        ExportOptions missing = new() { Languages = ["de-DE", "fr-FR"], OnlyMissing = true };
        ExportOptions missingDe = new() { Languages = ["de-DE"], OnlyMissing = true };

        IReadOnlyList<ExportRow> both = ExportRowBuilder.Build([Drill()], Catalog, missing);
        IReadOnlyList<ExportRow> de = ExportRowBuilder.Build([Drill()], Catalog, missingDe);

        Assert.DoesNotContain(both, r => r.Field == FieldKey.Property("Material"));
        Assert.Contains(both, r => r.Field == FieldKey.Name);
        Assert.Equal(["description:QuickReview", "property:Features[1]", "property:Features[2]"], de.Select(r => r.Field.ToString()));
    }

    [Theory]
    [InlineData(FieldGroups.Name, new[] { "name" })]
    [InlineData(FieldGroups.Description, new[] { "description:FullReview", "description:QuickReview" })]
    [InlineData(FieldGroups.Properties, new[] { "property:Features[1]", "property:Features[2]", "property:Material" })]
    public void Field_groups_filter_rows(FieldGroups groups, string[] fields)
    {
        IReadOnlyList<ExportRow> rows = ExportRowBuilder.Build([Drill()], Catalog, new ExportOptions { Languages = ["de-DE"], Fields = groups });

        Assert.Equal(fields, rows.Select(r => r.Field.ToString()));
    }

    [Theory]
    [InlineData(null, new[] { "de-DE", "fr-FR" })]
    [InlineData(" all ", new[] { "de-DE", "fr-FR" })]
    [InlineData("fr-fr", new[] { "fr-FR" })]
    [InlineData("fr-FR, de-DE;fr-FR", new[] { "fr-FR", "de-DE" })]
    public void Resolve_languages(string? option, string[] expected)
    {
        Assert.Equal(expected, ExportRowBuilder.ResolveLanguages(option, Catalog));
    }

    [Theory]
    [InlineData("en-US", "default (source) language")]
    [InlineData("es-ES", "isn't a language of this catalog. Catalog languages: de-DE, fr-FR.")]
    public void Resolve_languages_rejects(string option, string message)
    {
        ArgumentException ex = Assert.Throws<ArgumentException>(() => ExportRowBuilder.ResolveLanguages(option, Catalog));
        Assert.Contains(message, ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Catalog_without_target_languages()
    {
        Assert.Throws<ArgumentException>(() => ExportRowBuilder.ResolveLanguages(null, new CatalogLanguages("en-US", [])));
    }

    [Theory]
    [InlineData(null, FieldGroups.All)]
    [InlineData("all", FieldGroups.All)]
    [InlineData("name", FieldGroups.Name)]
    [InlineData("Names, descriptions", FieldGroups.Name | FieldGroups.Description)]
    [InlineData("property;description", FieldGroups.Properties | FieldGroups.Description)]
    public void Field_groups_parser(string? text, FieldGroups expected)
    {
        Assert.Equal(expected, FieldGroupsParser.Parse(text));
    }

    [Fact]
    public void Field_groups_parser_rejects_unknown()
    {
        Assert.Throws<ArgumentException>(() => FieldGroupsParser.Parse("name,seo"));
    }

    [Fact]
    public void Arguments_are_validated()
    {
        Assert.Throws<ArgumentNullException>(() => ExportRowBuilder.Build(null!, Catalog, All));
        Assert.Throws<ArgumentNullException>(() => ExportRowBuilder.Build([], null!, All));
        Assert.Throws<ArgumentNullException>(() => ExportRowBuilder.Build([], Catalog, null!));
        Assert.Throws<ArgumentNullException>(() => ExportRowBuilder.ResolveLanguages("x", null!));
    }
}
