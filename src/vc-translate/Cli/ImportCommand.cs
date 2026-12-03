using System.CommandLine;
using System.Diagnostics;

using VirtoCommerce.CatalogTranslation.Client;
using VirtoCommerce.CatalogTranslation.Core;
using VirtoCommerce.CatalogTranslation.Files;

namespace VirtoCommerce.CatalogTranslation.Cli;

/// <summary>
/// <c>vc-translate import</c>: read → pre-flight → per batch of products: fresh read, merge (BR-1…BR-9), save,
/// checkpoint → results workbook. Exit codes: 0 all rows applied, unchanged or skipped; 2 some rows rejected
/// (Error or Stale); 1 fatal (an interrupted import keeps its checkpoint for <c>--resume</c>).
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
        Option<bool> resume = new("--resume") { Description = "Continue an interrupted import from <file>.checkpoint.json; finished products are not read or saved again." };
        Option<bool> verbose = new("--verbose") { Description = "Write a detailed log (requests, retries, batches, every decision) to <file>.log." };
        Option<string> url = urlOption();

        Command cmd = new("import", "Import a translated workbook: merge into the catalog and write <file>.results.xlsx.")
        {
            file, dryRun, acceptStale, catalog, batchSize, resume, verbose, url,
        };

        cmd.SetAction((p, ct) => Commands.Guard(env, async () =>
        {
            Stopwatch watch = Stopwatch.StartNew();
            bool dry = p.GetValue(dryRun);
            bool resuming = p.GetValue(resume);
            int batch = p.GetValue(batchSize);
            if (batch is < 1 or > 200)
            {
                throw new CliException("--batch-size must be between 1 and 200.");
            }

            if (dry && resuming)
            {
                throw new CliException("--resume can't be combined with --dry-run.");
            }

            string path = Path.GetFullPath(Path.Combine(env.WorkingDirectory, p.GetValue(file)!));
            ImportFile import = ImportFileReader.Read(path);
            List<string> warnings = [];
            if (import.Info.TryGetValue("Format Version", out string? version) && version != ExportInfo.CurrentFormatVersion)
            {
                throw new CliException($"{Path.GetFileName(path)} has format version {version}; this tool reads version {ExportInfo.CurrentFormatVersion}. Update vc-translate.");
            }

            string checkpointPath = ImportCheckpoint.PathFor(path);
            string fileHash = ImportCheckpoint.Hash(path);
            ImportCheckpoint? previous = dry ? null : LoadCheckpoint(checkpointPath, resuming, fileHash, path);

            using RunLog log = RunLog.Create(p.GetValue(verbose), env.Now);
            log.Open(Path.Combine(Path.GetDirectoryName(path)!, Path.GetFileNameWithoutExtension(path) + ".log"));
            log.Write($"vc-translate {env.ToolVersion} import {Path.GetFileName(path)}: {import.Rows.Count} rows, languages {string.Join(", ", import.Languages)}, sha256 {fileHash}, dry run {dry}, accept stale {p.GetValue(acceptStale)}, batch size {batch}, resume {resuming}");

            // pre-flight: nothing is written before these pass (AC9)
            using VcApiClient client = Commands.Connect(env, p.GetValue(url), log.Sink);
            UserAccess access = await PermissionProbe.GetAccessAsync(client, ct).ConfigureAwait(false);
            log.Write($"user {access.Describe()} at {client.Connection.BaseUrl}");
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

            MergeOptions options = new() { AcceptStale = p.GetValue(acceptStale) };
            if (previous is not null)
            {
                if (!string.Equals(previous.CatalogId, info.Id, StringComparison.OrdinalIgnoreCase)
                    || !Uri.TryCreate(previous.PlatformUrl, UriKind.Absolute, out Uri? previousUrl)
                    || VcConnection.NormalizeUrl(previousUrl) != client.Connection.BaseUrl)
                {
                    throw new CliException($"{checkpointPath} is for catalog {previous.CatalogId} at {previous.PlatformUrl}, not {info.Id} at {client.Connection.BaseUrl}. Use the same --url and --catalog, or delete the checkpoint to start over.");
                }

                if (previous.AcceptStale != options.AcceptStale)
                {
                    warnings.Add($"The interrupted run used --accept-stale {(previous.AcceptStale ? "on" : "off")}; this run uses it {(options.AcceptStale ? "on" : "off")} for the remaining products.");
                }
            }

            foreach (string w in warnings)
            {
                log.Write("warning: " + w);
                await env.Error.WriteLineAsync("warning: " + w).ConfigureAwait(false);
            }

            // rows of one product stay in one batch; each batch is read right before it is merged and saved
            List<IGrouping<string, ImportRow>> products = import.Rows.Select(r => r.Row).GroupBy(r => r.ProductCode.Trim(), StringComparer.OrdinalIgnoreCase).ToList();
            HashSet<string> finished = new(previous?.Products.Select(x => x.Code) ?? [], StringComparer.OrdinalIgnoreCase);
            List<IGrouping<string, ImportRow>> remaining = products.Where(g => !finished.Contains(g.Key)).ToList();
            int resumed = products.Count - remaining.Count;

            await env.Out.WriteLineAsync($"{(dry ? "Dry run" : "Importing")} {import.Rows.Count} rows ({string.Join(", ", import.Languages)}) into {info.Name} ({info.Id}).").ConfigureAwait(false);
            if (previous is not null)
            {
                await env.Out.WriteLineAsync($"Resuming: {resumed} of {products.Count} products were finished by the interrupted run ({previous.UpdatedAt.UtcDateTime:yyyy-MM-dd HH:mm} UTC).").ConfigureAwait(false);
            }

            List<RowDecision> decisions = previous is null ? [] : [.. previous.RestoreDecisions(import.Rows.ToDictionary(r => r.Row.RowNumber, r => r.Row))];
            int saved = previous?.Products.Count(x => x.Status == CheckpointProduct.Saved) ?? 0;
            int failed = previous?.Products.Count(x => x.Status == CheckpointProduct.Failed) ?? 0;
            int toSave = 0;
            ImportCheckpoint checkpoint = previous ?? new ImportCheckpoint(
                ImportCheckpoint.CurrentVersion, Path.GetFileName(path), fileHash, info.Id, client.Connection.BaseUrl.AbsoluteUri, options.AcceptStale, env.Now(), env.Now(), []);
            bool checkpointWritten = previous is not null;

            ProductImporter importer = new(client, info.Id, info.Languages);
            ProgressReporter progress = new(env.Error, env.ErrorIsTerminal, dry ? "Checking " : "Importing", "products", products.Count, env.Now, resumed);
            int done = resumed;
            int batchNumber = 0;
            int batchCount = (remaining.Count + batch - 1) / batch;
            try
            {
                foreach (IGrouping<string, ImportRow>[] chunk in remaining.Chunk(batch))
                {
                    batchNumber++;
                    ImportBatch loaded = await importer.LoadAsync(chunk.SelectMany(g => g.Select(r => r.ProductCode)), ct).ConfigureAwait(false);
                    IReadOnlyList<RowDecision> planned = MergeEngine.Plan(chunk.SelectMany(g => g), r => loaded.Find(r.ProductCode), info.Languages, options);
                    IReadOnlyList<ProductPatch> patches = ProductImporter.BuildPatches(loaded, planned);
                    toSave += patches.Count;

                    IReadOnlyList<PatchResult> results = dry || patches.Count == 0 ? [] : await importer.WriteAsync(patches, batch, ct).ConfigureAwait(false);
                    Dictionary<string, PatchResult> byCode = results.ToDictionary(x => x.ProductCode, StringComparer.Ordinal);
                    saved += results.Count(x => x.Success);
                    failed += results.Count(x => !x.Success);
                    List<RowDecision> outcome = planned
                        .Select(d => d.Product is not null && byCode.TryGetValue(d.Product.Code, out PatchResult? r) && !r.Success ? Fail(d, r.Error!) : d)
                        .ToList();
                    decisions.AddRange(outcome);

                    log.Write($"batch {batchNumber}/{batchCount}: {chunk.Length} products, {patches.Count} to save" + (dry ? " (dry run)" : $", {results.Count(x => x.Success)} saved, {results.Count(x => !x.Success)} failed"));
                    foreach (PatchResult r in results.Where(x => !x.Success))
                    {
                        log.Write($"  save failed: {r.ProductCode}: {r.Error}");
                    }

                    foreach (RowDecision d in outcome)
                    {
                        foreach (LanguageDecision l in d.Languages)
                        {
                            log.Write($"  row {d.Row.RowNumber} {d.Row.ProductCode} {d.Row.Field} {l.Language}: {ResultsWorkbookWriter.Label(l.Action)}{(l.StaleOverridden ? " (stale, accepted)" : string.Empty)}{(l.Message is { Length: > 0 } m ? " - " + m : string.Empty)}");
                        }
                    }

                    if (!dry)
                    {
                        checkpoint = checkpoint with
                        {
                            UpdatedAt = env.Now(),
                            Products = [.. checkpoint.Products, .. chunk.Select(g => Finished(g, outcome, byCode))],
                        };
                        checkpoint.Save(checkpointPath);
                        checkpointWritten = true;
                    }

                    done += chunk.Length;
                    progress.Report(done);
                }
            }
            catch (Exception ex) when (checkpointWritten && ex is VcApiException or OperationCanceledException or IOException)
            {
                progress.Complete();
                log.Write($"stopped after {done} of {products.Count} products: {ex.Message}");
                await env.Error.WriteLineAsync($"note: {done} of {products.Count} products are finished and recorded in {checkpointPath}. Run the same command with --resume to continue.").ConfigureAwait(false);
                throw;
            }

            progress.Complete();
            decisions.Sort((a, b) => a.Row.RowNumber.CompareTo(b.Row.RowNumber));
            foreach (RowDecision d in decisions)
            {
                foreach (LanguageDecision l in d.Languages.Where(l => l.StaleOverridden))
                {
                    string note = $"row {d.Row.RowNumber} {d.Row.ProductCode} {d.Row.Field} {l.Language}: source changed after export; {ResultsWorkbookWriter.Label(l.Action).ToLowerInvariant()} because of --accept-stale.";
                    log.Write("accept-stale override: " + note);
                    await env.Error.WriteLineAsync("note: " + note).ConfigureAwait(false);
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
                    StartedAt = previous?.StartedAt ?? env.Now(),
                    ImportedBy = access.UserName,
                    AcceptStale = options.AcceptStale,
                    ProductsSaved = saved,
                    ProductsFailed = failed,
                    ResumedProducts = resumed,
                    Warnings = warnings,
                });
                await File.WriteAllBytesAsync(resultsPath, buffer.ToArray(), ct).ConfigureAwait(false);
            }

            if (!dry && File.Exists(checkpointPath))
            {
                File.Delete(checkpointPath);
            }

            foreach (string language in import.Languages)
            {
                string counts = string.Join(", ", Enum.GetValues<RowAction>()
                    .Select(a => (Action: a, Count: ResultsWorkbookWriter.Count(decisions, language, a)))
                    .Where(x => x.Count > 0)
                    .Select(x => $"{x.Count} {ResultsWorkbookWriter.Label(x.Action)}"));
                await env.Out.WriteLineAsync($"  {language}: {(counts.Length == 0 ? "no rows" : counts)}").ConfigureAwait(false);
            }

            string summary = dry
                ? $"Dry run: {toSave} product(s) would be saved; nothing was written."
                : $"Saved {saved} product(s)" + (failed > 0 ? $"; {failed} failed" : string.Empty) + ".";
            log.Write(summary + " Results: " + resultsPath);
            await env.Out.WriteLineAsync(summary).ConfigureAwait(false);
            await env.Out.WriteLineAsync($"Results: {resultsPath} ({watch.Elapsed.TotalSeconds:0.0} s)").ConfigureAwait(false);
            if (log.FilePath is { } logPath)
            {
                await env.Out.WriteLineAsync($"Log: {logPath}").ConfigureAwait(false);
            }

            bool rejected = decisions.Any(d => d.Languages.Any(l => l.Action is RowAction.Error or RowAction.Stale));
            return rejected ? Rejected : Commands.Success;
        }));
        return cmd;
    }

    private static ImportCheckpoint? LoadCheckpoint(string checkpointPath, bool resuming, string fileHash, string path)
    {
        if (!resuming)
        {
            return File.Exists(checkpointPath)
                ? throw new CliException($"{checkpointPath} is left from an interrupted import of this file. Run the same command with --resume to continue, or delete the checkpoint to start over.")
                : null;
        }

        ImportCheckpoint checkpoint = ImportCheckpoint.Load(checkpointPath)
            ?? throw new CliException($"There is no checkpoint for {Path.GetFileName(path)} ({checkpointPath}); nothing to resume. Run without --resume.");
        return string.Equals(checkpoint.FileSha256, fileHash, StringComparison.OrdinalIgnoreCase)
            ? checkpoint
            : throw new CliException($"{Path.GetFileName(path)} changed after the interrupted import, so {checkpointPath} no longer matches it. Delete the checkpoint to import the file from the start (rows already saved come out Unchanged).");
    }

    private static CheckpointProduct Finished(IGrouping<string, ImportRow> group, List<RowDecision> outcome, Dictionary<string, PatchResult> results)
    {
        HashSet<int> rows = group.Select(r => r.RowNumber).ToHashSet();
        List<RowDecision> mine = outcome.Where(d => rows.Contains(d.Row.RowNumber)).ToList();
        string status = mine.Select(d => d.Product?.Code).FirstOrDefault(c => c is not null) is { } code && results.TryGetValue(code, out PatchResult? r)
            ? (r.Success ? CheckpointProduct.Saved : CheckpointProduct.Failed)
            : CheckpointProduct.None;
        return new CheckpointProduct(group.Key, status, mine.Select(ImportCheckpoint.ToRow).ToList());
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
