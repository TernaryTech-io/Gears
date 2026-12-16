using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using Spectre.Console;
using Ternary.Gears.Cli;
using Ternary.Gears.Licensing;
using static Ternary.Gears.Server.Tests.GearsApp;

namespace Ternary.Gears.Server.Tests;

/// <summary>
/// The exit of Connectors-Plan C4 (a connector's database kind), end to end on SQLite:
/// <list type="bullet">
/// <item>a developer adds a connector with a database kind (<c>gears connectors new --database</c>),
/// resolving a SQLite file's connection with a key it checks, and pushes it;</item>
/// <item>the Worker's catalog describes the kind; the server resolves it through the Worker to
/// test the connection, read the tables and make models, refusing a credential it rejects;</item>
/// <item>the environment's settings are kept in the Vault, the data source is saved naming the
/// kind and credential, and the server reads it live (queries, page data);</item>
/// <item>the app gets the resolved connection at launch and serves the database's records.</item>
/// </list>
/// Real builds and processes; needs a package feed with Ternary.Gears.Core (build/pack-local.ps1,
/// or GEARS_PACKAGE_FEED). Minutes.
/// </summary>
[Trait("Category", "Integration")]
public class DatabaseConnectorExitTests
{
    // The connector's database kind: a SQLite file, whose connection it gives only to the right key.
    private const string Capability = """
        using System.ComponentModel.DataAnnotations;
        using LedgerLink.Service.Authentication;
        using Ternary.Data;
        using Ternary.Gears;
        using Ternary.Gears.Connectors;

        namespace LedgerLink.Service.Database;

        public sealed class LedgerSettings
        {
            [Required, Display(Name = "File")]
            public string File { get; set; } = "";
        }

        public sealed class ServiceDatabase : DatabaseCapability<LedgerSettings, ServiceCredentials>
        {
            public override string Kind => "ledger-db";
            public override string Name => "Ledger file";
            public override DataSourceProvider Provider => DataSourceProvider.Sqlite;

            public override Task<ResolvedConnection> ConnectAsync(LedgerSettings settings, ServiceCredentials credentials, IServiceProvider services,
                CancellationToken token = default)
                => credentials.ApiKey == "right"
                    ? Task.FromResult(new ResolvedConnection($"Data Source={settings.File}", DateTimeOffset.UtcNow.AddHours(1)))
                    : throw new GearsException(GearsError.Validation, "The ledger refused the key.");
        }
        """;

    [Fact]
    public async Task A_projects_connector_resolves_a_database_for_the_server_and_the_app()
    {
        Assert.SkipUnless(Directory.Exists(PackageFeed) && Directory.EnumerateFiles(PackageFeed, "Ternary.Gears.Core.*.nupkg").Any(),
            "No Ternary.Gears.Core in the package feed: run build/pack-local.ps1 (or set GEARS_PACKAGE_FEED).");
        var root = Path.Combine(Path.GetTempPath(), "ternary-gears-dbconnector", Guid.NewGuid().ToString("N"), "ledger");
        try
        {
            using var app = new GearsApp(Edition.Enterprise);
            var owner = await app.ActivateAsync();
            var id = (await Ok<JsonElement>(await owner.PostAsJsonAsync("/api/projects", new { name = "Ledger Link", provider = "Sqlite" }, Json))).GetProperty("id").GetString()!;
            var note = new { name = "Note", properties = new[] { new { name = "Text", type = "String", maxLength = 100 } } };
            await SaveModelAsync(owner, id, new { models = new[] { note } });
            var environment = $"/api/projects/{id}/environments/development";

            // The database the connector reaches: a ledger's own SQLite file.
            var ledger = Path.Combine(app.DataPath, "ledger.db");
            using (var create = new SqliteConnection($"Data Source={ledger}"))
            {
                create.Open();
                using var command = create.CreateCommand();
                command.CommandText = "CREATE TABLE ledger_entries (entry_id INTEGER PRIMARY KEY, memo TEXT NOT NULL); "
                    + "INSERT INTO ledger_entries VALUES (1, 'Rent'), (2, 'Coffee'), (3, 'Paper')";
                command.ExecuteNonQuery();
            }

            // The developer adds the connector with a database kind, writes its resolution, and pushes it.
            var token = (await Ok<JsonElement>(await owner.PostAsJsonAsync("/api/tokens", new { name = "cli" }, Json))).GetProperty("token").GetString()!;
            var output = new StringWriter();
            var console = AnsiConsole.Create(new AnsiConsoleSettings { Out = new AnsiConsoleOutput(output), Ansi = AnsiSupport.No, ColorSystem = ColorSystemSupport.NoColors });
            var config = new CliConfig { DefaultServer = "http://localhost", Servers = { ["http://localhost"] = new ServerCredential(token, "dev@ternary.local") } };
            var cli = new GearsCli(console, (uri, t) => new GearsClient(uri, t, app.CreateClient()), config);
            var cancel = TestContext.Current.CancellationToken;
            Assert.Equal(0, await cli.CloneAsync("ledger-link", root, null, cancel));
            Assert.True(await cli.ConnectorsNewAsync(root, "LedgerLink.Service", new ConnectorOptions("apikey", Tests: false, Database: true), cancel) == 0, output.ToString());
            var capability = Path.Combine(root, "nodes", "LedgerLink.Service", "Database", "ServiceDatabase.cs");
            Assert.True(File.Exists(capability));
            await File.WriteAllTextAsync(capability, Capability, cancel);
            Assert.True((await Processes.RunAsync("git", ["add", "-A"], root, token: cancel)).Succeeded);
            Assert.True((await Processes.RunAsync("git", ["-c", "user.name=Dev", "-c", "user.email=dev@example.com", "commit", "-q", "-m", "The ledger"], root, token: cancel)).Succeeded);
            output.GetStringBuilder().Clear();
            Assert.True(await cli.PushAsync(root, confirm: false, [], null, compile: false, cancel) == 0, output.ToString());
            output.GetStringBuilder().Clear();
            Assert.True(await cli.NodesListAsync(root, "development", refresh: true, cancel) == 0, output.ToString());

            // The environment knows the kind, as the wizard lists it under its provider.
            var known = await Ok<JsonElement>(await owner.GetAsync($"{environment}/connectors"));
            var own = Assert.Single(known.GetProperty("connectors").EnumerateArray(), c => c.GetProperty("key").GetString() == "ledgerlink-service");
            var kind = Assert.Single(own.GetProperty("databases").EnumerateArray());
            Assert.Equal(("ledger-db", "Sqlite", "ledgerlink-service"),
                (kind.GetProperty("kind").GetString(), kind.GetProperty("provider").GetString(), kind.GetProperty("credentials").GetString()));
            Assert.Equal("file", kind.GetProperty("settings")[0].GetProperty("name").GetString());

            // Its credentials, one it accepts and one it refuses; the Worker resolves its connections.
            foreach (var (name, key) in new[] { ("Ledger", "right"), ("Stale", "wrong") })
                await Ok<JsonElement>(await owner.PutAsJsonAsync($"{environment}/vault/{name}/credential", new
                {
                    shape = "ledgerlink-service", fields = new { baseUrl = "http://127.0.0.1:9/", apiKey = key }
                }, Json));
            await RunSucceedsAsync(owner, id, await Ok<JsonElement>(await owner.PostAsync($"{environment}/worker/start", null)));

            // The wizard's test, of the settings typed: the connector resolves them, the server connects.
            var test = $"{environment}/data-sources/test-connection";
            var settings = new { file = ledger };
            var tested = await Ok<JsonElement>(await owner.PostAsJsonAsync(test, new { provider = "Sqlite", connector = "ledger-db", settings, credential = "Ledger" }, Json));
            Assert.False(string.IsNullOrEmpty(tested.GetProperty("serverVersion").GetString()));
            var refused = await owner.PostAsJsonAsync(test, new { provider = "Sqlite", connector = "ledger-db", settings, credential = "Stale" }, Json);
            Assert.Contains("The ledger refused the key.", await refused.Content.ReadAsStringAsync(cancel));
            await Problem(refused, 400, "validation");
            // A kind is for its provider only; a kind the environment doesn't know says so.
            await Problem(await owner.PostAsJsonAsync(test, new { provider = "PgSql", connector = "ledger-db", settings, credential = "Ledger" }, Json), 400, "validation");
            await Problem(await owner.PostAsJsonAsync(test, new { provider = "Sqlite", connector = "nowhere-db", settings, credential = "Ledger" }, Json), 400, "validation");

            // The environment's settings, kept in the Vault as the kind's (never a connection string).
            var location = $"{environment}/data-sources/connection/Ledger.Settings";
            await Ok<JsonElement>(await owner.PutAsJsonAsync(location, new { connector = "ledger-db", settings, description = "The ledger's file" }, Json));
            var kept = await Ok<JsonElement>(await owner.GetAsync(location));
            Assert.Equal(("ledger-db", ledger), (kept.GetProperty("connector").GetString(), kept.GetProperty("settings").GetProperty("file").GetString()));
            await Problem(await owner.PutAsJsonAsync(location, new { connector = "not a kind", settings }, Json), 400, "validation");
            var saved = new { provider = "Sqlite", secret = "Ledger.Settings", connector = "ledger-db", credential = "Ledger" };
            await Ok<JsonElement>(await owner.PostAsJsonAsync(test, saved, Json));

            // Its tables, and models for them, read through the connector.
            var schema = $"{environment}/data-sources/schema";
            var listed = await Ok<JsonElement>(await owner.PostAsJsonAsync(schema, saved, Json));
            Assert.Equal(["ledger_entries"], listed.EnumerateArray().Select(t => t.GetProperty("name").GetString()));
            var parsed = await Ok<JsonElement>(await owner.PostAsJsonAsync($"{schema}/models", new
            {
                saved.provider, saved.secret, saved.connector, saved.credential, tables = new[] { new { name = "ledger_entries" } }, taken = new[] { "Note" }
            }, Json));
            var models = parsed.GetProperty("models").EnumerateArray().Select(m => System.Text.Json.Nodes.JsonNode.Parse(m.GetRawText())!).ToList();
            Assert.Equal(["LedgerEntry"], models.Select(m => (string?)m["name"]));
            models[0]["source"] = "Ledger";

            // Saved with its kind and credential; the options file in git names them, and nothing more.
            var source = new { name = "Ledger", kind = "Database", database = new { provider = "Sqlite", readOnly = true, secret = "Ledger.Settings", connector = "ledger-db", credential = "Ledger" } };
            var baseCommit = (await Ok<JsonElement>(await owner.GetAsync($"/api/projects/{id}/model"))).GetProperty("document").GetProperty("baseCommit").GetString();
            List<System.Text.Json.Nodes.JsonNode> all = [JsonSerializer.SerializeToNode(note, Json)!, .. models];
            var started = await Ok<JsonElement>(await owner.PutAsJsonAsync($"/api/projects/{id}/model", new { document = new { baseCommit, models = all, dataSources = new[] { source } }, confirmed = true }, Json));
            if (started.TryGetProperty("run", out var run) && run.ValueKind == JsonValueKind.Object)
                await RunSucceedsAsync(owner, id, started);
            var database = (await Ok<JsonElement>(await owner.GetAsync($"/api/projects/{id}/model"))).GetProperty("document").GetProperty("dataSources")[0].GetProperty("database");
            Assert.Equal(("ledger-db", "Ledger"), (database.GetProperty("connector").GetString(), database.GetProperty("credential").GetString()));
            var options = await File.ReadAllTextAsync(Directory.EnumerateFiles(app.DataPath, "datasources.json", SearchOption.AllDirectories)
                .Single(f => !f.Contains(".deleted") && Path.GetFileName(Path.GetDirectoryName(f)) == ".gears"), cancel);
            Assert.Contains("ledger-db", options);
            Assert.DoesNotContain("ledger.db", options);

            // Read live on the server: a query, and a page's data.
            var ran = await Ok<JsonElement>(await owner.PostAsJsonAsync($"/api/projects/{id}/query/run?environment=development&dataSource=Ledger", new
            {
                source = "LedgerEntry", columns = new[] { "Memo" }, sort = new[] { new { field = "Memo", descending = false } }, skip = 0, take = 25
            }, Json));
            Assert.Equal(3, ran.GetProperty("result").GetProperty("rows").GetArrayLength());
            var rows = await Ok<JsonElement>(await owner.PostAsJsonAsync($"{environment}/page-data", new
            {
                definition = new { id = "i1", name = "entries", source = "Ledger", model = "LedgerEntry" }, skip = 0, take = 25
            }, Json));
            Assert.Equal(3, rows.GetProperty("total").GetInt64());

            // The app gets the connection the Worker resolves at launch, and serves the ledger's records.
            // (Saving the model rebuilds the running Worker first: the app starts once that's done.)
            HttpResponseMessage? start = null;
            await WaitForAsync(async () =>
            {
                start = await owner.PostAsync($"{environment}/app/start", null);
                return start.StatusCode != System.Net.HttpStatusCode.Conflict;
            });
            await RunSucceedsAsync(owner, id, await Ok<JsonElement>(start!));
            var entries = await Ok<JsonElement>(await owner.GetAsync("/apps/development/ledger-link/api/ledger/ledger-entry?take=5"));
            Assert.Equal(3, entries.GetArrayLength());
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            try { foreach (var file in Directory.EnumerateFiles(Path.GetDirectoryName(root)!, "*", SearchOption.AllDirectories)) File.SetAttributes(file, FileAttributes.Normal); Directory.Delete(Path.GetDirectoryName(root)!, recursive: true); }
            catch (Exception e) when (e is IOException or DirectoryNotFoundException or UnauthorizedAccessException) { /* a file still in use; the temp folder is cleaned up later */ }
        }
    }
}
