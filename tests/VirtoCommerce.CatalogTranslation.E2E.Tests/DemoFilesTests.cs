namespace VirtoCommerce.CatalogTranslation.E2E.Tests;

/// <summary>Runs only when <c>VC_DEMO_OUT</c> names a folder (and the E2E variables are set).</summary>
public sealed class DemoFactAttribute : FactAttribute
{
    public DemoFactAttribute()
    {
        if (!E2EPlatform.Configured || string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("VC_DEMO_OUT")))
        {
            Skip = "Set VC_E2E_URL, VC_E2E_API_KEY and VC_DEMO_OUT to (re)generate the demo workbooks.";
        }
    }
}

/// <summary>
/// Writes the workbooks of demo\README.md from a freshly seeded catalog (demo\Setup-Demo.ps1). They stay valid as
/// long as the seed texts don't change, because Source Digest and Product Id depend only on those.
/// </summary>
[Collection(E2EGroup.Name)]
public sealed class DemoFilesTests(E2EPlatform platform)
{
    /// <summary>What the translator typed: every case the demo shows, including one mistake (onclick).</summary>
    public static readonly (string Code, string Field, string Language, string Text)[] Translations =
    [
        ("SKU-1042", "name", "fr-FR", "Perceuse sans fil 18V"),
        ("SKU-1042", "description:QuickReview", "de-DE", "Kompakter 18-V-Bohrer für jeden Tag."),
        ("SKU-1042", "property:Material", "de-DE", "[DELETE]"),
        ("SKU-1042", "property:Features[1]", "de-DE", "Bürstenloser Motor"),
        ("SKU-1042", "property:Features[2]", "de-DE", "LED-Arbeitslicht"),
        ("SKU-1042-B", "name", "de-DE", "Akku-Bohrschrauber 18V, blau"),
        ("SKU-1043", "name", "de-DE", "Schlagbohrmaschine 750W"),
        ("SKU-1043", "description:FullReview", "de-DE", "<p onclick=\"track()\">750-W-Motor mit Schlagfunktion für Mauerwerk.</p>"),
        ("SKU-2001", "name", "fr-FR", "Visseuse à chocs"),
        ("SKU-2001", "property:Material", "fr-FR", "=Boîtier aluminium"),
    ];

    [DemoFact]
    public async Task Write_demo_workbooks()
    {
        string folder = Path.GetFullPath(Environment.GetEnvironmentVariable("VC_DEMO_OUT")!);
        Directory.CreateDirectory(folder);
        string export = await platform.ExportAsync("1-export.xlsx");
        File.Copy(export, Path.Combine(folder, "1-export.xlsx"), overwrite: true);

        E2EPlatform.Fill(export, Path.Combine(folder, "2-translated.xlsx"), Translations);
        E2EPlatform.Fill(export, Path.Combine(folder, "3-translated-fixed.xlsx"),
            [.. Translations.Select(t => t.Text.StartsWith("<p onclick", StringComparison.Ordinal) ? t with { Text = "<p>750-W-Motor mit Schlagfunktion für Mauerwerk.</p>" } : t)]);
    }
}
