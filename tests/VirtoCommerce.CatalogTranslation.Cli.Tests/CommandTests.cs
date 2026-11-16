using System.Net;

using VirtoCommerce.CatalogTranslation.Client;
using VirtoCommerce.CatalogTranslation.Client.Tests;

namespace VirtoCommerce.CatalogTranslation.Cli.Tests;

internal sealed class FakeSecrets : ISecretStore
{
    public Dictionary<string, string> Keys { get; } = [];

    public string? GetApiKey(Uri url) => Keys.TryGetValue(url.ToString(), out string? k) ? k : null;

    public void SaveApiKey(Uri url, string apiKey) => Keys[url.ToString()] = apiKey;

    public bool RemoveApiKey(Uri url) => Keys.Remove(url.ToString());
}

internal sealed class FakeSettings : ISettingsStore
{
    public Uri? DefaultUrl { get; set; }
}

/// <summary>Runs the real command tree against a stub platform and fake stores.</summary>
internal sealed class Harness
{
    public const string Url = "https://admin.example.com/";

    public Dictionary<string, string> Env { get; } = [];

    public FakeSecrets Secrets { get; } = new();

    public FakeSettings Settings { get; } = new();

    public StringWriter Out { get; } = new();

    public StringWriter Error { get; } = new();

    public string? TypedSecret { get; set; }

    public string WorkingDirectory { get; set; } = Path.GetTempPath();

    public DateTimeOffset Now { get; set; } = new(2026, 11, 9, 9, 46, 0, TimeSpan.Zero);

    public List<VcConnection> Connections { get; } = [];

    public Func<StubRequest, HttpResponseMessage> Platform { get; set; } = _ => StubHandler.Status(HttpStatusCode.NotFound);

    public Task<int> Run(params string[] args)
    {
        CliEnvironment env = new()
        {
            Out = Out,
            Error = Error,
            GetEnvironmentVariable = name => Env.TryGetValue(name, out string? v) ? v : null,
            Secrets = Secrets,
            Settings = Settings,
            ReadSecret = _ => TypedSecret,
            WorkingDirectory = WorkingDirectory,
            Now = () => Now,
            ToolVersion = "9.9.9-test",
            CreateClient = (c, o) =>
            {
                Connections.Add(c);
                return new VcApiClient(c, new StubHandler(Platform), new VcApiClientOptions { Log = o.Log, Retry = new RetryOptions { Delay = static (_, _) => Task.CompletedTask } });
            },
        };
        return Commands.RunAsync(args, env);
    }
}

public class CommandTests
{
    private const string Catalogs = """
        {"totalCount":2,"results":[
          {"id":"vcst6666-test","name":"VCST-6666 Translation Test","isVirtual":false,
           "languages":[{"languageCode":"en-US","isDefault":true,"priority":0},{"languageCode":"fr-FR","priority":2},{"languageCode":"de-DE","priority":1}]},
          {"id":"virt","name":"Virtual","isVirtual":true,"languages":[{"languageCode":"en-US","isDefault":true}]}]}
        """;

    private const string Catalog = """
        {"id":"vcst6666-test","name":"VCST-6666 Translation Test","languages":[{"languageCode":"en-US","isDefault":true}]}
        """;

    private const string Categories = """
        {"totalCount":3,"results":[
          {"id":"vcst6666-drills","code":"drills","name":"Drills","outline":["vcst6666-test","vcst6666-tools","vcst6666-drills"],"path":["Catalog","Tools","Drills"]},
          {"id":"vcst6666-tools","code":"tools","name":"Tools","outline":["vcst6666-test","vcst6666-tools"],"path":["Catalog","Tools"]},
          {"id":"vcst6666-garden","code":"garden","name":"Garden","outline":["vcst6666-test","vcst6666-garden"],"path":["Catalog","Garden"]}]}
        """;

    private static Harness SignedIn()
    {
        Harness h = new();
        h.Settings.DefaultUrl = new Uri(Harness.Url);
        h.Secrets.Keys[Harness.Url] = "stored-key";
        return h;
    }

    private static string Lines(StringWriter w) => w.ToString().Replace("\r\n", "\n", StringComparison.Ordinal);

    [Fact]
    public async Task Catalogs_prints_a_table()
    {
        Harness h = SignedIn();
        h.Platform = _ => StubHandler.Json(Catalogs);

        Assert.Equal(0, await h.Run("catalogs"));

        Assert.Equal(
            """
            Id             Name                        Default  Other languages  Virtual
            vcst6666-test  VCST-6666 Translation Test  en-US    de-DE, fr-FR
            virt           Virtual                     en-US    -                yes

            """.Replace("\r\n", "\n", StringComparison.Ordinal),
            Lines(h.Out));
        Assert.Equal("stored-key", h.Connections.Single().ApiKey);
        Assert.Empty(h.Error.ToString());
    }

    [Fact]
    public async Task Catalogs_when_there_are_none()
    {
        Harness h = SignedIn();
        h.Platform = _ => StubHandler.Json("{\"totalCount\":0,\"results\":[]}");

        Assert.Equal(0, await h.Run("catalogs"));
        Assert.Equal("No catalogs.\n", Lines(h.Out));
    }

    [Fact]
    public async Task Categories_prints_the_tree()
    {
        Harness h = SignedIn();
        h.Platform = r => r.Path switch
        {
            "/api/catalog/catalogs/vcst6666-test" => StubHandler.Json(Catalog),
            "/api/catalog/listentries" => StubHandler.Json(Categories),
            _ => StubHandler.Status(HttpStatusCode.NotFound),
        };

        Assert.Equal(0, await h.Run("categories", "--catalog", "vcst6666-test"));

        Assert.Equal(
            """
            VCST-6666 Translation Test (vcst6666-test): 3 categories

            Path            Code    Id
            Garden          garden  vcst6666-garden
            Tools           tools   vcst6666-tools
              Tools/Drills  drills  vcst6666-drills

            """.Replace("\r\n", "\n", StringComparison.Ordinal),
            Lines(h.Out));
    }

    [Fact]
    public async Task Categories_of_an_empty_catalog()
    {
        Harness h = SignedIn();
        h.Platform = r => r.Method == HttpMethod.Get ? StubHandler.Json(Catalog) : StubHandler.Json("{\"totalCount\":0,\"results\":[]}");

        Assert.Equal(0, await h.Run("categories", "--catalog", "vcst6666-test"));
        Assert.Equal("VCST-6666 Translation Test (vcst6666-test): 0 categories\n", Lines(h.Out));
    }

    [Fact]
    public async Task Categories_with_unknown_catalog_fails()
    {
        Harness h = SignedIn();
        h.Platform = r => r.Method == HttpMethod.Get ? StubHandler.Status(HttpStatusCode.NotFound) : StubHandler.Json(Catalogs);

        Assert.Equal(1, await h.Run("categories", "--catalog", "Kitchen"));
        Assert.StartsWith("error: No catalog with id or name 'Kitchen'", h.Error.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Categories_requires_catalog()
    {
        Harness h = SignedIn();

        Assert.NotEqual(0, await h.Run("categories"));
        Assert.Contains("--catalog", h.Error.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Rejected_key_is_a_clear_error()
    {
        Harness h = SignedIn();
        h.Platform = _ => StubHandler.Status(HttpStatusCode.Unauthorized);

        Assert.Equal(1, await h.Run("catalogs"));
        Assert.Contains("HTTP 401", h.Error.ToString(), StringComparison.Ordinal);
        Assert.DoesNotContain("stored-key", h.Error.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Login_checks_and_saves_the_key()
    {
        Harness h = new() { TypedSecret = " new-key " };
        h.Platform = r => r.ApiKey == "new-key"
            ? StubHandler.Json("{\"userName\":\"admin\",\"isAdministrator\":true}")
            : StubHandler.Json("{}");

        Assert.Equal(0, await h.Run("login", "--url", "admin.example.com/"));

        Assert.Equal("new-key", h.Secrets.Keys[Harness.Url]);
        Assert.Equal(new Uri(Harness.Url), h.Settings.DefaultUrl);
        Assert.Equal($"Signed in to {Harness.Url} as admin (administrator). The key is saved in the OS credential store.\n", Lines(h.Out));
    }

    [Fact]
    public async Task Login_with_rejected_key_saves_nothing()
    {
        Harness h = new() { TypedSecret = "wrong" };
        h.Platform = _ => StubHandler.Json("{}");

        Assert.Equal(1, await h.Run("login", "--url", Harness.Url));

        Assert.Empty(h.Secrets.Keys);
        Assert.Null(h.Settings.DefaultUrl);
        Assert.Contains("not accepted", h.Error.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Login_without_a_key()
    {
        Harness h = new() { TypedSecret = "  " };

        Assert.Equal(1, await h.Run("login", "--url", Harness.Url));
        Assert.Contains("No API key entered", h.Error.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Login_warns_about_missing_permissions_and_plain_http()
    {
        Harness reader = new() { TypedSecret = "k" };
        reader.Platform = _ => StubHandler.Json("{\"userName\":\"t\",\"permissions\":[\"catalog:read\"]}");
        Harness nobody = new() { TypedSecret = "k" };
        nobody.Platform = _ => StubHandler.Json("{\"userName\":\"n\",\"permissions\":[]}");

        Assert.Equal(0, await reader.Run("login", "--url", "http://vc.example.com"));
        Assert.Equal(0, await nobody.Run("login", "--url", Harness.Url));

        Assert.Contains("import will refuse to run", reader.Out.ToString(), StringComparison.Ordinal);
        Assert.Contains("plain http", reader.Error.ToString(), StringComparison.Ordinal);
        Assert.Contains("lacks catalog:read", nobody.Error.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Logout_removes_the_key_and_default_url()
    {
        Harness h = SignedIn();

        Assert.Equal(0, await h.Run("logout"));
        Assert.Equal(0, await h.Run("logout", "--url", Harness.Url));

        Assert.Empty(h.Secrets.Keys);
        Assert.Null(h.Settings.DefaultUrl);
        Assert.Equal($"Removed the saved API key for {Harness.Url}.\nNo saved API key for {Harness.Url}.\n", Lines(h.Out));
    }

    [Fact]
    public async Task Environment_variables_take_precedence()
    {
        Harness h = SignedIn();
        h.Env["VC_URL"] = "https://ci.example.com";
        h.Env["VC_API_KEY"] = "ci-key";
        h.Platform = _ => StubHandler.Json("{\"totalCount\":0,\"results\":[]}");

        Assert.Equal(0, await h.Run("catalogs"));
        Assert.Equal(0, await h.Run("catalogs", "--url", "https://other.example.com"));

        Assert.Equal(("https://ci.example.com/", "ci-key"), (h.Connections[0].BaseUrl.ToString(), h.Connections[0].ApiKey));
        Assert.Equal("https://other.example.com/", h.Connections[1].BaseUrl.ToString());
    }

    [Fact]
    public async Task Missing_url_or_key_is_explained()
    {
        Harness noUrl = new();
        Harness noKey = new();
        noKey.Settings.DefaultUrl = new Uri(Harness.Url);

        Assert.Equal(1, await noUrl.Run("catalogs"));
        Assert.Equal(1, await noKey.Run("catalogs"));

        Assert.Contains("No platform URL", noUrl.Error.ToString(), StringComparison.Ordinal);
        Assert.Contains($"No API key for {Harness.Url}", noKey.Error.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Bad_url_is_an_error()
    {
        Harness h = new();

        Assert.Equal(1, await h.Run("catalogs", "--url", "ftp://x"));
        Assert.Contains("isn't a valid platform URL", h.Error.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Cancellation_is_reported()
    {
        Harness h = SignedIn();
        h.Platform = _ => throw new OperationCanceledException();

        Assert.Equal(1, await h.Run("catalogs"));
        Assert.Contains("Cancelled.", h.Error.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Version_and_help()
    {
        Harness h = new();

        Assert.Equal(0, await h.Run("--version"));
        Assert.Equal(0, await h.Run("--help"));
        Assert.Contains("categories", h.Out.ToString(), StringComparison.Ordinal);
    }
}

public class SupportTests
{
    [Fact]
    public void Text_table_pads_all_but_the_last_column()
    {
        StringWriter w = new();

        TextTable.Write(w, ["A", "Bee"], [["long value", "x"], ["s"]]);

        Assert.Equal("A           Bee\nlong value  x\ns\n", w.ToString().Replace("\r\n", "\n", StringComparison.Ordinal));
    }

    [Fact]
    public void Settings_file_round_trip()
    {
        string dir = Path.Combine(Path.GetTempPath(), "vc-translate-tests-" + Guid.NewGuid().ToString("N"));
        try
        {
            string path = FileSettingsStore.DefaultPath(name => name == "VC_TRANSLATE_HOME" ? dir : null);
            FileSettingsStore store = new(path);

            Assert.Null(store.DefaultUrl);
            store.DefaultUrl = new Uri("https://admin.example.com/");
            Assert.Equal(new Uri("https://admin.example.com/"), new FileSettingsStore(path).DefaultUrl);
            store.DefaultUrl = null;
            Assert.Null(store.DefaultUrl);
            File.WriteAllText(path, "not json");
            Assert.Null(store.DefaultUrl);
        }
        finally
        {
            if (Directory.Exists(dir))
            {
                Directory.Delete(dir, recursive: true);
            }
        }
    }

    [Fact]
    public void Default_settings_path_is_under_application_data()
    {
        Assert.EndsWith(Path.Combine("vc-translate", "settings.json"), FileSettingsStore.DefaultPath(_ => null), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("admin.example.com", "https://admin.example.com/")]
    [InlineData(" http://localhost:10646/ ", "http://localhost:10646/")]
    [InlineData("https://example.com/platform/", "https://example.com/platform")]
    public void Url_parsing(string input, string expected)
    {
        Assert.Equal(expected, ConnectionResolver.ParseUrl(input).ToString());
    }
}
