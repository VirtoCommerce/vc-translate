using System.Text;

using VirtoCommerce.CatalogTranslation.Client;

namespace VirtoCommerce.CatalogTranslation.Cli;

/// <summary>A user-facing error: printed as <c>error: message</c>, exit code 1.</summary>
public sealed class CliException : Exception
{
    public CliException()
    {
    }

    public CliException(string message)
        : base(message)
    {
    }

    public CliException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}

/// <summary>Everything the commands touch outside the process, so tests can replace it.</summary>
public sealed class CliEnvironment
{
    public required TextWriter Out { get; init; }

    public required TextWriter Error { get; init; }

    public required Func<string, string?> GetEnvironmentVariable { get; init; }

    public required ISecretStore Secrets { get; init; }

    public required ISettingsStore Settings { get; init; }

    /// <summary>Reads a secret: hidden console input, or one line from redirected stdin.</summary>
    public required Func<string, string?> ReadSecret { get; init; }

    /// <summary>Creates the API client; the options carry the <c>--verbose</c> log sink.</summary>
    public Func<VcConnection, VcApiClientOptions, VcApiClient> CreateClient { get; init; } = static (c, o) => new VcApiClient(c, options: o);

    /// <summary>True when <see cref="Error"/> is a terminal, so progress can be redrawn in place.</summary>
    public bool ErrorIsTerminal { get; init; }

    public Func<DateTimeOffset> Now { get; init; } = static () => DateTimeOffset.UtcNow;

    /// <summary>Base for relative paths (<c>--output</c>, <c>--sku-file</c>).</summary>
    public string WorkingDirectory { get; init; } = Environment.CurrentDirectory;

    public string ToolVersion { get; init; } = typeof(CliEnvironment).Assembly
        .GetCustomAttributes(typeof(System.Reflection.AssemblyInformationalVersionAttribute), false)
        .OfType<System.Reflection.AssemblyInformationalVersionAttribute>().FirstOrDefault()?.InformationalVersion ?? "unknown";

    public static CliEnvironment CreateDefault() => new()
    {
        Out = Console.Out,
        Error = Console.Error,
        GetEnvironmentVariable = Environment.GetEnvironmentVariable,
        Secrets = new OsSecretStore(),
        Settings = new FileSettingsStore(FileSettingsStore.DefaultPath(Environment.GetEnvironmentVariable)),
        ReadSecret = ReadConsoleSecret,
        ErrorIsTerminal = !Console.IsErrorRedirected,
    };

    private static string? ReadConsoleSecret(string prompt)
    {
        if (Console.IsInputRedirected)
        {
            return Console.In.ReadLine();
        }

        Console.Error.Write(prompt);
        StringBuilder sb = new();
        while (true)
        {
            ConsoleKeyInfo key = Console.ReadKey(intercept: true);
            if (key.Key == ConsoleKey.Enter)
            {
                break;
            }

            if (key.Key == ConsoleKey.Backspace)
            {
                if (sb.Length > 0)
                {
                    sb.Length--;
                }
            }
            else if (!char.IsControl(key.KeyChar))
            {
                sb.Append(key.KeyChar);
            }
        }

        Console.Error.WriteLine();
        return sb.ToString();
    }
}
