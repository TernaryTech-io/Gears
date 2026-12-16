using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Ternary.Gears.Cli;
using Ternary.Gears.Connectors.Microsoft365.Testing;
using Ternary.Gears.Licensing;
using Ternary.Gears.Workspaces;
using static Ternary.Gears.Server.Tests.GearsApp;

namespace Ternary.Gears.Server.Tests;

/// <summary>
/// The exit of Connectors-Plan C9 (OneDrive and SharePoint), end to end, against the fake Graph
/// served over HTTP (the connector's own <see cref="FakeMicrosoftGraph"/>, compiled in: the
/// connector itself isn't referenced, so the server loads it only as an installed package):
/// <list type="bullet">
/// <item>the connector is packed from this repository and an administrator installs it from a
/// folder feed; a Builder adds it to a project;</item>
/// <item>an Entra ID app credential tests, the site and folder pickers find the site and its
/// folder, and storages on a SharePoint library's folder and on a user's OneDrive test;</item>
/// <item>the File Explorer works on the library on the server: an upload, a new folder, a rename,
/// a move into the folder, and a move to App files, each in SharePoint;</item>
/// <item>the Worker builds with it and scans the storage, and the drive lists what was in the
/// library before.</item>
/// </list>
/// Real builds and processes; needs a package feed with Ternary.Gears.Core (build/pack-local.ps1,
/// or GEARS_PACKAGE_FEED). Minutes.
/// </summary>
[Trait("Category", "Integration")]
public class Microsoft365ExitTests
{
    [Fact]
    public async Task The_OneDrive_and_SharePoint_connector_is_installed_and_its_storage_works_on_the_server_and_in_the_Worker()
    {
        Assert.SkipUnless(Directory.Exists(PackageFeed) && Directory.EnumerateFiles(PackageFeed, "Ternary.Gears.Core.*.nupkg").Any(),
            "No Ternary.Gears.Core in the package feed: run build/pack-local.ps1 (or set GEARS_PACKAGE_FEED).");
        var cancel = TestContext.Current.CancellationToken;
        var work = Path.Combine(Path.GetTempPath(), "ternary-gears-m365", Guid.NewGuid().ToString("N"));
        var feed = Path.Combine(work, "feed");
        Directory.CreateDirectory(feed);
        await using var host = new HandlerHost<FakeMicrosoftGraph>(new FakeMicrosoftGraph());
        await host.StartAsync();
        var graph = host.Handler.AddApp("gears-app", "s3cret");
        var team = graph.AddSite("Team");
        var documents = graph.Documents(team);
        var gears = graph.AddFolder(graph.Root(documents), "Gears");
        graph.AddFile(gears, "contract.pdf", "%PDF a contract"u8.ToArray(), "application/pdf");
        graph.AddFile(gears, "Plan.docx", "a plan"u8.ToArray());
        graph.AddFile(graph.Root(documents), "elsewhere.txt", "not in the storage"u8.ToArray(), "text/plain");
        var sam = graph.AddUser("sam@contoso.test");
        graph.AddFile(graph.Root(sam), "sam.txt", "Sam's"u8.ToArray());
        try
        {
            using var app = new GearsApp(Edition.Enterprise);
            var owner = await app.ActivateAsync();
            var id = (await Ok<JsonElement>(await owner.PostAsJsonAsync("/api/projects", new { name = "Team Docs", provider = "Sqlite" }, Json))).GetProperty("id").GetString()!;
            await SaveModelAsync(owner, id, new { models = new[] { new { name = "Note", properties = new[] { new { name = "Text", type = "String", maxLength = 100 } } } } });
            var environment = $"/api/projects/{id}/environments/development";

            // ---- The connector, packed from this repository at a version of its own (NuGet keeps what it restored by version) ----
            var core = app.Services.GetRequiredService<ProjectWorkspace>().CoreVersion();
            var version = $"{core}-c9.{DateTime.UtcNow:yyyyMMddHHmmss}";
            var packed = await Processes.RunAsync("dotnet", ["pack", Path.Combine(GearsRoot, "src", "Ternary.Gears.Connectors.Microsoft365"), "-c", "Release", "-o", feed,
                $"-p:Version={version}", "-nologo"], GearsRoot, token: cancel);
            Assert.True(packed.Succeeded, packed.Text);

            // ---- An administrator installs it; a Builder adds it to the project ----
            await Ok<JsonElement>(await owner.PutAsJsonAsync("/api/package-feeds", new { feeds = new[] { new { name = "local", source = feed }, new { name = "nuget.org", source = "https://api.nuget.org/v3/index.json" } } }, Json));
            var installed = await Ok<JsonElement>(await owner.PostAsJsonAsync("/api/installed-connectors", new { id = "Ternary.Gears.Connectors.Microsoft365" }, Json));
            Assert.Equal(version, installed.GetProperty("package").GetProperty("version").GetString());
            var provides = installed.GetProperty("connector");
            Assert.Equal("microsoft-365", provides.GetProperty("key").GetString());
            Assert.Equal(["Microsoft365"], provides.GetProperty("storages").EnumerateArray().Select(s => s.GetProperty("kind").GetString()));
            var builder = await MemberAsync(app, owner, id, "builder@example.com", "Builder");
            await Ok<JsonElement>(await builder.PostAsJsonAsync($"/api/projects/{id}/installed-connectors", new { id = "Ternary.Gears.Connectors.Microsoft365" }, Json));

            // ---- An Entra ID app: its test, and the site and folder pickers, run on the server ----
            await Ok<JsonElement>(await owner.PutAsJsonAsync($"{environment}/vault/Microsoft/credential", new
            {
                shape = "microsoft-app",
                fields = new { tenant = FakeMicrosoftGraph.Tenant, clientId = "gears-app", clientSecret = "s3cret", loginUrl = host.Address + "/", apiUrl = host.Address + "/v1.0/" }
            }, Json));
            var tested = await Ok<JsonElement>(await owner.PostAsync($"{environment}/vault/Microsoft/credential/test", null));
            Assert.True(tested.GetProperty("succeeded").GetBoolean(), tested.GetProperty("message").GetString());
            Assert.Equal("Signed in to tenant fake-tenant; it finds 1 SharePoint site.", tested.GetProperty("message").GetString());
            var sites = await Ok<JsonElement>(await owner.PostAsJsonAsync($"{environment}/connectors/options/microsoft-365.sites", new { settings = new { credential = "Microsoft" } }, Json));
            Assert.Equal([(team, "Team")], sites.GetProperty("items").EnumerateArray().Select(i => (i.GetProperty("value").GetString(), i.GetProperty("label").GetString())));
            var folders = await Ok<JsonElement>(await owner.PostAsJsonAsync($"{environment}/connectors/options/microsoft-365.folders",
                new { settings = new { credential = "Microsoft", where = "SharePoint", site = team } }, Json));
            Assert.Equal([(gears, "/Gears")], folders.GetProperty("items").EnumerateArray().Select(i => (i.GetProperty("value").GetString(), i.GetProperty("description").GetString())));

            // ---- Storages on the library's Gears folder, and on Sam's OneDrive ----
            await Ok<JsonElement>(await owner.PostAsJsonAsync($"/api/projects/{id}/storages", new { name = "Team", kind = "Microsoft365", credential = "Microsoft" }, Json));
            await Ok<JsonElement>(await owner.PutAsJsonAsync($"{environment}/storages/Team/location", new { settings = new { where = "SharePoint", site = team, folder = gears } }, Json));
            var storageTest = await Ok<JsonElement>(await owner.PostAsync($"{environment}/storages/Team/test", null));
            Assert.True(storageTest.GetProperty("succeeded").GetBoolean(), storageTest.GetProperty("message").GetString());
            Assert.Equal("It's reachable: 2 items at the top.", storageTest.GetProperty("message").GetString());
            await Ok<JsonElement>(await owner.PostAsJsonAsync($"/api/projects/{id}/storages", new { name = "Sam", kind = "Microsoft365", credential = "Microsoft" }, Json));
            await Ok<JsonElement>(await owner.PutAsJsonAsync($"{environment}/storages/Sam/location", new { settings = new { where = "OneDrive", user = "sam@contoso.test" } }, Json));
            var samTest = await Ok<JsonElement>(await owner.PostAsync($"{environment}/storages/Sam/test", null));
            Assert.Equal("It's reachable: 1 item at the top.", samTest.GetProperty("message").GetString());

            // ---- The File Explorer, on the server: each change is made in SharePoint ----
            var explorer = $"{environment}/explorer";
            var listed = Assert.Single((await Ok<JsonElement>(await owner.GetAsync($"{explorer}/drives"))).EnumerateArray(), d => d.GetProperty("id").GetString() == "Team");
            Assert.False(listed.TryGetProperty("unavailable", out var why) && why.ValueKind == JsonValueKind.String, why.ToString());
            var note = (await Ok<JsonElement>(await owner.PostAsync($"{environment}/files?fileName=note.txt&storage=Team", new ByteArrayContent("a note"u8.ToArray())))).GetProperty("id").GetString()!;
            FakeGraphItem InGears(string name) => Assert.Single(graph.Children(gears), i => i.Name == name);
            Assert.Equal("a note", System.Text.Encoding.UTF8.GetString(InGears("note.txt").Content!));
            var reports = (await Ok<JsonElement>(await owner.PostAsJsonAsync($"{explorer}/folders", new { drive = "Team", name = "Reports" }, Json))).GetProperty("id").GetString()!;
            var reportsFolder = InGears("Reports");
            Assert.True(reportsFolder.IsFolder);
            await Ok<JsonElement>(await owner.PutAsJsonAsync($"{explorer}/items/{note}/name", new { name = "memo.txt" }, Json));
            var memo = InGears("memo.txt");
            Assert.Equal(System.Net.HttpStatusCode.NoContent, (await owner.PostAsJsonAsync($"{explorer}/move", new { items = new[] { note }, folder = reports }, Json)).StatusCode);
            Assert.Equal(reportsFolder.Id, graph.Item(memo.Id)!.ParentId);
            var transferred = await Ok<JsonElement>(await owner.PostAsJsonAsync($"{explorer}/transfer", new { item = note, drive = "", folder = (string?)null }, Json));
            Assert.Equal(note, transferred.GetProperty("id").GetString());
            Assert.True(graph.Item(memo.Id) is null or { Recycled: true });
            Assert.Equal("a note", await owner.GetStringAsync($"{environment}/files/{note}/content", cancel));

            // ---- The Worker builds with it, and scans what was in the library already ----
            await RunSucceedsAsync(owner, id, await Ok<JsonElement>(await owner.PostAsync($"{environment}/worker/start", null)));
            var worker = default(JsonElement);
            await WaitForAsync(async () =>
            {
                worker = await Ok<JsonElement>(await owner.GetAsync($"{environment}/worker"));
                return worker.GetProperty("status").GetString() is not ("Starting" or "Building" or "Queued");
            });
            Assert.True(worker.GetProperty("status").GetString() == "Running", worker.GetRawText());
            var scan = (await Ok<JsonElement>(await owner.PostAsync($"{environment}/storages/Team/scan", null))).GetProperty("runId").GetString();
            var scanned = default(JsonElement);
            await WaitForAsync(async () =>
            {
                scanned = await Ok<JsonElement>(await owner.GetAsync($"{environment}/runs/{scan}"));
                return scanned.GetProperty("status").GetString() is not ("Running" or "Queued" or "Pending");
            });
            Assert.True(scanned.GetProperty("status").GetString() == "Completed", scanned.GetRawText());
            var names = (await Ok<JsonElement>(await owner.GetAsync($"{explorer}/list?drive=Team"))).GetProperty("items")
                .EnumerateArray().Select(i => i.GetProperty("name").GetString()).Order(StringComparer.Ordinal).ToList();
            Assert.Equal(["Plan.docx", "Reports", "contract.pdf"], names);

            // ---- Administration: it's in use ----
            var all = await Ok<JsonElement>(await owner.GetAsync("/api/installed-connectors"));
            Assert.Equal(["team-docs"], Assert.Single(all.EnumerateArray()).GetProperty("projects").EnumerateArray().Select(p => p.GetString()));
        }
        finally
        {
            try { foreach (var file in Directory.EnumerateFiles(work, "*", SearchOption.AllDirectories)) File.SetAttributes(file, FileAttributes.Normal); Directory.Delete(work, recursive: true); }
            catch (Exception e) when (e is IOException or DirectoryNotFoundException or UnauthorizedAccessException) { /* a file still in use; the temp folder is cleaned up later */ }
        }
    }
}
