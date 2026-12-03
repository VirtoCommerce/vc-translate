using System.CommandLine;

using VirtoCommerce.CatalogTranslation.Client;

namespace VirtoCommerce.CatalogTranslation.Cli;

/// <summary>The command tree. Each action returns an exit code: 0 success, 1 fatal error.</summary>
public static class Commands
{
    public const int Success = 0;
    public const int Fatal = 1;

    public static RootCommand Build(CliEnvironment env)
    {
        ArgumentNullException.ThrowIfNull(env);
        RootCommand root = new("Export Virto Commerce product translations to Excel and import them back (VCST-6666).");
        root.Subcommands.Add(Login(env));
        root.Subcommands.Add(Logout(env));
        root.Subcommands.Add(Catalogs(env));
        root.Subcommands.Add(Categories(env));
        root.Subcommands.Add(ExportCommand.Create(env, UrlOption));
        root.Subcommands.Add(ImportCommand.Create(env, UrlOption));
        return root;
    }

    public static async Task<int> RunAsync(string[] args, CliEnvironment env, CancellationToken cancellationToken = default)
    {
        ParseResult parse = Build(env).Parse(args);
        return await parse.InvokeAsync(new InvocationConfiguration { Output = env.Out, Error = env.Error }, cancellationToken).ConfigureAwait(false);
    }

    internal static Option<string> UrlOption() => new("--url")
    {
        Description = "Platform URL, e.g. https://admin.example.com. Default: VC_URL, then the URL saved by login.",
    };

    private static Command Login(CliEnvironment env)
    {
        Option<string> url = UrlOption();
        Option<bool> stdin = new("--api-key-stdin") { Description = "Read the API key from standard input instead of prompting." };
        Command cmd = new("login", "Check an API key and save it in the OS credential store for this URL.") { url, stdin };
        cmd.SetAction((p, ct) => Guard(env, async () =>
        {
            Uri target = ConnectionResolver.ResolveUrl(p.GetValue(url), env);
            string? key = env.ReadSecret($"API key for {target}: ");
            if (string.IsNullOrWhiteSpace(key))
            {
                throw new CliException("No API key entered. Create one in the back office under Security > Users > (user) > API keys.");
            }

            VcConnection connection = new(target, key);
            WarnIfInsecure(env, connection);
            UserAccess access;
            using (VcApiClient client = env.CreateClient(connection, VcApiClientOptions.Default))
            {
                access = await PermissionProbe.GetAccessAsync(client, ct).ConfigureAwait(false);
            }

            env.Secrets.SaveApiKey(target, connection.ApiKey);
            env.Settings.DefaultUrl = target;
            await env.Out.WriteLineAsync($"Signed in to {target} as {access.Describe()}. The key is saved in the OS credential store.").ConfigureAwait(false);
            if (!access.CanRead)
            {
                await env.Error.WriteLineAsync($"warning: this user lacks {UserAccess.CatalogRead}; export will fail.").ConfigureAwait(false);
            }
            else if (!access.CanUpdate)
            {
                await env.Out.WriteLineAsync($"Note: this user lacks {UserAccess.CatalogUpdate}, so import will refuse to run. Export works.").ConfigureAwait(false);
            }

            return Success;
        }));
        return cmd;
    }

    private static Command Logout(CliEnvironment env)
    {
        Option<string> url = UrlOption();
        Command cmd = new("logout", "Remove the saved API key for this URL.") { url };
        cmd.SetAction((p, ct) => Guard(env, async () =>
        {
            Uri target = ConnectionResolver.ResolveUrl(p.GetValue(url), env);
            bool removed = env.Secrets.RemoveApiKey(target);
            if (env.Settings.DefaultUrl is { } saved && VcConnection.NormalizeUrl(saved) == target)
            {
                env.Settings.DefaultUrl = null;
            }

            await env.Out.WriteLineAsync(removed ? $"Removed the saved API key for {target}." : $"No saved API key for {target}.").ConfigureAwait(false);
            return Success;
        }));
        return cmd;
    }

    private static Command Catalogs(CliEnvironment env)
    {
        Option<string> url = UrlOption();
        Command cmd = new("catalogs", "List catalogs with their default and other languages.") { url };
        cmd.SetAction((p, ct) => Guard(env, async () =>
        {
            using VcApiClient client = Connect(env, p.GetValue(url));
            IReadOnlyList<CatalogInfo> catalogs = await new CatalogReader(client).GetCatalogsAsync(ct).ConfigureAwait(false);
            if (catalogs.Count == 0)
            {
                await env.Out.WriteLineAsync("No catalogs.").ConfigureAwait(false);
                return Success;
            }

            TextTable.Write(env.Out, ["Id", "Name", "Default", "Other languages", "Virtual"], catalogs.Select(c => (IReadOnlyList<string>)
            [
                c.Id,
                c.Name,
                c.Languages.Default,
                c.Languages.Targets.Count == 0 ? "-" : string.Join(", ", c.Languages.Targets),
                c.IsVirtual ? "yes" : string.Empty,
            ]));
            return Success;
        }));
        return cmd;
    }

    private static Command Categories(CliEnvironment env)
    {
        Option<string> url = UrlOption();
        Option<string> catalog = new("--catalog") { Description = "Catalog id or name.", Required = true };
        Command cmd = new("categories", "Print a catalog's category tree with paths, codes and ids (what --category accepts).") { catalog, url };
        cmd.SetAction((p, ct) => Guard(env, async () =>
        {
            using VcApiClient client = Connect(env, p.GetValue(url));
            CatalogReader reader = new(client);
            CatalogInfo info = await reader.ResolveCatalogAsync(p.GetValue(catalog)!, ct).ConfigureAwait(false);
            CategoryTree tree = await reader.GetCategoriesAsync(info.Id, ct).ConfigureAwait(false);
            await env.Out.WriteLineAsync($"{info.Name} ({info.Id}): {tree.Count} {(tree.Count == 1 ? "category" : "categories")}").ConfigureAwait(false);
            if (tree.Count == 0)
            {
                return Success;
            }

            await env.Out.WriteLineAsync().ConfigureAwait(false);
            TextTable.Write(env.Out, ["Path", "Code", "Id"], tree.DepthFirst().Select(n => (IReadOnlyList<string>)
            [
                new string(' ', 2 * n.Level) + n.Path,
                n.Code ?? string.Empty,
                n.Id,
            ]));
            return Success;
        }));
        return cmd;
    }

    internal static VcApiClient Connect(CliEnvironment env, string? url, Action<string>? log = null)
    {
        VcConnection connection = ConnectionResolver.Resolve(url, env);
        WarnIfInsecure(env, connection);
        return env.CreateClient(connection, new VcApiClientOptions { Log = log });
    }

    private static void WarnIfInsecure(CliEnvironment env, VcConnection connection)
    {
        if (connection.IsInsecure)
        {
            env.Error.WriteLine($"warning: {connection.BaseUrl} uses plain http; the API key is sent unencrypted.");
        }
    }

    internal static async Task<int> Guard(CliEnvironment env, Func<Task<int>> action)
    {
        try
        {
            return await action().ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is CliException or VcApiException or ArgumentException or Files.ExportFormatException or Files.ImportFileException or IOException or UnauthorizedAccessException)
        {
            await env.Error.WriteLineAsync("error: " + ex.Message).ConfigureAwait(false);
            return Fatal;
        }
        catch (OperationCanceledException)
        {
            await env.Error.WriteLineAsync("Cancelled.").ConfigureAwait(false);
            return Fatal;
        }
    }
}
