using System.CommandLine;
using System.Diagnostics;

using VirtoCommerce.CatalogTranslation.Client;
using VirtoCommerce.CatalogTranslation.Core;
using VirtoCommerce.CatalogTranslation.Files;

namespace VirtoCommerce.CatalogTranslation.Cli;

/// <summary>
/// <c>vc-translate import</c>: read → pre-flight → per batch of products: fresh read, merge (BR-1…BR-9), save →
/// results workbook. Exit codes: 0 all rows applied, unchanged or skipped; 2 some rows rejected (Error or Stale);
/// 1 fatal, nothing written.
/// </summary>
public static class ImportCommand
{
    public const int Rejected = 2;
    public const int MaxFileAgeDays = 30;

    public static Command Create(CliEnvironment env, Func<Option<string>> urlOption)
    {
        ArgumentNullException.ThrowIfNull(env);
        ArgumentNullException.ThrowIfNull(urlOption);

        Argument<string> file = new("file") { Description = "The translated .xlsx (or .csv) file." };
        Option<bool> dryRun = new("--dry-run") { Description = "Write only <file>.results.xlsx showing what would happen; change nothing." };
        Option<bool> acceptStale = new("--accept-stale") { Description = "Apply rows whose source text changed after export (BR-3). Each override is logged." };
        Option<string> catalog = new("--catalog") { Description = "Catalog id or name. Required for CSV; for XLSX it must match the file's Export Info." };
        Option<int> batchSize = new("--batch-size") { Description = "Products read and saved per batch.", DefaultValueFactory = _ => 20 };
        Option<string> url = urlOption();

        Command cmd = new("import", "Import a translated workbook: merge into the catalog and write <file>.results.xlsx.")
        {
            file, dryRun, acceptStale, catalog, batchSize, url,
        };

        cmd.SetAction((p, ct) => Commands.Guard(env, async () =>
        {
            Stopwatch watch = Stopwatch.StartNew();
            bool dry = p.GetValue(dryRun);
            int batch = p.GetValue(batchSize);
            if (batch is < 1 or > 200)
            {
                throw new CliException("--batch-size must be between 1 and 200.");
            }

            string path = Path.GetFullPath(Path.Combine(env.WorkingDirectory, p.GetValue(file)!));
            ImportFile import = ImportFileReader.Read(path);
            List<string> warnings = [];
            if (import.Info.TryGetValue("Format Version", out string? version) && version != ExportInfo.CurrentFormatVersion)
            {
                throw new CliException($"{Path.GetFileName(path)} has format version {version}; this tool reads version {ExportInfo.CurrentFormatVersion}. Update vc-translate.");
            }

            // pre-flight: nothing is written before these pass (AC9)
            using VcApiClient client = Commands.Connect(env, p.GetValue(url));
            UserAccess access = await PermissionProbe.GetAccessAsync(client, ct).ConfigureAwait(false);
            if (!dry && !access.CanUpdate)
            {
                throw new CliException($"{access.UserName} lacks the {UserAccess.CatalogUpdate} permission; nothing was written. Use --dry-run to check the file without it.");
            }

            if (!access.CanRead)
            {
                throw new CliException($"{access.UserName} lacks the {UserAccess.CatalogRead} permission.");
            }

            CatalogInfo info = await ResolveCatalogAsync(client, import, p.GetValue(catalog), ct).ConfigureAwait(false);
            if (import.PlatformUrl is { } exportedFrom && VcConnection.NormalizeUrl(exportedFrom) != client.Connection.BaseUrl)
            {
                warnings.Add($"The file was exported from {exportedFrom}, not {client.Connection.BaseUrl}.");
            }

            if (import.ExportedAt is { } exportedAt && (env.Now() - exportedAt).TotalDays > MaxFileAgeDays)
            {
                warnings.Add($"The file was exported {(int)(env.Now() - exportedAt).TotalDays} days ago; texts may have changed since (stale rows are rejected).");
            }

            if (import.IsCsv)
            {
                warnings.Add("CSV has no Export Info; the catalog comes from --catalog.");
            }

            foreach (string w in warnings)
            {
                await env.Error.WriteLineAsync("warning: " + w).ConfigureAwait(false);
            }

            await env.Out.WriteLineAsync($"{(dry ? "Dry run" : "Importing")} {import.Rows.Count} rows ({string.Join(", ", import.Languages)}) into {info.Name} ({info.Id}).").ConfigureAwait(false);

            MergeOptions options = new() { AcceptStale = p.GetValue(acceptStale) };
            ProductImporter importer = new(client, info.Id, info.Languages);
            List<RowDecision> decisions = [];
            int saved = 0;
            int failed = 0;
            int toSave = 0;

            // rows of one product stay in one batch; each batch is read right before it is merged and saved
            List<IGrouping<string, ImportRow>> products = import.Rows.Select(r => r.Row).GroupBy(r => r.ProductCode.Trim(), StringComparer.OrdinalIgnoreCase).ToList();
            foreach (IGrouping<string, ImportRow>[] chunk in products.Chunk(batch))
            {
                ImportBatch loaded = await importer.LoadAsync(chunk.SelectMany(g => g.Select(r => r.ProductCode)), ct).ConfigureAwait(false);
                IReadOnlyList<RowDecision> planned = MergeEngine.Plan(chunk.SelectMany(g => g), r => loaded.Find(r.ProductCode), info.Languages, options);
                IReadOnlyList<ProductPatch> patches = ProductImporter.BuildPatches(loaded, planned);
                toSave += patches.Count;
                if (dry || patches.Count == 0)
                {
                    decisions.AddRange(planned);
                    continue;
                }

                IReadOnlyList<PatchResult> results = await importer.WriteAsync(patches, batch, ct).ConfigureAwait(false);
                saved += results.Count(x => x.Success);
                failed += results.Count(x => !x.Success);
                Dictionary<string, string> errors = results.Where(x => !x.Success).ToDictionary(x => x.ProductCode, x => x.Error!, StringComparer.Ordinal);
                decisions.AddRange(planned.Select(d => d.Product is not null && errors.TryGetValue(d.Product.Code, out string? error) ? Fail(d, error) : d));
            }

            decisions.Sort((a, b) => a.Row.RowNumber.CompareTo(b.Row.RowNumber));
            foreach (RowDecision d in decisions)
            {
                foreach (LanguageDecision l in d.Languages.Where(l => l.StaleOverridden))
                {
                    await env.Error.WriteLineAsync($"note: row {d.Row.RowNumber} {d.Row.ProductCode} {d.Row.Field} {l.Language}: source changed after export; {Files.ResultsWorkbookWriter.Label(l.Action).ToLowerInvariant()} because of --accept-stale.").ConfigureAwait(false);
                }
            }

            string resultsPath = ResultsWorkbookWriter.ResultsPath(path);
            using (MemoryStream buffer = new())
            {
                ResultsWorkbookWriter.Write(buffer, import, decisions, new ImportRunInfo
                {
                    DryRun = dry,
                    CatalogId = info.Id,
                    PlatformUrl = client.Connection.BaseUrl,
                    StartedAt = env.Now(),
                    ImportedBy = access.UserName,
                    AcceptStale = options.AcceptStale,
                    ProductsSaved = saved,
                    ProductsFailed = failed,
                    Warnings = warnings,
                });
                await File.WriteAllBytesAsync(resultsPath, buffer.ToArray(), ct).ConfigureAwait(false);
            }

            foreach (string language in import.Languages)
            {
                string counts = string.Join(", ", Enum.GetValues<RowAction>()
                    .Select(a => (Action: a, Count: ResultsWorkbookWriter.Count(decisions, language, a)))
                    .Where(x => x.Count > 0)
                    .Select(x => $"{x.Count} {ResultsWorkbookWriter.Label(x.Action)}"));
                await env.Out.WriteLineAsync($"  {language}: {(counts.Length == 0 ? "no rows" : counts)}").ConfigureAwait(false);
            }

            await env.Out.WriteLineAsync(dry
                ? $"Dry run: {toSave} product(s) would be saved; nothing was written."
                : $"Saved {saved} product(s)" + (failed > 0 ? $"; {failed} failed" : string.Empty) + ".").ConfigureAwait(false);
            await env.Out.WriteLineAsync($"Results: {resultsPath} ({watch.Elapsed.TotalSeconds:0.0} s)").ConfigureAwait(false);

            bool rejected = decisions.Any(d => d.Languages.Any(l => l.Action is RowAction.Error or RowAction.Stale));
            return rejected ? Rejected : Commands.Success;
        }));
        return cmd;
    }

    private static async Task<CatalogInfo> ResolveCatalogAsync(VcApiClient client, ImportFile import, string? option, CancellationToken ct)
    {
        CatalogReader reader = new(client);
        if (string.IsNullOrWhiteSpace(option))
        {
            return import.CatalogId is { } fromFile
                ? await reader.ResolveCatalogAsync(fromFile, ct).ConfigureAwait(false)
                : throw new CliException("The file has no Export Info with the catalog id; pass --catalog.");
        }

        CatalogInfo chosen = await reader.ResolveCatalogAsync(option, ct).ConfigureAwait(false);
        return import.CatalogId is { } id && !string.Equals(id, chosen.Id, StringComparison.OrdinalIgnoreCase)
            ? throw new CliException($"The file was exported from catalog {id}, not {chosen.Id}; nothing was written.")
            : chosen;
    }

    /// <summary>The product's save failed: every write of its rows becomes an Error.</summary>
    private static RowDecision Fail(RowDecision decision, string error) => decision with
    {
        Languages = decision.Languages.Select(l => l.IsWrite ? l with { Action = RowAction.Error, Message = error, NewValue = null } : l).ToList(),
    };
}
