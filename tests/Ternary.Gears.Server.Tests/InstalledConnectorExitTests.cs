using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using Spectre.Console;
using Ternary.Gears.Cli;
using Ternary.Gears.Licensing;
using static Ternary.Gears.Server.Tests.GearsApp;

namespace Ternary.Gears.Server.Tests;

/// <summary>
/// The exit of Connectors-Plan C5 (installed connectors), end to end:
/// <list type="bullet">
/// <item>a connector made with <c>gears connectors new --storage --database</c> is packed into a
/// folder feed; an administrator installs it for the install (a Builder can't), and Gears refuses
/// a package that isn't a connector;</item>
/// <item>a Builder adds the installed connector to a project, as a commit: the server runs it
/// without a Worker. Its storage is a drive in the File Explorer that takes an upload, and its
/// database kind resolves in-process (C4's installed form);</item>
/// <item>the project's Worker builds with it as a package and scans the storage, and the drive
/// lists what it found; the app builds with it too;</item>
/// <item>an installed version a project uses can't be removed.</item>
/// </list>
/// Real builds and processes; needs a package feed with Ternary.Gears.Core (build/pack-local.ps1,
/// or GEARS_PACKAGE_FEED). Minutes.
/// </summary>
[Trait("Category", "Integration")]
public class InstalledConnectorExitTests
{
    // The connector's storage: a folder on the machine, opened only with the right key.
    private const string Storage = """
        using System.ComponentModel.DataAnnotations;
        using Acme.Shelf.Authentication;
        using Ternary.Data;
        using Ternary.Gears;
        using Ternary.Gears.Connectors;

        namespace Acme.Shelf.Storage;

        public sealed class ShelfSettings
        {
            [Required, Display(Name = "Folder")]
            public string Folder { get; set; } = "";
        }

        public sealed class ServiceStorage : StorageCapability<ShelfSettings, ServiceCredentials>
        {
            public override string Kind => "shelf";
            public override string Name => "Shelf";

            public override IStorageProvider Create(ShelfSettings settings, ServiceCredentials credentials, IServiceProvider services)
                => credentials.ApiKey == "right"
                    ? new Shelf(new PathStorageProvider(settings.Folder, new PathStorageOptions()))
                    : throw new GearsException(GearsError.Validation, "The shelf refused the key.");
        }

        /// <summary>A folder, as the shelf's own kind.</summary>
        public sealed class Shelf(IStorageProvider inner) : IStorageProvider
        {
            public string Kind => "shelf";
            public StorageCapabilities Capabilities => inner.Capabilities;
            public Task<StoragePage> ListAsync(string? folder = null, string? cursor = null, int pageSize = IStorageProvider.DefaultPageSize, CancellationToken token = default)
                => inner.ListAsync(folder, cursor, pageSize, token);
            public Task<StorageEntry?> GetAsync(string id, CancellationToken token = default) => inner.GetAsync(id, token);
            public Task<Stream> OpenReadAsync(StorageEntry entry, ByteRange? range = null, CancellationToken token = default) => inner.OpenReadAsync(entry, range, token);
            public Task<StorageEntry> WriteAsync(string? folder, string name, Stream content, StorageWriteOptions? options = null, CancellationToken token = default)
                => inner.WriteAsync(folder, name, content, options, token);
            public Task DeleteAsync(StorageEntry entry, CancellationToken token = default) => inner.DeleteAsync(entry, token);
            public Task<StorageEntry> CreateFolderAsync(string? folder, string name, CancellationToken token = default) => inner.CreateFolderAsync(folder, name, token);
            public Task<StorageEntry> MoveAsync(StorageEntry entry, string? folder, string? name = null, CancellationToken token = default) => inner.MoveAsync(entry, folder, name, token);
            public Task<StorageEntry> CopyAsync(StorageEntry entry, string? folder, string? name = null, CancellationToken token = default) => inner.CopyAsync(entry, folder, name, token);
            public Task<StorageChangeSet> ChangesAsync(string? since, CancellationToken token = default) => inner.ChangesAsync(since, token);
        }
        """;

    // Its database kind: a SQLite file, for the right key.
    private const string Database = """
        using System.ComponentModel.DataAnnotations;
        using Acme.Shelf.Authentication;
        using Ternary.Data;
        using Ternary.Gears;
        using Ternary.Gears.Connectors;

        namespace Acme.Shelf.Database;

        public sealed class ShelfDatabaseSettings
        {
            [Required, Display(Name = "File")]
            public string File { get; set; } = "";
        }

        public sealed class ServiceDatabase : DatabaseCapability<ShelfDatabaseSettings, ServiceCredentials>
        {
            public override string Kind => "shelf-db";
            public override string Name => "Shelf index";
            public override DataSourceProvider Provider => DataSourceProvider.Sqlite;

            public override Task<ResolvedConnection> ConnectAsync(ShelfDatabaseSettings settings, ServiceCredentials credentials, IServiceProvider services,
                CancellationToken token = default)
                => credentials.ApiKey == "right"
                    ? Task.FromResult(new ResolvedConnection($"Data Source={settings.File}"))
                    : throw new GearsException(GearsError.Validation, "The shelf refused the key.");
        }
        """;

    [Fact]
    public async Task An_installed_connector_runs_on_the_server_for_the_projects_that_add_it()
    {
        Assert.SkipUnless(Directory.Exists(PackageFeed) && Directory.EnumerateFiles(PackageFeed, "Ternary.Gears.Core.*.nupkg").Any(),
            "No Ternary.Gears.Core in the package feed: run build/pack-local.ps1 (or set GEARS_PACKAGE_FEED).");
        var work = Path.Combine(Path.GetTempPath(), "ternary-gears-installed", Guid.NewGuid().ToString("N"));
        var root = Path.Combine(work, "shelf");
        var feed = Path.Combine(work, "feed");
        var shelf = Path.Combine(work, "shelf-files");
        Directory.CreateDirectory(feed);
        Directory.CreateDirectory(shelf);
        await File.WriteAllTextAsync(Path.Combine(shelf, "invoice.txt"), "an invoice", TestContext.Current.CancellationToken);
        await File.WriteAllTextAsync(Path.Combine(shelf, "receipt.txt"), "a receipt", TestContext.Current.CancellationToken);
        try
        {
            using var app = new GearsApp(Edition.Enterprise);
            var owner = await app.ActivateAsync();
            var id = (await Ok<JsonElement>(await owner.PostAsJsonAsync("/api/projects", new { name = "Shelf Maker", provider = "Sqlite" }, Json))).GetProperty("id").GetString()!;
            var note = new { name = "Note", properties = new[] { new { name = "Text", type = "String", maxLength = 100 } } };
            await SaveModelAsync(owner, id, new { models = new[] { note } });
            var environment = $"/api/projects/{id}/environments/development";
            var cancel = TestContext.Current.CancellationToken;

            // ---- A connector, made and packed elsewhere: a storage kind and a database kind ----
            var token = (await Ok<JsonElement>(await owner.PostAsJsonAsync("/api/tokens", new { name = "cli" }, Json))).GetProperty("token").GetString()!;
            var output = new StringWriter();
            var console = AnsiConsole.Create(new AnsiConsoleSettings { Out = new AnsiConsoleOutput(output), Ansi = AnsiSupport.No, ColorSystem = ColorSystemSupport.NoColors });
            var config = new CliConfig { DefaultServer = "http://localhost", Servers = { ["http://localhost"] = new ServerCredential(token, "dev@ternary.local") } };
            var cli = new GearsCli(console, (uri, t) => new GearsClient(uri, t, app.CreateClient()), config);
            Assert.Equal(0, await cli.CloneAsync("shelf-maker", root, null, cancel));
            Assert.True(await cli.ConnectorsNewAsync(root, "Acme.Shelf", new ConnectorOptions("apikey", Storage: true, Tests: false, Database: true), cancel) == 0,
                output.ToString());
            // Out of the project: it's shared as a package, not kept in the project's nodes/.
            var connector = Path.Combine(work, "Acme.Shelf");
            Directory.Move(Path.Combine(root, "nodes", "Acme.Shelf"), connector);
            await File.WriteAllTextAsync(Path.Combine(connector, "Storage", "ServiceStorage.cs"), Storage, cancel);
            File.Delete(Path.Combine(connector, "Storage", "ServiceStorageProvider.cs"));
            await File.WriteAllTextAsync(Path.Combine(connector, "Database", "ServiceDatabase.cs"), Database, cancel);
            var packed = await Processes.RunAsync("dotnet", ["pack", "-c", "Release", "-o", feed, "-p:Version=1.0.0", "-nologo"], connector, token: cancel);
            Assert.True(packed.Succeeded, packed.Text);
            Assert.True(File.Exists(Path.Combine(feed, "Acme.Shelf.1.0.0.nupkg")), packed.Text);

            // ---- An administrator installs it from the feed; a Builder can't ----
            await Ok<JsonElement>(await owner.PutAsJsonAsync("/api/package-feeds", new { feeds = new[] { new { name = "local", source = feed }, new { name = "nuget.org", source = "https://api.nuget.org/v3/index.json" } } }, Json));
            var builder = await MemberAsync(app, owner, id, "builder@example.com", "Builder");
            Assert.Equal(HttpStatusCode.Forbidden, (await builder.PostAsJsonAsync("/api/installed-connectors", new { id = "Acme.Shelf" }, Json)).StatusCode);
            var installed = await Ok<JsonElement>(await owner.PostAsJsonAsync("/api/installed-connectors", new { id = "Acme.Shelf" }, Json));
            Assert.Equal(("Acme.Shelf", "1.0.0", "local"), (installed.GetProperty("package").GetProperty("id").GetString(),
                installed.GetProperty("package").GetProperty("version").GetString(), installed.GetProperty("package").GetProperty("feed").GetString()));
            var provides = installed.GetProperty("connector");
            Assert.Equal("acme-shelf", provides.GetProperty("key").GetString());
            Assert.Equal(["shelf"], provides.GetProperty("storages").EnumerateArray().Select(s => s.GetProperty("kind").GetString()));
            Assert.Equal(["shelf-db"], provides.GetProperty("databases").EnumerateArray().Select(s => s.GetProperty("kind").GetString()));
            // Installing it again does nothing; a package that isn't a connector is refused.
            await Ok<JsonElement>(await owner.PostAsJsonAsync("/api/installed-connectors", new { id = "Acme.Shelf", version = "1.0.0" }, Json));
            await Problem(await owner.PostAsJsonAsync("/api/installed-connectors", new { id = "Acme.Nothing" }, Json), 404, "not_found");

            // ---- A Builder adds it to the project: the server runs it, with no Worker ----
            var added = await Ok<JsonElement>(await builder.PostAsJsonAsync($"/api/projects/{id}/installed-connectors", new { id = "Acme.Shelf" }, Json));
            Assert.Equal("1.0.0", added.GetProperty("version").GetString());
            var known = await Ok<JsonElement>(await owner.GetAsync($"{environment}/connectors"));
            var listed = Assert.Single(known.GetProperty("connectors").EnumerateArray(), c => c.GetProperty("key").GetString() == "acme-shelf");
            Assert.True(listed.GetProperty("installed").GetBoolean());

            await Ok<JsonElement>(await owner.PutAsJsonAsync($"{environment}/vault/Shelf.Key/credential", new
            {
                shape = "acme-shelf", fields = new { baseUrl = "http://127.0.0.1:9/", apiKey = "right" }
            }, Json));
            await Ok<JsonElement>(await owner.PostAsJsonAsync($"/api/projects/{id}/storages", new { name = "Shelf", kind = "shelf", credential = "Shelf.Key" }, Json));
            await Ok<JsonElement>(await owner.PutAsJsonAsync($"{environment}/storages/Shelf/location", new { settings = new { folder = shelf } }, Json));
            Assert.True((await Ok<JsonElement>(await owner.PostAsync($"{environment}/storages/Shelf/test", null))).GetProperty("succeeded").GetBoolean());

            // The File Explorer opens it as a drive on the server: an upload lands in the shelf's folder.
            var drives = (await Ok<JsonElement>(await owner.GetAsync($"{environment}/explorer/drives"))).EnumerateArray().ToList();
            var drive = Assert.Single(drives, d => d.GetProperty("id").GetString() == "Shelf");
            Assert.False(drive.TryGetProperty("unavailable", out var why) && why.ValueKind == JsonValueKind.String, why.ToString());
            await Ok<JsonElement>(await owner.PostAsync($"{environment}/files?fileName=note.txt&storage=Shelf", new ByteArrayContent("a note"u8.ToArray())));
            Assert.Equal("a note", await File.ReadAllTextAsync(Path.Combine(shelf, "note.txt"), cancel));
            async Task<string?[]> ShelfAsync() => [.. (await Ok<JsonElement>(await owner.GetAsync($"{environment}/explorer/list?drive=Shelf"))).GetProperty("items")
                .EnumerateArray().Select(i => i.GetProperty("name").GetString()).Order()];
            Assert.Equal(["note.txt"], await ShelfAsync());

            // Its database kind resolves in-process too (Connectors C4's installed form).
            var index = Path.Combine(work, "index.db");
            using (var create = new SqliteConnection($"Data Source={index}"))
            {
                create.Open();
                using var command = create.CreateCommand();
                command.CommandText = "CREATE TABLE shelves (shelf_id INTEGER PRIMARY KEY, label TEXT NOT NULL); INSERT INTO shelves VALUES (1, 'A')";
                command.ExecuteNonQuery();
            }
            var test = $"{environment}/data-sources/test-connection";
            var tested = await Ok<JsonElement>(await owner.PostAsJsonAsync(test, new { provider = "Sqlite", connector = "shelf-db", settings = new { file = index }, credential = "Shelf.Key" }, Json));
            Assert.False(string.IsNullOrEmpty(tested.GetProperty("serverVersion").GetString()));
            var tables = await Ok<JsonElement>(await owner.PostAsJsonAsync($"{environment}/data-sources/schema",
                new { provider = "Sqlite", connector = "shelf-db", settings = new { file = index }, credential = "Shelf.Key" }, Json));
            Assert.Equal(["shelves"], tables.EnumerateArray().Select(t => t.GetProperty("name").GetString()));

            // ---- The Worker and the app build with it as a package ----
            await RunSucceedsAsync(owner, id, await Ok<JsonElement>(await owner.PostAsync($"{environment}/worker/start", null)));
            var worker = default(JsonElement);
            await WaitForAsync(async () =>
            {
                worker = await Ok<JsonElement>(await owner.GetAsync($"{environment}/worker"));
                return worker.GetProperty("status").GetString() is not ("Starting" or "Building" or "Queued");
            });
            Assert.True(worker.GetProperty("status").GetString() == "Running", worker.GetRawText());
            // The Worker scans it (its copy of the package), and the drive lists what's there.
            var scan = (await Ok<JsonElement>(await owner.PostAsync($"{environment}/storages/Shelf/scan", null))).GetProperty("runId").GetString();
            var scanned = default(JsonElement);
            await WaitForAsync(async () =>
            {
                scanned = await Ok<JsonElement>(await owner.GetAsync($"{environment}/runs/{scan}"));
                return scanned.GetProperty("status").GetString() is not ("Running" or "Queued" or "Pending");
            });
            Assert.True(scanned.GetProperty("status").GetString() == "Completed", scanned.GetRawText());
            Assert.Equal(["invoice.txt", "note.txt", "receipt.txt"], await ShelfAsync());
            HttpResponseMessage? start = null;
            await WaitForAsync(async () =>
            {
                start = await owner.PostAsync($"{environment}/app/start", null);
                return start.StatusCode != HttpStatusCode.Conflict;
            });
            await RunSucceedsAsync(owner, id, await Ok<JsonElement>(start!));
            var api = Directory.EnumerateFiles(Path.Combine(app.DataPath, "repos"), "Directory.Build.targets", SearchOption.AllDirectories)
                .Single(f => f.Replace('\\', '/').EndsWith("ShelfMaker.Api/Directory.Build.targets", StringComparison.Ordinal));
            Assert.Contains("<PackageReference Include=\"Acme.Shelf\" VersionOverride=\"1.0.0\" />", await File.ReadAllTextAsync(api, cancel));

            // ---- Administration: who uses it, and it can't be removed while they do ----
            var all = await Ok<JsonElement>(await owner.GetAsync("/api/installed-connectors"));
            Assert.Equal(["shelf-maker"], Assert.Single(all.EnumerateArray()).GetProperty("projects").EnumerateArray().Select(p => p.GetString()));
            Assert.Empty(Assert.Single((await Ok<JsonElement>(await builder.GetAsync("/api/installed-connectors"))).EnumerateArray()).GetProperty("projects").EnumerateArray());
            await Problem(await owner.DeleteAsync("/api/installed-connectors/Acme.Shelf/1.0.0"), 409, "conflict");
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            try { foreach (var file in Directory.EnumerateFiles(work, "*", SearchOption.AllDirectories)) File.SetAttributes(file, FileAttributes.Normal); Directory.Delete(work, recursive: true); }
            catch (Exception e) when (e is IOException or DirectoryNotFoundException or UnauthorizedAccessException) { /* a file still in use; the temp folder is cleaned up later */ }
        }
    }
}
