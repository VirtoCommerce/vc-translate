namespace VirtoCommerce.CatalogTranslation.Core.Tests;

public class MergeEngineTests
{
    private const string Html = "<p>Brushless motor, two speeds, <strong>LED</strong> work light.</p>";

    private static readonly CatalogLanguages Languages = new("en-US", ["de-DE", "fr-FR"]);

    private static ProductContent Drill() => new()
    {
        Id = "vcst6666-sku-1042",
        Code = "SKU-1042",
        Fields =
        [
            new FieldContent { Key = FieldKey.Name, Source = "Cordless drill 18V", Translations = new Dictionary<string, string> { ["de-DE"] = "Akku-Bohrschrauber 18V" } },
            new FieldContent { Key = FieldKey.Description("FullReview"), Source = Html, Translations = new Dictionary<string, string> { ["de-DE"] = "<p>Bürstenloser Motor</p>" } },
            new FieldContent { Key = FieldKey.Property("Material"), Source = "Glass-fibre reinforced" },
            new FieldContent { Key = FieldKey.Property("Features", 1), Source = "Brushless motor" },
            new FieldContent { Key = FieldKey.Property("Voltage"), Source = "18", NotTranslatableReason = "Property Voltage isn't multilanguage." },
        ],
    };

    private static ProductContent Variation() => new()
    {
        Id = "vcst6666-sku-1042-b",
        Code = "SKU-1042-B",
        MainProductCode = "SKU-1042",
        Fields =
        [
            new FieldContent { Key = FieldKey.Name, Source = "Cordless drill 18V, blue" },
            new FieldContent { Key = FieldKey.Description("FullReview"), Source = Html, IsInherited = true },
        ],
    };

    private static ImportRow Row(string field, string? de = null, string? fr = null, string? digest = null, string code = "SKU-1042", string? source = null, int row = 2)
    {
        string? src = source ?? (FieldKey.TryParse(field, out FieldKey? key) ? Drill().GetField(key)?.Source : null);
        return new ImportRow
        {
            RowNumber = row,
            ProductCode = code,
            Field = field,
            SourceDigest = digest ?? SourceDigest.Compute(src),
            Translations = new Dictionary<string, string?> { ["de-DE"] = de, ["fr-FR"] = fr },
        };
    }

    private static LanguageDecision De(RowDecision d) => d.Languages.Single(l => l.Language == "de-DE");

    private static LanguageDecision Fr(RowDecision d) => d.Languages.Single(l => l.Language == "fr-FR");

    // ---- BR-4: row errors ----

    [Fact]
    public void Unknown_field_key_is_an_error_for_every_language()
    {
        RowDecision d = MergeEngine.Evaluate(Row("title", de: "x", digest: "0000000000000000"), Drill(), Languages);

        Assert.Null(d.Field);
        Assert.All(d.Languages, l => Assert.Equal(RowAction.Error, l.Action));
        Assert.Contains("Unknown field 'title'", De(d).Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Unknown_product_is_an_error()
    {
        RowDecision d = MergeEngine.Evaluate(Row("name", de: "x", code: "SKU-9999"), null, Languages);

        Assert.Equal(RowAction.Error, De(d).Action);
        Assert.Equal(RowAction.Error, Fr(d).Action);
        Assert.Equal("Unknown product code 'SKU-9999'.", De(d).Message);
    }

    [Fact]
    public void Product_id_must_belong_to_the_code()
    {
        ImportRow wrong = new() { ProductCode = "SKU-1042", ProductId = "other-id", Field = "name", SourceDigest = SourceDigest.Compute("Cordless drill 18V"), Translations = new Dictionary<string, string?> { ["de-DE"] = "x" } };
        ImportRow right = new() { ProductCode = "SKU-1042", ProductId = "VCST6666-SKU-1042", Field = "name", SourceDigest = SourceDigest.Compute("Cordless drill 18V"), Translations = new Dictionary<string, string?> { ["de-DE"] = "x" } };

        Assert.Equal(RowAction.Error, De(MergeEngine.Evaluate(wrong, Drill(), Languages)).Action);
        Assert.Equal(RowAction.Apply, De(MergeEngine.Evaluate(right, Drill(), Languages)).Action);
    }

    [Theory]
    [InlineData("property:Colour", "Product SKU-1042 has no property property:Colour.")]
    [InlineData("property:Features[3]", "Product SKU-1042 has no property property:Features[3].")]
    [InlineData("description:QuickReview", "Product SKU-1042 has no field description:QuickReview.")]
    public void Unknown_field_on_product_is_an_error(string field, string message)
    {
        RowDecision d = MergeEngine.Evaluate(Row(field, de: "x", source: "anything"), Drill(), Languages);

        Assert.Equal(RowAction.Error, De(d).Action);
        Assert.Equal(message, De(d).Message);
    }

    // ---- BR-1: languages ----

    [Fact]
    public void Default_language_column_is_an_error_when_filled()
    {
        ImportRow row = new()
        {
            ProductCode = "SKU-1042",
            Field = "name",
            SourceDigest = SourceDigest.Compute("Cordless drill 18V"),
            Translations = new Dictionary<string, string?> { ["en-US"] = "Changed source", ["de-DE"] = "Akku" },
        };

        RowDecision d = MergeEngine.Evaluate(row, Drill(), Languages);

        LanguageDecision en = d.Languages.Single(l => l.Language == "en-US");
        Assert.Equal(RowAction.Error, en.Action);
        Assert.Contains("default (source) language", en.Message, StringComparison.Ordinal);
        Assert.Equal(RowAction.Apply, De(d).Action);
    }

    [Theory]
    [InlineData("es-ES", "Hola", RowAction.Error)]
    [InlineData("es-ES", "", RowAction.Unchanged)]
    [InlineData("en-US", null, RowAction.Unchanged)]
    public void Language_not_writable(string language, string? cell, RowAction expected)
    {
        ImportRow row = new()
        {
            ProductCode = "SKU-1042",
            Field = "name",
            SourceDigest = SourceDigest.Compute("Cordless drill 18V"),
            Translations = new Dictionary<string, string?> { [language] = cell },
        };

        LanguageDecision d = MergeEngine.Evaluate(row, Drill(), Languages).Languages.Single();

        Assert.Equal(expected, d.Action);
        if (expected == RowAction.Error)
        {
            Assert.Equal("Language es-ES isn't a language of this catalog.", d.Message);
        }
    }

    [Fact]
    public void Language_columns_match_case_insensitively()
    {
        ImportRow row = new()
        {
            ProductCode = "SKU-1042",
            Field = "name",
            SourceDigest = SourceDigest.Compute("Cordless drill 18V"),
            Translations = new Dictionary<string, string?> { ["DE-de"] = "Akku-Bohrschrauber 18V" },
        };

        Assert.Equal(RowAction.Unchanged, MergeEngine.Evaluate(row, Drill(), Languages).Languages.Single().Action);
    }

    // ---- BR-2: empty keeps, [DELETE] clears, equal is Unchanged ----

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("\t\n")]
    public void Empty_cell_keeps_current_value(string? cell)
    {
        LanguageDecision d = De(MergeEngine.Evaluate(Row("name", de: cell), Drill(), Languages));

        Assert.Equal(RowAction.Unchanged, d.Action);
        Assert.False(d.IsWrite);
        Assert.Equal("Empty cell: current value kept", d.Message);
    }

    [Theory]
    [InlineData("[DELETE]")]
    [InlineData(" [delete] ")]
    public void Delete_marker_clears_existing_value(string cell)
    {
        RowDecision d = MergeEngine.Evaluate(Row("name", de: cell), Drill(), Languages);

        Assert.Equal(RowAction.Delete, De(d).Action);
        Assert.Null(De(d).NewValue);
        Assert.True(De(d).IsWrite);
        Assert.True(d.HasWrites);
    }

    [Fact]
    public void Delete_marker_without_value_is_unchanged()
    {
        LanguageDecision d = Fr(MergeEngine.Evaluate(Row("name", fr: "[DELETE]"), Drill(), Languages));

        Assert.Equal(RowAction.Unchanged, d.Action);
        Assert.Equal("Nothing to delete", d.Message);
    }

    [Theory]
    [InlineData("Akku-Bohrschrauber 18V")]
    [InlineData("  Akku-Bohrschrauber 18V \r\n")]
    public void Same_value_is_unchanged(string cell)
    {
        RowDecision d = MergeEngine.Evaluate(Row("name", de: cell), Drill(), Languages);

        Assert.Equal(RowAction.Unchanged, De(d).Action);
        Assert.Equal("Same as the current value", De(d).Message);
        Assert.False(d.HasWrites);
    }

    [Fact]
    public void New_value_is_applied_normalized()
    {
        RowDecision d = MergeEngine.Evaluate(Row("name", de: " Akku-Bohrer\r\n18V ", fr: "Perceuse sans fil 18V"), Drill(), Languages);

        Assert.Equal(RowAction.Apply, De(d).Action);
        Assert.Equal("Akku-Bohrer\n18V", De(d).NewValue);
        Assert.Equal(RowAction.Apply, Fr(d).Action);
        Assert.Equal("Perceuse sans fil 18V", Fr(d).NewValue);
        Assert.Null(Fr(d).Message);
        Assert.False(Fr(d).StaleOverridden);
    }

    [Fact]
    public void Property_value_is_applied()
    {
        LanguageDecision d = De(MergeEngine.Evaluate(Row("property:Features[1]", de: "Bürstenloser Motor"), Drill(), Languages));

        Assert.Equal(RowAction.Apply, d.Action);
        Assert.Equal("Bürstenloser Motor", d.NewValue);
    }

    // ---- BR-3: stale source ----

    [Fact]
    public void Missing_digest_is_an_error()
    {
        ImportRow row = new() { ProductCode = "SKU-1042", Field = "name", SourceDigest = " ", Translations = new Dictionary<string, string?> { ["de-DE"] = "x" } };

        LanguageDecision d = MergeEngine.Evaluate(row, Drill(), Languages).Languages.Single();

        Assert.Equal(RowAction.Error, d.Action);
        Assert.Equal("Source Digest is missing; export the file again.", d.Message);
    }

    [Fact]
    public void Changed_source_is_stale()
    {
        string exportedDigest = SourceDigest.Compute("Cordless drill 18 V (old text)");

        RowDecision d = MergeEngine.Evaluate(Row("name", de: "Akku-Bohrer", fr: "", digest: exportedDigest), Drill(), Languages);

        Assert.Equal(RowAction.Stale, De(d).Action);
        Assert.Contains("--accept-stale", De(d).Message, StringComparison.Ordinal);
        Assert.Equal(RowAction.Unchanged, Fr(d).Action);
        Assert.False(d.HasWrites);
    }

    [Fact]
    public void Accept_stale_applies_and_flags_the_override()
    {
        string exportedDigest = SourceDigest.Compute("old text");
        MergeOptions options = new() { AcceptStale = true };

        LanguageDecision apply = De(MergeEngine.Evaluate(Row("name", de: "Akku-Bohrer", digest: exportedDigest), Drill(), Languages, options));
        LanguageDecision delete = De(MergeEngine.Evaluate(Row("name", de: "[DELETE]", digest: exportedDigest), Drill(), Languages, options));
        LanguageDecision same = De(MergeEngine.Evaluate(Row("name", de: "Akku-Bohrschrauber 18V", digest: exportedDigest), Drill(), Languages, options));
        LanguageDecision nothing = Fr(MergeEngine.Evaluate(Row("name", fr: "[DELETE]", digest: exportedDigest), Drill(), Languages, options));

        Assert.Equal((RowAction.Apply, true), (apply.Action, apply.StaleOverridden));
        Assert.Equal("(stale, accepted with --accept-stale)", apply.Message);
        Assert.Equal((RowAction.Delete, true), (delete.Action, delete.StaleOverridden));
        Assert.Equal((RowAction.Unchanged, true), (same.Action, same.StaleOverridden));
        Assert.Equal((RowAction.Unchanged, true), (nothing.Action, nothing.StaleOverridden));
    }

    [Fact]
    public void Digest_matches_after_source_whitespace_and_line_ending_changes()
    {
        ProductContent product = new()
        {
            Id = "p1",
            Code = "P1",
            Fields = [new FieldContent { Key = FieldKey.Name, Source = "Line one\r\nLine two " }],
        };
        ImportRow row = new()
        {
            ProductCode = "P1",
            Field = "name",
            SourceDigest = SourceDigest.Compute("Line one\nLine two"),
            Translations = new Dictionary<string, string?> { ["de-DE"] = "Zeile" },
        };

        Assert.Equal(RowAction.Apply, MergeEngine.Evaluate(row, product, Languages).Languages.Single().Action);
    }

    // ---- Q5: target changed in the back office after export ----

    [Fact]
    public void Changed_target_is_stale_when_target_digest_is_present()
    {
        static ImportRow Make(string targetDigest) => new()
        {
            ProductCode = "SKU-1042",
            Field = "name",
            SourceDigest = SourceDigest.Compute("Cordless drill 18V"),
            Translations = new Dictionary<string, string?> { ["de-DE"] = "Akku-Bohrer" },
            TargetDigests = new Dictionary<string, string> { ["de-DE"] = targetDigest },
        };

        LanguageDecision stale = MergeEngine.Evaluate(Make(SourceDigest.Compute("Old German name")), Drill(), Languages).Languages.Single();
        LanguageDecision fresh = MergeEngine.Evaluate(Make(SourceDigest.Compute("Akku-Bohrschrauber 18V")), Drill(), Languages).Languages.Single();
        LanguageDecision blank = MergeEngine.Evaluate(Make(""), Drill(), Languages).Languages.Single();
        LanguageDecision accepted = MergeEngine.Evaluate(Make(SourceDigest.Compute("Old German name")), Drill(), Languages, new MergeOptions { AcceptStale = true }).Languages.Single();

        Assert.Equal(RowAction.Stale, stale.Action);
        Assert.Contains("changed in the catalog after export", stale.Message, StringComparison.Ordinal);
        Assert.Equal(RowAction.Apply, fresh.Action);
        Assert.Equal(RowAction.Apply, blank.Action);
        Assert.Equal((RowAction.Apply, true), (accepted.Action, accepted.StaleOverridden));
    }

    // ---- BR-5, BR-9: skipped ----

    [Fact]
    public void Non_translatable_property_is_skipped()
    {
        LanguageDecision d = De(MergeEngine.Evaluate(Row("property:Voltage", de: "18"), Drill(), Languages));

        Assert.Equal(RowAction.Skipped, d.Action);
        Assert.Equal("Property Voltage isn't multilanguage.", d.Message);
    }

    [Fact]
    public void Inherited_value_on_variation_is_skipped()
    {
        ImportRow row = Row("description:FullReview", de: "<p>Neu</p>", code: "SKU-1042-B");

        LanguageDecision d = De(MergeEngine.Evaluate(row, Variation(), Languages));

        Assert.Equal(RowAction.Skipped, d.Action);
        Assert.Equal("Inherited from parent SKU-1042; translate it on the main product.", d.Message);
    }

    [Fact]
    public void Inherited_without_known_parent_code()
    {
        ProductContent v = new()
        {
            Id = "v",
            Code = "V",
            Fields = [new FieldContent { Key = FieldKey.Name, Source = "x", IsInherited = true }],
        };
        ImportRow row = new() { ProductCode = "V", Field = "name", SourceDigest = SourceDigest.Compute("x"), Translations = new Dictionary<string, string?> { ["de-DE"] = "y" } };

        Assert.Equal("Inherited from the main product; translate it on the main product.", MergeEngine.Evaluate(row, v, Languages).Languages.Single().Message);
    }

    [Fact]
    public void Variation_own_name_is_applied()
    {
        ImportRow row = Row("name", de: "Akku-Bohrschrauber 18V, blau", code: "SKU-1042-B", source: "Cordless drill 18V, blue");

        Assert.Equal(RowAction.Apply, De(MergeEngine.Evaluate(row, Variation(), Languages)).Action);
    }

    // ---- BR-6: HTML ----

    [Fact]
    public void Description_with_disallowed_html_is_an_error()
    {
        LanguageDecision d = De(MergeEngine.Evaluate(Row("description:FullReview", de: "<p onclick=\"x()\">Motor</p>"), Drill(), Languages));

        Assert.Equal(RowAction.Error, d.Action);
        Assert.Equal("HTML not allowed: onclick attribute on <p>", d.Message);
    }

    [Fact]
    public void Description_with_allowed_html_is_applied()
    {
        LanguageDecision d = Fr(MergeEngine.Evaluate(Row("description:FullReview", fr: "<p>Moteur sans balais</p>"), Drill(), Languages));

        Assert.Equal(RowAction.Apply, d.Action);
        Assert.Equal("<p>Moteur sans balais</p>", d.NewValue);
    }

    [Fact]
    public void Html_is_not_checked_on_names()
    {
        Assert.Equal(RowAction.Apply, De(MergeEngine.Evaluate(Row("name", de: "Bohrer <18V>"), Drill(), Languages)).Action);
    }

    [Fact]
    public void Custom_html_allow_list_is_used()
    {
        MergeOptions options = new() { Html = new HtmlAllowList(["b"], [], []) };

        Assert.Equal(RowAction.Error, De(MergeEngine.Evaluate(Row("description:FullReview", de: "<p>x</p>"), Drill(), Languages, options)).Action);
    }

    // ---- BR-8: the reader un-escapes; the engine takes text literally ----

    [Theory]
    [InlineData("-Glasfaser")]
    [InlineData("'=quoted on purpose")]
    public void Formula_like_text_is_applied_literally(string cell)
    {
        LanguageDecision d = De(MergeEngine.Evaluate(Row("property:Material", de: cell), Drill(), Languages));

        Assert.Equal(RowAction.Apply, d.Action);
        Assert.Equal(cell, d.NewValue);
    }

    // ---- BR-7: idempotency ----

    [Fact]
    public void Importing_the_same_file_twice_is_unchanged_the_second_time()
    {
        ProductContent product = Drill();
        ImportRow[] rows =
        [
            Row("name", de: "Akku-Bohrer 18V", fr: "Perceuse 18V", row: 2),
            Row("description:FullReview", de: "<p>Neu</p>", fr: "", row: 3),
            Row("property:Material", de: "=Glasfaser", fr: "[DELETE]", row: 4),
            Row("property:Features[1]", de: "[DELETE]", fr: "Moteur", row: 5),
            Row("property:Voltage", de: "18", row: 6),
        ];

        IReadOnlyList<RowDecision> first = MergeEngine.Plan(rows, _ => product, Languages);
        Assert.Contains(first, r => r.HasWrites);

        ProductContent after = ApplyDecisions(product, first);
        IReadOnlyList<RowDecision> second = MergeEngine.Plan(rows, _ => after, Languages);

        Assert.All(second.SelectMany(r => r.Languages), l => Assert.Contains(l.Action, new[] { RowAction.Unchanged, RowAction.Skipped }));
        Assert.DoesNotContain(second, r => r.HasWrites);
    }

    // ---- Plan ----

    [Fact]
    public void Plan_flags_duplicate_rows_and_resolves_products()
    {
        List<string> resolved = [];
        ImportRow[] rows =
        [
            Row("name", de: "A", row: 2),
            Row("NAME", de: "B", code: "sku-1042", row: 3),
            Row("name", de: "C", code: "SKU-9999", row: 4),
            Row("bogus", de: "D", row: 5),
            Row("bogus", de: "E", row: 6),
        ];

        IReadOnlyList<RowDecision> plan = MergeEngine.Plan(rows, r =>
        {
            resolved.Add(r.ProductCode);
            return string.Equals(r.ProductCode, "SKU-1042", StringComparison.OrdinalIgnoreCase) ? Drill() : null;
        }, Languages);

        Assert.Equal(5, plan.Count);
        Assert.Equal(RowAction.Apply, De(plan[0]).Action);
        Assert.Equal(RowAction.Error, De(plan[1]).Action);
        Assert.Equal("Duplicate row: product sku-1042, field name already appears in row 2.", De(plan[1]).Message);
        Assert.Equal("Unknown product code 'SKU-9999'.", De(plan[2]).Message);
        Assert.Equal(RowAction.Error, De(plan[3]).Action);
        Assert.Equal(RowAction.Error, De(plan[4]).Action);
        Assert.Equal(["SKU-1042", "SKU-9999", "SKU-1042", "SKU-1042"], resolved);
    }

    // ---- list properties: [n] is paired by position, so writes must keep each language a gap-free prefix ----

    private static readonly string[] FeatureSources = ["Brushless motor", "LED work light", "Two speeds"];

    /// <summary>Features with three en-US values; de-DE has the values given (null = none at that position).</summary>
    private static ProductContent Features(params string?[] de) => new()
    {
        Id = "p",
        Code = "SKU-1042",
        Fields = [.. FeatureSources.Select((source, i) => new FieldContent
        {
            Key = FieldKey.Property("Features", i + 1),
            Source = source,
            Translations = i < de.Length && de[i] is { } t ? new Dictionary<string, string> { ["de-DE"] = t } : [],
        })],
    };

    private static ImportRow FeatureRow(int n, string de) => new()
    {
        RowNumber = n + 1,
        ProductCode = "SKU-1042",
        Field = $"property:Features[{n}]",
        SourceDigest = SourceDigest.Compute(FeatureSources[n - 1]),
        Translations = new Dictionary<string, string?> { ["de-DE"] = de },
    };

    [Fact]
    public void A_list_value_after_a_gap_is_rejected()
    {
        IReadOnlyList<RowDecision> gap = MergeEngine.Plan([FeatureRow(3, "Zwei Gänge")], _ => Features(), Languages);
        IReadOnlyList<RowDecision> filled = MergeEngine.Plan([FeatureRow(1, "Bürstenlos"), FeatureRow(2, "LED-Licht"), FeatureRow(3, "Zwei Gänge")], _ => Features(), Languages);
        IReadOnlyList<RowDecision> next = MergeEngine.Plan([FeatureRow(2, "LED-Licht")], _ => Features("Bürstenlos"), Languages);

        Assert.Equal(RowAction.Error, De(gap[0]).Action);
        Assert.Equal("de-DE has no value for Features[1], so this one can't be stored as Features[3]: list values are paired with the source by position. Translate the earlier values too.", De(gap[0]).Message);
        Assert.All(filled, d => Assert.Equal(RowAction.Apply, De(d).Action));
        Assert.Equal(RowAction.Apply, De(next[0]).Action);
    }

    [Fact]
    public void Deleting_a_list_value_that_has_later_values_is_rejected()
    {
        ProductContent product = Features("Bürstenlos", "LED-Licht");

        IReadOnlyList<RowDecision> middle = MergeEngine.Plan([FeatureRow(1, "[DELETE]")], _ => product, Languages);
        IReadOnlyList<RowDecision> last = MergeEngine.Plan([FeatureRow(2, "[DELETE]")], _ => product, Languages);
        IReadOnlyList<RowDecision> both = MergeEngine.Plan([FeatureRow(1, "[DELETE]"), FeatureRow(2, "[DELETE]")], _ => product, Languages);

        Assert.Equal(RowAction.Error, De(middle[0]).Action);
        Assert.StartsWith("Deleting Features[1] would move the later de-DE values up a position", De(middle[0]).Message, StringComparison.Ordinal);
        Assert.Equal(RowAction.Delete, De(last[0]).Action);
        Assert.All(both, d => Assert.Equal(RowAction.Delete, De(d).Action));
    }

    [Fact]
    public void Rejecting_one_list_write_rejects_the_ones_that_depended_on_it()
    {
        // [2] would follow [1], but [1] is a delete that leaves [2] behind; once [1] is rejected [2] is fine again
        IReadOnlyList<RowDecision> plan = MergeEngine.Plan([FeatureRow(1, "[DELETE]"), FeatureRow(3, "Zwei Gänge")], _ => Features("Bürstenlos", "LED-Licht"), Languages);

        Assert.Equal(RowAction.Error, De(plan[0]).Action);
        Assert.Equal(RowAction.Apply, De(plan[1]).Action);
    }

    [Fact]
    public void Changed_target_does_not_block_a_cell_that_changes_nothing()
    {
        // the second import of a file: the target differs from export time only because the first import wrote it
        ImportRow row = new()
        {
            ProductCode = "SKU-1042",
            Field = "name",
            SourceDigest = SourceDigest.Compute("Cordless drill 18V"),
            Translations = new Dictionary<string, string?> { ["de-DE"] = "Akku-Bohrschrauber 18V" },
            TargetDigests = new Dictionary<string, string> { ["de-DE"] = SourceDigest.Compute(null) },
        };

        Assert.Equal(RowAction.Unchanged, MergeEngine.Evaluate(row, Drill(), Languages).Languages.Single().Action);
    }

    [Fact]
    public void Arguments_are_validated()
    {
        Assert.Throws<ArgumentNullException>(() => MergeEngine.Evaluate(null!, Drill(), Languages));
        Assert.Throws<ArgumentNullException>(() => MergeEngine.Evaluate(Row("name"), Drill(), null!));
        Assert.Throws<ArgumentNullException>(() => MergeEngine.Plan(null!, _ => null, Languages));
        Assert.Throws<ArgumentNullException>(() => MergeEngine.Plan([], null!, Languages));
    }

    /// <summary>What the writer will do with the decisions, applied to the in-memory snapshot.</summary>
    private static ProductContent ApplyDecisions(ProductContent product, IEnumerable<RowDecision> decisions)
    {
        Dictionary<FieldKey, Dictionary<string, string>> values = product.Fields.ToDictionary(
            f => f.Key,
            f => f.Translations.ToDictionary(kv => kv.Key, kv => kv.Value, StringComparer.OrdinalIgnoreCase));

        foreach (RowDecision row in decisions.Where(r => r.Field is not null))
        {
            foreach (LanguageDecision l in row.Languages)
            {
                if (l.Action == RowAction.Apply)
                {
                    values[row.Field!][l.Language] = l.NewValue!;
                }
                else if (l.Action == RowAction.Delete)
                {
                    values[row.Field!].Remove(l.Language);
                }
            }
        }

        return new ProductContent
        {
            Id = product.Id,
            Code = product.Code,
            MainProductCode = product.MainProductCode,
            Fields = product.Fields.Select(f => new FieldContent
            {
                Key = f.Key,
                Source = f.Source,
                IsInherited = f.IsInherited,
                NotTranslatableReason = f.NotTranslatableReason,
                Translations = values[f.Key],
            }).ToList(),
        };
    }
}
