using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Ternary.Gears.Cli;
using Ternary.Gears.Connectors.GoogleDrive.Testing;
using Ternary.Gears.Licensing;
using Ternary.Gears.Workspaces;
using static Ternary.Gears.Server.Tests.GearsApp;

namespace Ternary.Gears.Server.Tests;

/// <summary>
/// The exit of Connectors-Plan C6 (Google Drive), end to end, against the fake Drive served over
/// HTTP (the connector's own <see cref="FakeGoogleDrive"/>, compiled in: the connector itself
/// isn't referenced, so the server loads it only as an installed package):
/// <list type="bullet">
/// <item>the connector is packed from this repository and an administrator installs it from a
/// folder feed; a Builder adds it to a project;</item>
/// <item>a service account credential tests, the drive picker lists the shared drive, and a Google
/// Drive storage on a folder of it tests;</item>
/// <item>the File Explorer works on it on the server: an upload, a new folder, a rename, a move
/// into the folder, and a move to App files, each in Drive;</item>
/// <item>the Worker builds with it and scans the storage, and the drive lists what was in Drive
/// before (a Google Doc among it).</item>
/// </list>
/// Real builds and processes; needs a package feed with Ternary.Gears.Core (build/pack-local.ps1,
/// or GEARS_PACKAGE_FEED). Minutes.
/// </summary>
[Trait("Category", "Integration")]
public class GoogleDriveExitTests
{
    /// <summary>The fake Drive on a port of its own: requests are passed to it as they come.</summary>
    private sealed class DriveHost : IAsyncDisposable
    {
        private readonly WebApplication _app;
        private readonly HttpMessageInvoker _invoker;

        public FakeGoogleDrive Drive { get; } = new();
        public string Address { get; private set; } = "";

        public DriveHost()
        {
            _invoker = new HttpMessageInvoker(Drive, disposeHandler: false);
            var builder = WebApplication.CreateSlimBuilder();
            builder.WebHost.UseUrls("http://127.0.0.1:0");
            _app = builder.Build();
            _app.Run(ForwardAsync);
        }

        private async Task ForwardAsync(HttpContext context)
        {
            var incoming = context.Request;
            using var body = new MemoryStream();
            await incoming.Body.CopyToAsync(body, context.RequestAborted);
            using var request = new HttpRequestMessage(new HttpMethod(incoming.Method), new Uri($"{Address}{incoming.Path}{incoming.QueryString}"));
            if (incoming.Method is "POST" or "PUT" or "PATCH")
                request.Content = new ByteArrayContent(body.ToArray());
            foreach (var (name, values) in incoming.Headers)
                if (!request.Headers.TryAddWithoutValidation(name, (IEnumerable<string?>)values) && request.Content != null)
                    request.Content.Headers.TryAddWithoutValidation(name, (IEnumerable<string?>)values);
            using var response = await _invoker.SendAsync(request, context.RequestAborted);
            context.Response.StatusCode = (int)response.StatusCode;
            foreach (var (name, values) in response.Headers.Concat(response.Content.Headers))
                if (!name.Equals("Transfer-Encoding", StringComparison.OrdinalIgnoreCase))
                    context.Response.Headers[name] = values.ToArray();
            await response.Content.CopyToAsync(context.Response.Body, context.RequestAborted);
        }

        public async Task StartAsync()
        {
            await _app.StartAsync();
            Address = _app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.First().TrimEnd('/');
        }

        public async ValueTask DisposeAsync()
        {
            await _app.DisposeAsync();
            _invoker.Dispose();
            Drive.Dispose();
        }
    }

    [Fact]
    public async Task The_Google_Drive_connector_is_installed_and_its_storage_works_on_the_server_and_in_the_Worker()
    {
        Assert.SkipUnless(Directory.Exists(PackageFeed) && Directory.EnumerateFiles(PackageFeed, "Ternary.Gears.Core.*.nupkg").Any(),
            "No Ternary.Gears.Core in the package feed: run build/pack-local.ps1 (or set GEARS_PACKAGE_FEED).");
        var cancel = TestContext.Current.CancellationToken;
        var work = Path.Combine(Path.GetTempPath(), "ternary-gears-drive", Guid.NewGuid().ToString("N"));
        var feed = Path.Combine(work, "feed");
        Directory.CreateDirectory(feed);
        await using var host = new DriveHost();
        await host.StartAsync();
        var drive = host.Drive;
        var team = drive.AddSharedDrive("Team");
        var gears = drive.AddFolder(team, "Gears");
        drive.AddFile(gears, "contract.pdf", "%PDF a contract"u8.ToArray(), "application/pdf");
        drive.AddGoogleFile(gears, "Plan");
        drive.AddFile(team, "elsewhere.txt", "not in the storage"u8.ToArray(), "text/plain");
        try
        {
            using var app = new GearsApp(Edition.Enterprise);
            var owner = await app.ActivateAsync();
            var id = (await Ok<JsonElement>(await owner.PostAsJsonAsync("/api/projects", new { name = "Drive Docs", provider = "Sqlite" }, Json))).GetProperty("id").GetString()!;
            await SaveModelAsync(owner, id, new { models = new[] { new { name = "Note", properties = new[] { new { name = "Text", type = "String", maxLength = 100 } } } } });
            var environment = $"/api/projects/{id}/environments/development";

            // ---- The connector, packed from this repository at a version of its own (NuGet keeps what it restored by version) ----
            var core = app.Services.GetRequiredService<ProjectWorkspace>().CoreVersion();
            var version = $"{core}-c6.{DateTime.UtcNow:yyyyMMddHHmmss}";
            var packed = await Processes.RunAsync("dotnet", ["pack", Path.Combine(GearsRoot, "src", "Ternary.Gears.Connectors.GoogleDrive"), "-c", "Release", "-o", feed,
                $"-p:Version={version}", "-nologo"], GearsRoot, token: cancel);
            Assert.True(packed.Succeeded, packed.Text);

            // ---- An administrator installs it; a Builder adds it to the project ----
            await Ok<JsonElement>(await owner.PutAsJsonAsync("/api/package-feeds", new { feeds = new[] { new { name = "local", source = feed }, new { name = "nuget.org", source = "https://api.nuget.org/v3/index.json" } } }, Json));
            var installed = await Ok<JsonElement>(await owner.PostAsJsonAsync("/api/installed-connectors", new { id = "Ternary.Gears.Connectors.GoogleDrive" }, Json));
            Assert.Equal(version, installed.GetProperty("package").GetProperty("version").GetString());
            var provides = installed.GetProperty("connector");
            Assert.Equal("google-drive", provides.GetProperty("key").GetString());
            Assert.Equal(["GoogleDrive"], provides.GetProperty("storages").EnumerateArray().Select(s => s.GetProperty("kind").GetString()));
            var builder = await MemberAsync(app, owner, id, "builder@example.com", "Builder");
            await Ok<JsonElement>(await builder.PostAsJsonAsync($"/api/projects/{id}/installed-connectors", new { id = "Ternary.Gears.Connectors.GoogleDrive" }, Json));

            // ---- A service account: its test, and the drive picker, run on the server ----
            await Ok<JsonElement>(await owner.PutAsJsonAsync($"{environment}/vault/Google/credential", new
            {
                shape = "google-service-account", fields = new { key = drive.ServiceAccount(tokenUri: $"{host.Address}/token"), apiUrl = host.Address + "/" }
            }, Json));
            var tested = await Ok<JsonElement>(await owner.PostAsync($"{environment}/vault/Google/credential/test", null));
            Assert.True(tested.GetProperty("succeeded").GetBoolean(), tested.GetProperty("message").GetString());
            var drives = await Ok<JsonElement>(await owner.PostAsJsonAsync($"{environment}/connectors/options/google-drive.drives", new { settings = new { credential = "Google" } }, Json));
            Assert.Equal([(team, "Team")], drives.GetProperty("items").EnumerateArray().Select(i => (i.GetProperty("value").GetString(), i.GetProperty("label").GetString())));

            // ---- A storage on the shared drive's Gears folder ----
            await Ok<JsonElement>(await owner.PostAsJsonAsync($"/api/projects/{id}/storages", new { name = "Drive", kind = "GoogleDrive", credential = "Google" }, Json));
            await Ok<JsonElement>(await owner.PutAsJsonAsync($"{environment}/storages/Drive/location", new { settings = new { drive = team, folder = gears } }, Json));
            var storageTest = await Ok<JsonElement>(await owner.PostAsync($"{environment}/storages/Drive/test", null));
            Assert.True(storageTest.GetProperty("succeeded").GetBoolean(), storageTest.GetProperty("message").GetString());
            Assert.Equal("It's reachable: 2 items at the top.", storageTest.GetProperty("message").GetString());

            // ---- The File Explorer, on the server: each change is made in Drive ----
            var explorer = $"{environment}/explorer";
            var listed = Assert.Single((await Ok<JsonElement>(await owner.GetAsync($"{explorer}/drives"))).EnumerateArray(), d => d.GetProperty("id").GetString() == "Drive");
            Assert.False(listed.TryGetProperty("unavailable", out var why) && why.ValueKind == JsonValueKind.String, why.ToString());
            var note = (await Ok<JsonElement>(await owner.PostAsync($"{environment}/files?fileName=note.txt&storage=Drive", new ByteArrayContent("a note"u8.ToArray())))).GetProperty("id").GetString()!;
            FakeDriveFile InGears(string name) => Assert.Single(drive.Children(gears), f => f.Name == name && !f.Trashed);
            Assert.Equal("a note", System.Text.Encoding.UTF8.GetString(InGears("note.txt").Content!));
            var reports = (await Ok<JsonElement>(await owner.PostAsJsonAsync($"{explorer}/folders", new { drive = "Drive", name = "Reports" }, Json))).GetProperty("id").GetString()!;
            var reportsFolder = InGears("Reports");
            Assert.True(reportsFolder.IsFolder);
            await Ok<JsonElement>(await owner.PutAsJsonAsync($"{explorer}/items/{note}/name", new { name = "memo.txt" }, Json));
            var memo = InGears("memo.txt");
            Assert.Equal(System.Net.HttpStatusCode.NoContent, (await owner.PostAsJsonAsync($"{explorer}/move", new { items = new[] { note }, folder = reports }, Json)).StatusCode);
            Assert.Equal([reportsFolder.Id], drive.File(memo.Id)!.Parents);
            var transferred = await Ok<JsonElement>(await owner.PostAsJsonAsync($"{explorer}/transfer", new { item = note, drive = "", folder = (string?)null }, Json));
            Assert.Equal(note, transferred.GetProperty("id").GetString());
            Assert.True(drive.File(memo.Id) is null or { Trashed: true });
            Assert.Equal("a note", await owner.GetStringAsync($"{environment}/files/{note}/content", cancel));

            // ---- The Worker builds with it, and scans what was in Drive already ----
            await RunSucceedsAsync(owner, id, await Ok<JsonElement>(await owner.PostAsync($"{environment}/worker/start", null)));
            var worker = default(JsonElement);
            await WaitForAsync(async () =>
            {
                worker = await Ok<JsonElement>(await owner.GetAsync($"{environment}/worker"));
                return worker.GetProperty("status").GetString() is not ("Starting" or "Building" or "Queued");
            });
            Assert.True(worker.GetProperty("status").GetString() == "Running", worker.GetRawText());
            var scan = (await Ok<JsonElement>(await owner.PostAsync($"{environment}/storages/Drive/scan", null))).GetProperty("runId").GetString();
            var scanned = default(JsonElement);
            await WaitForAsync(async () =>
            {
                scanned = await Ok<JsonElement>(await owner.GetAsync($"{environment}/runs/{scan}"));
                return scanned.GetProperty("status").GetString() is not ("Running" or "Queued" or "Pending");
            });
            Assert.True(scanned.GetProperty("status").GetString() == "Completed", scanned.GetRawText());
            var names = (await Ok<JsonElement>(await owner.GetAsync($"{explorer}/list?drive=Drive"))).GetProperty("items")
                .EnumerateArray().Select(i => i.GetProperty("name").GetString()).Order(StringComparer.Ordinal).ToList();
            Assert.Equal(["Plan", "Reports", "contract.pdf"], names);

            // ---- Administration: it's in use ----
            var all = await Ok<JsonElement>(await owner.GetAsync("/api/installed-connectors"));
            Assert.Equal(["drive-docs"], Assert.Single(all.EnumerateArray()).GetProperty("projects").EnumerateArray().Select(p => p.GetString()));
        }
        finally
        {
            try { foreach (var file in Directory.EnumerateFiles(work, "*", SearchOption.AllDirectories)) File.SetAttributes(file, FileAttributes.Normal); Directory.Delete(work, recursive: true); }
            catch (Exception e) when (e is IOException or DirectoryNotFoundException or UnauthorizedAccessException) { /* a file still in use; the temp folder is cleaned up later */ }
        }
    }
}
