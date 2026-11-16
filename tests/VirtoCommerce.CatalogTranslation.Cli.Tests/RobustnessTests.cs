using VirtoCommerce.CatalogTranslation.Core;

namespace VirtoCommerce.CatalogTranslation.Cli.Tests;

public class ProgressReporterTests
{
    private static readonly DateTimeOffset Start = new(2026, 11, 9, 12, 0, 0, TimeSpan.Zero);

    [Theory]
    [InlineData(0, 1000, 0, "Importing [--------------------]   0% 0/1000 products")]
    [InlineData(400, 1000, 60, "Importing [########------------]  40% 400/1000 products, 1m 30s left")]
    [InlineData(999, 1000, 999, "Importing [####################]  99% 999/1000 products, 1s left")]
    [InlineData(1000, 1000, 100, "Importing [####################] 100% 1000/1000 products")]
    [InlineData(10, 1000, 0, "Importing [--------------------]   1% 10/1000 products")]
    public void Format_shows_bar_count_and_time_left(int done, int total, int seconds, string expected)
    {
        Assert.Equal(expected, ProgressReporter.Format("Importing", "products", done, total, TimeSpan.FromSeconds(seconds)));
    }

    [Fact]
    public void Time_left_counts_only_this_runs_speed_when_resuming()
    {
        // 500 were done before; 100 more took 60 s, so the last 400 take 4 minutes
        Assert.EndsWith("4m 00s left", ProgressReporter.Format("Importing", "products", 600, 1000, TimeSpan.FromSeconds(60), startDone: 500), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(0.2, "1s")]
    [InlineData(59, "59s")]
    [InlineData(61, "1m 01s")]
    [InlineData(3 * 3600 + 125, "3h 02m")]
    public void Duration(double seconds, string expected) => Assert.Equal(expected, ProgressReporter.Duration(TimeSpan.FromSeconds(seconds)));

    [Fact]
    public void Terminal_redraws_one_line_and_clears_it()
    {
        StringWriter w = new();
        ProgressReporter p = new(w, interactive: true, "Reading", "products", 4, () => Start);

        p.Report(2);
        p.Report(4);
        p.Complete();

        string text = w.ToString();
        Assert.DoesNotContain('\n', text);
        Assert.StartsWith("\rReading [##########----------]  50% 2/4 products", text, StringComparison.Ordinal);
        Assert.EndsWith("\r", text, StringComparison.Ordinal);
    }

    [Fact]
    public void Redirected_output_gets_a_line_per_10_percent()
    {
        StringWriter w = new();
        ProgressReporter p = new(w, interactive: false, "Importing", "products", 200, () => Start);

        for (int done = 20; done <= 200; done += 20)
        {
            p.Report(done);
        }

        string[] lines = w.ToString().Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal(9, lines.Length);
        Assert.Contains("10% 20/200", lines[0], StringComparison.Ordinal);
        Assert.Contains("90% 180/200", lines[^1], StringComparison.Ordinal);
    }

    [Fact]
    public void Short_redirected_runs_stay_quiet()
    {
        StringWriter w = new();
        ProgressReporter p = new(w, interactive: false, "Importing", "products", ProgressReporter.MinLinesTotal - 1, () => Start);

        p.Report(50);
        p.Complete();

        Assert.Empty(w.ToString());
    }
}

public sealed class RunLogTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "vc-translate-log-" + Guid.NewGuid().ToString("N"));

    public RunLogTests() => Directory.CreateDirectory(_dir);

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    [Fact]
    public void Lines_before_open_are_kept_and_the_file_is_appended()
    {
        string path = Path.Combine(_dir, "run.log");
        File.WriteAllText(path, "earlier run\n");
        using (RunLog log = RunLog.Create(true, () => new DateTimeOffset(2026, 11, 9, 12, 0, 0, TimeSpan.Zero)))
        {
            log.Write("first");
            log.Open(path);
            log.Write("second\nline");
            Assert.Equal(path, log.FilePath);
        }

        Assert.Equal(
            ["earlier run", "2026-11-09T12:00:00.000Z first", "2026-11-09T12:00:00.000Z second | line"],
            File.ReadAllLines(path));
    }

    [Fact]
    public void Disabled_log_writes_nothing()
    {
        string path = Path.Combine(_dir, "off.log");
        using RunLog log = RunLog.Create(false, () => DateTimeOffset.UtcNow);

        log.Write("x");
        log.Open(path);

        Assert.Null(log.Sink);
        Assert.Null(log.FilePath);
        Assert.False(File.Exists(path));
    }
}

public sealed class ImportCheckpointTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "vc-translate-cp-" + Guid.NewGuid().ToString("N"));

    public ImportCheckpointTests() => Directory.CreateDirectory(_dir);

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    private static ImportCheckpoint Sample() => new(
        ImportCheckpoint.CurrentVersion, "t.xlsx", "ABC", "cat", "https://admin.example.com/", AcceptStale: true,
        new DateTimeOffset(2026, 11, 9, 12, 0, 0, TimeSpan.Zero), new DateTimeOffset(2026, 11, 9, 12, 5, 0, TimeSpan.Zero),
        [new CheckpointProduct("SKU-1", CheckpointProduct.Saved, [new CheckpointRow(2, [new CheckpointLanguage("de-DE", RowAction.Stale, "changed", false), new CheckpointLanguage("fr-FR", RowAction.Apply, null, true)])])]);

    [Fact]
    public void Path_sits_next_to_the_file() =>
        Assert.Equal(Path.Combine(_dir, "t.checkpoint.json"), ImportCheckpoint.PathFor(Path.Combine(_dir, "t.xlsx")));

    [Fact]
    public void Save_and_load_round_trip_and_restore_decisions()
    {
        string path = Path.Combine(_dir, "t.checkpoint.json");
        Sample().Save(path);

        Assert.Contains("\"action\": \"Stale\"", File.ReadAllText(path), StringComparison.Ordinal);
        Assert.False(File.Exists(path + ".tmp"));
        ImportCheckpoint loaded = ImportCheckpoint.Load(path)!;
        Assert.Equal("SKU-1", loaded.Products.Single().Code);

        ImportRow row = new() { RowNumber = 2, ProductCode = "SKU-1", Field = "name", SourceDigest = "x" };
        RowDecision decision = Assert.Single(loaded.RestoreDecisions(new Dictionary<int, ImportRow> { [2] = row, [3] = row }));
        Assert.Same(row, decision.Row);
        Assert.Equal(FieldKey.Parse("name"), decision.Field);
        Assert.Equal([RowAction.Stale, RowAction.Apply], decision.Languages.Select(l => l.Action));
        Assert.Equal("changed", decision.Languages[0].Message);
        Assert.True(decision.Languages[1].StaleOverridden);
    }

    [Fact]
    public void Missing_is_null_and_garbage_is_an_error()
    {
        string path = Path.Combine(_dir, "bad.checkpoint.json");
        Assert.Null(ImportCheckpoint.Load(path));

        File.WriteAllText(path, "{not json");
        Assert.Contains("not a valid checkpoint", Assert.Throws<CliException>(() => ImportCheckpoint.Load(path)).Message, StringComparison.Ordinal);

        File.WriteAllText(path, "{\"version\":99,\"products\":[]}");
        Assert.Contains("another version", Assert.Throws<CliException>(() => ImportCheckpoint.Load(path)).Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Hash_is_sha256_of_the_bytes()
    {
        string path = Path.Combine(_dir, "empty.xlsx");
        File.WriteAllBytes(path, []);
        Assert.Equal("E3B0C44298FC1C149AFBF4C8996FB92427AE41E4649B934CA495991B7852B855", ImportCheckpoint.Hash(path));
    }
}
