using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;

using VirtoCommerce.CatalogTranslation.Core;

namespace VirtoCommerce.CatalogTranslation.Cli;

/// <summary>How one language of one row ended, as stored in the checkpoint.</summary>
public sealed record CheckpointLanguage(string Language, RowAction Action, string? Message, bool StaleOverridden);

/// <summary>One imported row of a finished product.</summary>
public sealed record CheckpointRow(int Row, IReadOnlyList<CheckpointLanguage> Languages);

/// <summary>
/// A finished product: <see cref="Code"/> is the product code as grouped from the file (trimmed, compared
/// ignoring case). <see cref="Status"/> is <c>saved</c>, <c>failed</c> or <c>none</c> (nothing to write).
/// </summary>
public sealed record CheckpointProduct(string Code, string Status, IReadOnlyList<CheckpointRow> Rows)
{
    public const string Saved = "saved";
    public const string Failed = "failed";
    public const string None = "none";
}

/// <summary>
/// <c>&lt;file&gt;.checkpoint.json</c>: written after every saved batch of a real import and deleted when the
/// import finishes. <c>import --resume</c> skips the products listed here and restores their results, so the
/// results workbook still covers the whole file. Tied to the file by SHA-256: an edited file can't resume.
/// </summary>
public sealed record ImportCheckpoint(
    int Version,
    string File,
    string FileSha256,
    string CatalogId,
    string PlatformUrl,
    bool AcceptStale,
    DateTimeOffset StartedAt,
    DateTimeOffset UpdatedAt,
    IReadOnlyList<CheckpointProduct> Products)
{
    public const int CurrentVersion = 1;

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() },
    };

    public static string PathFor(string importPath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(importPath);
        return Path.Combine(Path.GetDirectoryName(Path.GetFullPath(importPath))!, Path.GetFileNameWithoutExtension(importPath) + ".checkpoint.json");
    }

    public static string Hash(string path)
    {
        using FileStream stream = System.IO.File.OpenRead(path);
        return Convert.ToHexString(SHA256.HashData(stream));
    }

    /// <summary>The checkpoint at <paramref name="path"/>, or null when there is none.</summary>
    public static ImportCheckpoint? Load(string path)
    {
        if (!System.IO.File.Exists(path))
        {
            return null;
        }

        ImportCheckpoint? checkpoint;
        try
        {
            checkpoint = JsonSerializer.Deserialize<ImportCheckpoint>(System.IO.File.ReadAllBytes(path), Json);
        }
        catch (JsonException ex)
        {
            throw new CliException($"{path} is not a valid checkpoint ({ex.Message}). Delete it to start the import over.", ex);
        }

        return checkpoint is { Version: CurrentVersion, Products: not null }
            ? checkpoint
            : throw new CliException($"{path} was written by another version of vc-translate. Delete it to start the import over.");
    }

    /// <summary>Writes atomically: a crash while saving leaves the previous checkpoint intact.</summary>
    public void Save(string path)
    {
        string temp = path + ".tmp";
        System.IO.File.WriteAllBytes(temp, JsonSerializer.SerializeToUtf8Bytes(this, Json));
        System.IO.File.Move(temp, path, overwrite: true);
    }

    /// <summary>Decisions of the finished products, rebuilt against the rows of the (unchanged) file.</summary>
    public IEnumerable<RowDecision> RestoreDecisions(IReadOnlyDictionary<int, ImportRow> rowsByNumber)
    {
        ArgumentNullException.ThrowIfNull(rowsByNumber);
        foreach (CheckpointRow row in Products.SelectMany(p => p.Rows))
        {
            if (rowsByNumber.TryGetValue(row.Row, out ImportRow? importRow))
            {
                yield return new RowDecision(importRow, null, FieldKey.TryParse(importRow.Field, out FieldKey? key) ? key : null, row.Languages
                    .Select(l => new LanguageDecision(l.Language, l.Action, Message: l.Message) { StaleOverridden = l.StaleOverridden })
                    .ToList());
            }
        }
    }

    public static CheckpointRow ToRow(RowDecision decision)
    {
        ArgumentNullException.ThrowIfNull(decision);
        return new CheckpointRow(decision.Row.RowNumber, decision.Languages.Select(l => new CheckpointLanguage(l.Language, l.Action, l.Message, l.StaleOverridden)).ToList());
    }
}
