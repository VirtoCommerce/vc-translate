using System.Globalization;

namespace VirtoCommerce.CatalogTranslation.Cli;

/// <summary>
/// Progress with an estimate of the time left, on standard error. On a terminal one line is redrawn in place;
/// when standard error is redirected (CI, a log file) a plain line is printed every 10 %, and only for runs of at
/// least <see cref="MinLinesTotal"/> items so short runs stay quiet. Thread-safe.
/// </summary>
public sealed class ProgressReporter
{
    public const int MinLinesTotal = 100;
    private const int BarWidth = 20;

    private readonly object _gate = new();
    private readonly TextWriter _writer;
    private readonly bool _interactive;
    private readonly string _label;
    private readonly string _unit;
    private readonly Func<DateTimeOffset> _now;
    private readonly DateTimeOffset _started;
    private readonly int _startDone;
    private int _lastTenth = -1;
    private int _drawnLength;

    /// <param name="startDone">Items already done before this run (resume); they don't count towards the speed.</param>
    public ProgressReporter(TextWriter writer, bool interactive, string label, string unit, int total, Func<DateTimeOffset> now, int startDone = 0)
    {
        ArgumentNullException.ThrowIfNull(writer);
        ArgumentNullException.ThrowIfNull(now);
        _writer = writer;
        _interactive = interactive;
        _label = label;
        _unit = unit;
        Total = total;
        _now = now;
        _started = now();
        _startDone = startDone;
        _lastTenth = total > 0 ? startDone * 10 / total : 10;
    }

    public int Total { get; }

    public void Report(int done)
    {
        if (Total <= 0)
        {
            return;
        }

        lock (_gate)
        {
            string text = Format(_label, _unit, done, Total, _now() - _started, _startDone);
            if (_interactive)
            {
                _writer.Write("\r" + text.PadRight(_drawnLength));
                _drawnLength = text.Length;
                _writer.Flush();
                return;
            }

            int tenth = done * 10 / Total;
            if (Total >= MinLinesTotal && tenth > _lastTenth && done < Total)
            {
                _lastTenth = tenth;
                _writer.WriteLine(text);
            }
        }
    }

    /// <summary>Clears the redrawn line so the summary starts on a clean line.</summary>
    public void Complete()
    {
        lock (_gate)
        {
            if (_interactive && _drawnLength > 0)
            {
                _writer.Write("\r" + new string(' ', _drawnLength) + "\r");
                _writer.Flush();
                _drawnLength = 0;
            }
        }
    }

    /// <summary><c>Importing [########------------] 40% 400/1000 products, 1m 30s left</c>.</summary>
    public static string Format(string label, string unit, int done, int total, TimeSpan elapsed, int startDone = 0)
    {
        done = Math.Clamp(done, 0, Math.Max(total, 0));
        double fraction = total <= 0 ? 1 : (double)done / total;
        int filled = (int)Math.Round(fraction * BarWidth);
        string text = string.Create(CultureInfo.InvariantCulture,
            $"{label} [{new string('#', filled)}{new string('-', BarWidth - filled)}] {(int)(fraction * 100),3}% {done}/{total} {unit}");

        int doneThisRun = done - startDone;
        if (done < total && doneThisRun > 0 && elapsed > TimeSpan.Zero)
        {
            TimeSpan left = TimeSpan.FromTicks((long)(elapsed.Ticks / (double)doneThisRun * (total - done)));
            text += ", " + Duration(left) + " left";
        }

        return text;
    }

    internal static string Duration(TimeSpan t)
    {
        if (t < TimeSpan.FromMinutes(1))
        {
            return string.Create(CultureInfo.InvariantCulture, $"{Math.Max(1, (int)Math.Ceiling(t.TotalSeconds))}s");
        }

        return t < TimeSpan.FromHours(1)
            ? string.Create(CultureInfo.InvariantCulture, $"{(int)t.TotalMinutes}m {t.Seconds:00}s")
            : string.Create(CultureInfo.InvariantCulture, $"{(int)t.TotalHours}h {t.Minutes:00}m");
    }
}
