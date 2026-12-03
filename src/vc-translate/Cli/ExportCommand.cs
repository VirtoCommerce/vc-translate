using System.CommandLine;
using System.Diagnostics;
using System.Text;
using System.Text.RegularExpressions;

using VirtoCommerce.CatalogTranslation.Client;
using VirtoCommerce.CatalogTranslation.Core;
using VirtoCommerce.CatalogTranslation.Files;

namespace VirtoCommerce.CatalogTranslation.Cli;

/// <summary><c>vc-translate export</c>: selection → owned values → rows → XLSX or CSV (AC1–AC4).</summary>
public static partial class ExportCommand
{
    public static Command Create(CliEnvironment env, Func<Option<string>> urlOption)
    {
        ArgumentNullException.ThrowIfNull(env);
        ArgumentNullException.ThrowIfNull(urlOption);

        Option<string> url = urlOption();
        Option<string> catalog = new("--catalog") { Description = "Catalog id or name. Required. The whole catalog when nothing else is selected.", Required = true };
        Option<string[]> category = new("--category") { Description = "Category id, code or path (Tools/Power tools). Repeatable." };
        Option<bool> subcategories = new("--include-subcategories") { Description = "Also products in all child categories of --category." };
        Option<bool> variations = new("--include-variations") { Description = "Add variation rows under each main product." };
        Option<string[]> sku = new("--sku") { Description = "Product code (SKU). Repeatable, or comma-separated." };
        Option<string> skuFile = new("--sku-file") { Description = "Text file with one product code per line (# starts a comment)." };
        Option<string[]> exclude = new("--exclude-category") { Description = "Leave out products of this category and its sub-categories. Repeatable." };
        Option<string> languages = new("--languages") { Description = "Target languages, e.g. de-DE,fr-FR, or all. Default: all non-default catalog languages." };
        Option<string> fields = new("--fields") { Description = "Field groups: name,description,properties or all. Default: all." };
        Option<string> status = new("--status") { Description = "missing: only rows with an empty target in at least one selected language. Default: all.", DefaultValueFactory = _ => "all" };
        status.AcceptOnlyFromAmong("all", "missing");
        Option<bool> split = new("--split-by-language") { Description = "One workbook per target language instead of one wide workbook." };
        Option<string> format = new("--format") { Description = "xlsx (default) or csv.", DefaultValueFactory = _ => "xlsx" };
        format.AcceptOnlyFromAmong("xlsx", "csv");
        Option<string> output = new("--output", "-o") { Description = "Output file or folder. Default: <catalog>_<yyyyMMdd-HHmm>.<format> in the current folder." };
        Option<bool> force = new("--force") { Description = "Overwrite existing output files." };
        Option<bool> verbose = new("--verbose") { Description = "Write a detailed log (requests, retries, selection) next to the output, as <output>.log." };

        Command cmd = new("export", "Export product names, descriptions and multilanguage properties to a workbook for translators.")
        {
            catalog, category, subcategories, variations, sku, skuFile, exclude, languages, fields, status, split, format, output, force, verbose, url,
        };

        cmd.SetAction((p, ct) => Commands.Guard(env, async () =>
        {
            Stopwatch watch = Stopwatch.StartNew();
            string[] categories = p.GetValue(category) ?? [];
            string[] excluded = p.GetValue(exclude) ?? [];
            List<string> skus = SplitList(p.GetValue(sku));
            if (p.GetValue(skuFile) is { Length: > 0 } skuPath)
            {
                skus.AddRange(ReadSkuFile(Path.Combine(env.WorkingDirectory, skuPath)));
            }

            if (p.GetValue(subcategories) && categories.Length == 0)
            {
                throw new CliException("--include-subcategories needs --category.");
            }

            FieldGroups groups = FieldGroupsParser.Parse(p.GetValue(fields));
            bool csv = p.GetValue(format) == "csv";

            using RunLog log = RunLog.Create(p.GetValue(verbose), env.Now);
            log.Write($"vc-translate {env.ToolVersion} export {DescribeSelection(p.Tokens.Select(t => t.Value))}");
            using VcApiClient client = Commands.Connect(env, p.GetValue(url), log.Sink);
            UserAccess access = await PermissionProbe.GetAccessAsync(client, ct).ConfigureAwait(false);
            log.Write($"user {access.Describe()} at {client.Connection.BaseUrl}");
            if (!access.CanRead)
            {
                throw new CliException($"{access.UserName} lacks the {UserAccess.CatalogRead} permission needed for export.");
            }

            CatalogReader catalogs = new(client);
            CatalogInfo info = await catalogs.ResolveCatalogAsync(p.GetValue(catalog)!, ct).ConfigureAwait(false);
            IReadOnlyList<string> targetLanguages = ExportRowBuilder.ResolveLanguages(p.GetValue(languages), info.Languages);
            CategoryTree tree = await catalogs.GetCategoriesAsync(info.Id, ct).ConfigureAwait(false);
            List<CategoryNode> selectedCategories = categories.Select(tree.Resolve).ToList();

            ProductSelection selection = new()
            {
                CatalogId = info.Id,
                CategoryIds = selectedCategories.Select(c => c.Id).ToList(),
                IncludeSubcategories = p.GetValue(subcategories),
                IncludeVariations = p.GetValue(variations),
                Skus = skus,
                ExcludeCategoryIds = excluded.Select(e => tree.Resolve(e).Id).ToList(),
            };
            ProgressReporter? progress = null;
            ProductReader reader = new(client)
            {
                Progress = (done, total) =>
                {
                    ProgressReporter reporter = LazyInitializer.EnsureInitialized(ref progress, () => new ProgressReporter(env.Error, env.ErrorIsTerminal, "Reading", "products", total, env.Now));
                    reporter.Report(done);
                },
            };
            SelectionResult selected;
            try
            {
                selected = await reader.SelectAsync(selection, info.Languages, tree, ct).ConfigureAwait(false);
            }
            finally
            {
                progress?.Complete();
            }

            log.Write($"selected {selected.Products.Count} products, {selected.ExcludedCount} excluded");
            foreach (string warning in selected.Warnings)
            {
                log.Write("warning: " + warning);
                await env.Error.WriteLineAsync("warning: " + warning).ConfigureAwait(false);
            }

            int variationCount = selected.Products.Count(x => x.IsVariation);
            await env.Out.WriteLineAsync(
                $"Selected {Plural(selected.Products.Count, "product")}" +
                (variationCount > 0 ? $" ({Plural(variationCount, "variation")})" : string.Empty) +
                (selected.ExcludedCount > 0 ? $"; {selected.ExcludedCount} left out by --exclude-category" : string.Empty) +
                $" from {info.Name}.").ConfigureAwait(false);

            List<ExportProduct> products = selected.Products.Select(x => new ExportProduct(x.Content, x.Name, x.CategoryPath)).ToList();
            DateTimeOffset now = env.Now();
            string basePath = OutputPath(env, p.GetValue(output), info, selectedCategories, now, csv ? ".csv" : ".xlsx");
            List<(string Path, IReadOnlyList<string> Languages)> files = p.GetValue(split)
                ? targetLanguages.Select(l => (InsertSuffix(basePath, "_" + l), (IReadOnlyList<string>)[l])).ToList()
                : [(basePath, targetLanguages)];

            if (!p.GetValue(force) && files.FirstOrDefault(f => File.Exists(f.Path)) is { Path: not null } existing)
            {
                throw new CliException($"{existing.Path} already exists. Use --force to overwrite it or --output to choose another name.");
            }

            log.Open(Path.ChangeExtension(basePath, ".log"));

            foreach ((string path, IReadOnlyList<string> langs) in files)
            {
                IReadOnlyList<ExportRow> rows = ExportRowBuilder.Build(products, info.Languages, new ExportOptions
                {
                    Languages = langs,
                    Fields = groups,
                    OnlyMissing = p.GetValue(status) == "missing",
                });

                // write to memory first so a failure (e.g. a cell over 32,767 characters) leaves no half-written file
                using MemoryStream buffer = new();
                if (csv)
                {
                    CsvExportWriter.Write(buffer, rows, langs);
                }
                else
                {
                    XlsxExportWriter.Write(buffer, rows, langs, new ExportInfo
                    {
                        PlatformUrl = client.Connection.BaseUrl,
                        CatalogId = info.Id,
                        CatalogName = info.Name,
                        SourceLanguage = info.Languages.Default,
                        TargetLanguages = langs,
                        Selection = DescribeSelection(p.Tokens.Select(t => t.Value)),
                        ExportedAt = now,
                        ExportedBy = access.UserName,
                        ToolVersion = env.ToolVersion,
                        RowCount = rows.Count,
                        ProductCount = rows.Select(r => r.ProductId).Distinct(StringComparer.OrdinalIgnoreCase).Count(),
                    });
                }

                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                await File.WriteAllBytesAsync(path, buffer.ToArray(), ct).ConfigureAwait(false);
                log.Write($"wrote {rows.Count} rows ({string.Join(", ", langs)}) to {path}");
                await env.Out.WriteLineAsync($"Wrote {Plural(rows.Count, "row")} ({string.Join(", ", langs)}) to {path}").ConfigureAwait(false);
            }

            if (log.FilePath is { } logPath)
            {
                await env.Out.WriteLineAsync($"Log: {logPath}").ConfigureAwait(false);
            }

            await env.Out.WriteLineAsync($"Done in {watch.Elapsed.TotalSeconds:0.0} s.").ConfigureAwait(false);
            return Commands.Success;
        }));
        return cmd;
    }

    internal static string OutputPath(CliEnvironment env, string? output, CatalogInfo catalog, IReadOnlyList<CategoryNode> categories, DateTimeOffset now, string extension)
    {
        string name = Slug(catalog.Name)
            + (categories.Count == 1 ? "_" + Slug(categories[0].Code ?? categories[0].Id) : string.Empty)
            + "_" + now.UtcDateTime.ToString("yyyyMMdd-HHmm", System.Globalization.CultureInfo.InvariantCulture)
            + extension;
        if (string.IsNullOrWhiteSpace(output))
        {
            return Path.Combine(env.WorkingDirectory, name);
        }

        string full = Path.GetFullPath(Path.Combine(env.WorkingDirectory, output));
        if (Path.GetExtension(full).Equals(extension, StringComparison.OrdinalIgnoreCase))
        {
            return full;
        }

        return Path.HasExtension(full) && !Directory.Exists(full)
            ? throw new CliException($"--output {output}: the extension doesn't match --format {extension.TrimStart('.')}.")
            : Path.Combine(full, name);
    }

    internal static string InsertSuffix(string path, string suffix) =>
        Path.Combine(Path.GetDirectoryName(path)!, Path.GetFileNameWithoutExtension(path) + suffix + Path.GetExtension(path));

    internal static string Slug(string text)
    {
        string slug = NonSlugChars().Replace(text.Normalize(NormalizationForm.FormC), "-").Trim('-');
        return slug.Length == 0 ? "catalog" : slug;
    }

    internal static List<string> SplitList(IEnumerable<string>? values) =>
        (values ?? []).SelectMany(v => v.Split([',', ';'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)).ToList();

    internal static IEnumerable<string> ReadSkuFile(string path)
    {
        if (!File.Exists(path))
        {
            throw new CliException($"SKU file {path} doesn't exist.");
        }

        return SplitList(File.ReadAllLines(path)
            .Select(l => l.Split('#', 2)[0].Trim())
            .Where(l => l.Length > 0));
    }

    /// <summary>The selection options as typed, without connection and output options (Export Info sheet).</summary>
    internal static string DescribeSelection(IEnumerable<string> tokens)
    {
        HashSet<string> skipWithValue = ["--url", "--output", "-o"];
        HashSet<string> skipFlag = ["--force", "--verbose"];
        List<string> kept = [];
        bool skipNext = false;
        foreach (string t in tokens.SkipWhile(t => t == "export"))
        {
            if (skipNext)
            {
                skipNext = false;
                continue;
            }

            if (skipWithValue.Contains(t))
            {
                skipNext = true;
                continue;
            }

            if (!skipFlag.Contains(t))
            {
                kept.Add(t.Contains(' ', StringComparison.Ordinal) ? $"\"{t}\"" : t);
            }
        }

        return string.Join(' ', kept);
    }

    private static string Plural(int n, string word) => n == 1 ? $"1 {word}" : $"{n} {word}s";

    [GeneratedRegex("[^A-Za-z0-9-]+")]
    private static partial Regex NonSlugChars();
}
