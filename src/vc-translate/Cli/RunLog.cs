using System.Globalization;
using System.Text;

namespace VirtoCommerce.CatalogTranslation.Cli;

/// <summary>
/// The <c>--verbose</c> log: one timestamped line per request, retry, batch and decision. Lines written before
/// <see cref="Open"/> (when the file name isn't known yet, as in export) are kept and written on open. The file is
/// appended to and flushed on every line, so it survives a crash. Callers never pass the API key.
/// </summary>
public sealed class RunLog : IDisposable
{
    private readonly object _gate = new();
    private readonly Func<DateTimeOffset> _now;
    private readonly List<string> _pending = [];
    private StreamWriter? _writer;

    private RunLog(bool enabled, Func<DateTimeOffset> now)
    {
        Enabled = enabled;
        _now = now;
    }

    public bool Enabled { get; }

    public string? FilePath { get; private set; }

    /// <summary>The log's sink for <see cref="Client.VcApiClientOptions.Log"/>; null when disabled.</summary>
    public Action<string>? Sink => Enabled ? Write : null;

    public static RunLog Create(bool enabled, Func<DateTimeOffset> now)
    {
        ArgumentNullException.ThrowIfNull(now);
        return new RunLog(enabled, now);
    }

    public void Open(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        if (!Enabled)
        {
            return;
        }

        lock (_gate)
        {
            if (_writer is not null)
            {
                return;
            }

            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
            _writer = new StreamWriter(path, append: true, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false)) { AutoFlush = true };
            FilePath = path;
            foreach (string line in _pending)
            {
                _writer.WriteLine(line);
            }

            _pending.Clear();
        }
    }

    public void Write(string message)
    {
        if (!Enabled)
        {
            return;
        }

        string line = _now().UtcDateTime.ToString("yyyy-MM-ddTHH:mm:ss.fffZ", CultureInfo.InvariantCulture) + " " + message.ReplaceLineEndings(" | ");
        lock (_gate)
        {
            if (_writer is null)
            {
                _pending.Add(line);
            }
            else
            {
                _writer.WriteLine(line);
            }
        }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            _writer?.Dispose();
            _writer = null;
        }
    }
}
