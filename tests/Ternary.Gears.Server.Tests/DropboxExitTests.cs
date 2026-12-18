using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Ternary.Gears.Cli;
using Ternary.Gears.Connectors.Dropbox.Testing;
using Ternary.Gears.Licensing;
using Ternary.Gears.Workspaces;
using static Ternary.Gears.Server.Tests.GearsApp;

namespace Ternary.Gears.Server.Tests;

/// <summary>
/// The exit of Connectors-Plan C11 (Dropbox), end to end, against the fake Dropbox served over
/// HTTP (the connector's own <see cref="FakeDropbox"/>, compiled in: the connector itself isn't
/// referenced, so the server loads it only as an installed package):
/// <list type="bullet">
/// <item>the connector is packed from this repository and an administrator installs it from a
/// folder feed; a Builder adds it to a project;</item>
/// <item>a Dropbox sign-in connects (with PKCE, and a refresh token) and tests, the folder picker
/// finds the folder, and a storage on it tests;</item>
/// <item>the File Explorer works on the folder on the server: an upload, a new folder, a rename,
/// a move into the folder, and a move to App files, each in Dropbox;</item>
/// <item>the Worker builds with it and scans the storage, and the drive lists what was in the
/// folder before.</item>
/// </list>
/// Real builds and processes; needs a package feed with Ternary.Gears.Core (build/pack-local.ps1,
/// or GEARS_PACKAGE_FEED). Minutes.
/// </summary>
[Trait("Category", "Integration")]
public class DropboxExitTests
{
    [Fact]
    public async Task The_Dropbox_connector_is_installed_and_its_storage_works_on_the_server_and_in_the_Worker()
    {
        Assert.SkipUnless(Directory.Exists(PackageFeed) && Directory.EnumerateFiles(PackageFeed, "Ternary.Gears.Core.*.nupkg").Any(),
            "No Ternary.Gears.Core in the package feed: run build/pack-local.ps1 (or set GEARS_PACKAGE_FEED).");
        var cancel = TestContext.Current.CancellationToken;
        var work = Path.Combine(Path.GetTempPath(), "ternary-gears-dropbox", Guid.NewGuid().ToString("N"));
        var feed = Path.Combine(work, "feed");
        Directory.CreateDirectory(feed);
        await using var host = new HandlerHost<FakeDropbox>(new FakeDropbox());
        await host.StartAsync();
        var dropbox = host.Handler;
        var pat = dropbox.AddAccount("pat@example.test", "Pat");
        var space = dropbox.Home(pat);
        dropbox.SignsInAs = pat;
        var gears = dropbox.AddFolder(space, "/Gears");
        dropbox.AddFile(space, "/Gears/contract.pdf", "%PDF a contract"u8.ToArray());
        dropbox.AddFile(space, "/Gears/Plan.docx", "a plan"u8.ToArray());
        dropbox.AddFile(space, "/elsewhere.txt", "not in the storage"u8.ToArray());
        try
        {
            using var app = new GearsApp(Edition.Enterprise);
            var owner = await app.ActivateAsync();
            var id = (await Ok<JsonElement>(await owner.PostAsJsonAsync("/api/projects", new { name = "Team Docs", provider = "Sqlite" }, Json))).GetProperty("id").GetString()!;
            await SaveModelAsync(owner, id, new { models = new[] { new { name = "Note", properties = new[] { new { name = "Text", type = "String", maxLength = 100 } } } } });
            var environment = $"/api/projects/{id}/environments/development";

            // ---- The connector, packed from this repository at a version of its own (NuGet keeps what it restored by version) ----
            var core = app.Services.GetRequiredService<ProjectWorkspace>().CoreVersion();
            var version = $"{core}-c11.{DateTime.UtcNow:yyyyMMddHHmmss}";
            var packed = await Processes.RunAsync("dotnet", ["pack", Path.Combine(GearsRoot, "src", "Ternary.Gears.Connectors.Dropbox"), "-c", "Release", "-o", feed,
                $"-p:Version={version}", "-nologo"], GearsRoot, token: cancel);
            Assert.True(packed.Succeeded, packed.Text);

            // ---- An administrator installs it; a Builder adds it to the project ----
            await Ok<JsonElement>(await owner.PutAsJsonAsync("/api/package-feeds", new { feeds = new[] { new { name = "local", source = feed }, new { name = "nuget.org", source = "https://api.nuget.org/v3/index.json" } } }, Json));
            var installed = await Ok<JsonElement>(await owner.PostAsJsonAsync("/api/installed-connectors", new { id = "Ternary.Gears.Connectors.Dropbox" }, Json));
            Assert.Equal(version, installed.GetProperty("package").GetProperty("version").GetString());
            var provides = installed.GetProperty("connector");
            Assert.Equal("dropbox", provides.GetProperty("key").GetString());
            Assert.Equal(["Dropbox"], provides.GetProperty("storages").EnumerateArray().Select(s => s.GetProperty("kind").GetString()));
            var builder = await MemberAsync(app, owner, id, "builder@example.com", "Builder");
            await Ok<JsonElement>(await builder.PostAsJsonAsync($"/api/projects/{id}/installed-connectors", new { id = "Ternary.Gears.Connectors.Dropbox" }, Json));

            // ---- A Dropbox sign-in: connected, with PKCE and a refresh token; its test and the folder picker run on the server ----
            var credential = $"{environment}/vault/Dropbox/credential";
            await Ok<JsonElement>(await owner.PutAsJsonAsync(credential, new
            {
                shape = "dropbox-sign-in",
                fields = new
                {
                    clientId = "app-key", authorizeUrl = host.Address + "/oauth2/authorize", tokenUrl = host.Address + "/oauth2/token",
                    apiUrl = host.Address + "/2/", contentUrl = host.Address + "/2/"
                }
            }, Json));
            var start = await Ok<JsonElement>(await owner.PostAsync($"{credential}/connect", null));
            using (var browser = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false }))
            {
                var signIn = await browser.GetAsync(start.GetProperty("url").GetString(), cancel);
                Assert.Equal(HttpStatusCode.Redirect, signIn.StatusCode);
                Assert.Contains("<h1>Connected</h1>", await (await app.CreateClient().GetAsync(signIn.Headers.Location!.PathAndQuery, cancel)).Content.ReadAsStringAsync(cancel));
            }
            var connected = (await Ok<JsonElement>(await owner.GetAsync(credential))).GetProperty("signIn");
            Assert.True(connected.GetProperty("canRefresh").GetBoolean());
            Assert.Equal("authorization_code", dropbox.LastTokenRequest!["grant_type"]);
            Assert.False(string.IsNullOrEmpty(dropbox.LastTokenRequest!["code_verifier"]));
            var tested = await Ok<JsonElement>(await owner.PostAsync($"{credential}/test", null));
            Assert.True(tested.GetProperty("succeeded").GetBoolean(), tested.GetProperty("message").GetString());
            Assert.Equal("Signed in as pat@example.test; their Dropbox has 2 items at the top.", tested.GetProperty("message").GetString());
            var folders = await Ok<JsonElement>(await owner.PostAsJsonAsync($"{environment}/connectors/options/dropbox.folders", new { settings = new { credential = "Dropbox" } }, Json));
            Assert.Equal([(gears, "/Gears")], folders.GetProperty("items").EnumerateArray().Select(i => (i.GetProperty("value").GetString(), i.GetProperty("description").GetString())));

            // ---- A storage on the Gears folder ----
            await Ok<JsonElement>(await owner.PostAsJsonAsync($"/api/projects/{id}/storages", new { name = "Team", kind = "Dropbox", credential = "Dropbox" }, Json));
            await Ok<JsonElement>(await owner.PutAsJsonAsync($"{environment}/storages/Team/location", new { settings = new { folder = gears } }, Json));
            var storageTest = await Ok<JsonElement>(await owner.PostAsync($"{environment}/storages/Team/test", null));
            Assert.True(storageTest.GetProperty("succeeded").GetBoolean(), storageTest.GetProperty("message").GetString());
            Assert.Equal("It's reachable: 2 items at the top.", storageTest.GetProperty("message").GetString());

            // ---- The File Explorer, on the server: each change is made in Dropbox ----
            var explorer = $"{environment}/explorer";
            var listed = Assert.Single((await Ok<JsonElement>(await owner.GetAsync($"{explorer}/drives"))).EnumerateArray(), d => d.GetProperty("id").GetString() == "Team");
            Assert.False(listed.TryGetProperty("unavailable", out var why) && why.ValueKind == JsonValueKind.String, why.ToString());
            var note = (await Ok<JsonElement>(await owner.PostAsync($"{environment}/files?fileName=note.txt&storage=Team", new ByteArrayContent("a note"u8.ToArray())))).GetProperty("id").GetString()!;
            FakeDropboxItem InGears(string name) => Assert.Single(dropbox.Children(space, "/Gears"), i => i.Name == name);
            Assert.Equal("a note", System.Text.Encoding.UTF8.GetString(InGears("note.txt").Content!));
            var reports = (await Ok<JsonElement>(await owner.PostAsJsonAsync($"{explorer}/folders", new { drive = "Team", name = "Reports" }, Json))).GetProperty("id").GetString()!;
            var reportsFolder = InGears("Reports");
            Assert.True(reportsFolder.IsFolder);
            await Ok<JsonElement>(await owner.PutAsJsonAsync($"{explorer}/items/{note}/name", new { name = "memo.txt" }, Json));
            var memo = InGears("memo.txt");
            Assert.Equal(System.Net.HttpStatusCode.NoContent, (await owner.PostAsJsonAsync($"{explorer}/move", new { items = new[] { note }, folder = reports }, Json)).StatusCode);
            Assert.Equal("/Gears/Reports/memo.txt", dropbox.Item(memo.Id)!.Path);
            var transferred = await Ok<JsonElement>(await owner.PostAsJsonAsync($"{explorer}/transfer", new { item = note, drive = "", folder = (string?)null }, Json));
            Assert.Equal(note, transferred.GetProperty("id").GetString());
            Assert.True(dropbox.Item(memo.Id) is null or { Deleted: true });
            Assert.Equal("a note", await owner.GetStringAsync($"{environment}/files/{note}/content", cancel));

            // ---- The Worker builds with it, and scans what was in the folder already ----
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
