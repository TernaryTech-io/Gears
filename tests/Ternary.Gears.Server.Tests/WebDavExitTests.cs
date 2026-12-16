using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using DotNet.Testcontainers.Builders;
using Ternary.Gears.Connectors.WebDav;
using Ternary.Gears.Licensing;
using static Ternary.Gears.Server.Tests.GearsApp;

namespace Ternary.Gears.Server.Tests;

/// <summary>
/// The exit of Connectors-Plan C8's WebDAV step, end to end on SQLite against Apache's
/// <c>mod_dav</c> (the httpd image):
/// <list type="bullet">
/// <item>a WebDAV password in the Vault passes its test;</item>
/// <item>a WebDAV storage on a folder passes its test, and the folder picker lists it;</item>
/// <item>the File Explorer, on the server, uploads, makes a folder, renames and moves there;</item>
/// <item>the Worker builds with the shipped connector and its Index pipeline scans what was on
/// the server already.</item>
/// </list>
/// Real builds and a running Worker; needs the package feed (build/pack-local.ps1). Minutes.
/// </summary>
[Trait("Category", "Integration")]
public class WebDavExitTests
{
    private const string Config = """
        LoadModule dav_module modules/mod_dav.so
        LoadModule dav_fs_module modules/mod_dav_fs.so
        DavLockDB /usr/local/apache2/var/DavLock
        Alias /dav /usr/local/apache2/dav
        <Directory /usr/local/apache2/dav>
            Dav On
            Options None
            AllowOverride None
            AuthType Basic
            AuthName "Gears tests"
            AuthUserFile /usr/local/apache2/user.passwd
            Require valid-user
        </Directory>
        """;

    private static WebDavBasicCredentials? _server;
    private static string? _whyNot;
    private static readonly SemaphoreSlim Starting = new(1, 1);

    [Fact]
    public async Task A_webdav_folder_is_browsed_and_scanned_with_a_vault_password()
    {
        Assert.SkipUnless(Directory.Exists(PackageFeed) && Directory.EnumerateFiles(PackageFeed, "Ternary.Gears.Connectors.WebDav.*.nupkg").Any(),
            "No Ternary.Gears.Connectors.WebDav in the package feed: run build/pack-local.ps1 (or set GEARS_PACKAGE_FEED).");
        var server = await ServerAsync();
        var token = TestContext.Current.CancellationToken;
        var folder = $"gears-exit-{Guid.NewGuid():N}"[..20];

        // What's on the server before Gears looks: a folder, with a report in a folder of its own.
        using var outside = new WebDavStorageProvider(server, new WebDavLocation { Folder = folder, CreateFolder = true });
        var reports = await outside.CreateFolderAsync(null, "Reports", token);
        await outside.WriteAsync(reports.Id, "q1.txt", new MemoryStream("the first quarter"u8.ToArray()), null, token);
        await outside.WriteAsync(null, "notes.txt", new MemoryStream("some notes"u8.ToArray()), null, token);
        try
        {
            using var app = new GearsApp(Edition.Enterprise);
            var owner = await app.ActivateAsync();
            var id = (await Ok<JsonElement>(await owner.PostAsJsonAsync("/api/projects", new { name = "Shared Files", provider = "Sqlite" }, Json))).GetProperty("id").GetString()!;
            await SaveModelAsync(owner, id, new { models = new[] { new { name = "Note", properties = new[] { new { name = "Text", type = "String", maxLength = 100 } } } } });
            var env = $"/api/projects/{id}/environments/development";

            // ---- The password, which its test signs in with ----
            await Ok<JsonElement>(await owner.PutAsJsonAsync($"{env}/vault/Files/credential",
                new { shape = "webdav-basic", fields = new { address = server.Address, user = server.User, password = server.Password } }, Json));
            var tested = await Ok<JsonElement>(await owner.PostAsync($"{env}/vault/Files/credential/test", null));
            Assert.True(tested.GetProperty("succeeded").GetBoolean(), tested.GetProperty("message").GetString());

            // ---- A storage on the folder, which the picker lists ----
            var picked = await Ok<JsonElement>(await owner.PostAsJsonAsync($"{env}/connectors/options/webdav.folders",
                new { settings = new { credential = "Files" }, filter = folder[..^4] }, Json));
            Assert.Contains(picked.GetProperty("items").EnumerateArray(), i => i.GetProperty("value").GetString() == folder);
            await Ok<JsonElement>(await owner.PostAsJsonAsync($"/api/projects/{id}/storages", new { name = "Files", kind = "WebDav", credential = "Files" }, Json));
            await Ok<JsonElement>(await owner.PutAsJsonAsync($"{env}/storages/Files/location", new { settings = new { folder } }, Json));
            var storageTest = await Ok<JsonElement>(await owner.PostAsync($"{env}/storages/Files/test", null));
            Assert.True(storageTest.GetProperty("succeeded").GetBoolean(), storageTest.GetProperty("message").GetString());
            Assert.Equal("It's reachable: 2 items at the top.", storageTest.GetProperty("message").GetString());

            // ---- The File Explorer, on the server: each change is made on the server ----
            var explorer = $"{env}/explorer";
            var listed = Assert.Single((await Ok<JsonElement>(await owner.GetAsync($"{explorer}/drives"))).EnumerateArray(), d => d.GetProperty("id").GetString() == "Files");
            Assert.False(listed.TryGetProperty("unavailable", out var why) && why.ValueKind == JsonValueKind.String, why.ToString());
            var memo = (await Ok<JsonElement>(await owner.PostAsync($"{env}/files?fileName=memo.txt&storage=Files", new ByteArrayContent("a memo"u8.ToArray())))).GetProperty("id").GetString()!;
            Assert.Equal("a memo", Encoding.UTF8.GetString(await ReadAsync(outside, "/memo.txt")));
            var archive = (await Ok<JsonElement>(await owner.PostAsJsonAsync($"{explorer}/folders", new { drive = "Files", name = "Archive" }, Json))).GetProperty("id").GetString()!;
            Assert.True((await outside.GetAsync("/Archive", token))!.IsFolder);
            await Ok<JsonElement>(await owner.PutAsJsonAsync($"{explorer}/items/{memo}/name", new { name = "minutes.txt" }, Json));
            Assert.Null(await outside.GetAsync("/memo.txt", token));
            Assert.Equal(System.Net.HttpStatusCode.NoContent, (await owner.PostAsJsonAsync($"{explorer}/move", new { items = new[] { memo }, folder = archive }, Json)).StatusCode);
            Assert.Equal("a memo", Encoding.UTF8.GetString(await ReadAsync(outside, "/Archive/minutes.txt")));

            // ---- The Worker builds with the shipped connector, and scans what was on the server already ----
            await RunSucceedsAsync(owner, id, await Ok<JsonElement>(await owner.PostAsync($"{env}/worker/start", null)));
            var worker = default(JsonElement);
            await WaitForAsync(async () =>
            {
                worker = await Ok<JsonElement>(await owner.GetAsync($"{env}/worker"));
                return worker.GetProperty("status").GetString() is not ("Starting" or "Building" or "Queued");
            });
            Assert.True(worker.GetProperty("status").GetString() == "Running", worker.GetRawText());
            var scan = (await Ok<JsonElement>(await owner.PostAsync($"{env}/storages/Files/scan", null))).GetProperty("runId").GetString();
            var scanned = default(JsonElement);
            await WaitForAsync(async () =>
            {
                scanned = await Ok<JsonElement>(await owner.GetAsync($"{env}/runs/{scan}"));
                return scanned.GetProperty("status").GetString() is not ("Running" or "Queued" or "Pending");
            });
            Assert.True(scanned.GetProperty("status").GetString() == "Completed", scanned.GetRawText());
            var files = (await Ok<JsonElement>(await owner.GetAsync($"{env}/files"))).EnumerateArray()
                .Where(f => f.GetProperty("storage").ValueKind == JsonValueKind.String)
                .Select(f => f.GetProperty("path").GetString()).Order(StringComparer.Ordinal).ToList();
            Assert.Equal(["/Archive/minutes.txt", "/Reports/q1.txt", "/notes.txt"], files);
            await Ok<JsonElement>(await owner.PostAsync($"{env}/worker/stop", null));
        }
        finally
        {
            using var root = new WebDavStorageProvider(server, new WebDavLocation());
            if (await root.GetAsync("/" + folder) is { } made)
                await root.DeleteAsync(made);
        }
    }

    private static async Task<byte[]> ReadAsync(WebDavStorageProvider storage, string id)
    {
        var entry = await storage.GetAsync(id, TestContext.Current.CancellationToken) ?? throw new InvalidOperationException($"{id} isn't on the server.");
        await using var stream = await storage.OpenReadAsync(entry, null, TestContext.Current.CancellationToken);
        using var copy = new MemoryStream();
        await stream.CopyToAsync(copy, TestContext.Current.CancellationToken);
        return copy.ToArray();
    }

    /// <summary>The WebDAV server: an Apache container started once for the run (skipping when there's no Docker).</summary>
    private static async Task<WebDavBasicCredentials> ServerAsync()
    {
        await Starting.WaitAsync();
        try
        {
            _server ??= await StartAsync();
        }
        finally
        {
            Starting.Release();
        }
        Assert.SkipWhen(_server is null, $"No WebDAV server: {_whyNot}");
        return _server!;
    }

    private static async Task<WebDavBasicCredentials?> StartAsync()
    {
        try
        {
            var container = new ContainerBuilder()
                .WithImage("httpd:2.4@sha256:9cf7522cf82993ba13c53f0a81ff3b4fff5ae2a7e50daaa95421fbf13f8ec82f")
                .WithResourceMapping(Encoding.ASCII.GetBytes(Config.Replace("\r\n", "\n") + "\n"), "/usr/local/apache2/conf/dav.conf")
                .WithEntrypoint("sh", "-c")
                .WithCommand("echo 'Include conf/dav.conf' >> conf/httpd.conf && mkdir -p var dav && chown www-data var dav "
                    + "&& htpasswd -cb user.passwd gears gears-test-secret && exec httpd-foreground")
                .WithPortBinding(80, assignRandomHostPort: true)
                .WithWaitStrategy(Wait.ForUnixContainer().UntilInternalTcpPortIsAvailable(80))
                .Build();
            await container.StartAsync();
            var credentials = new WebDavBasicCredentials { Address = $"http://{container.Hostname}:{container.GetMappedPublicPort(80)}/dav/", User = "gears", Password = "gears-test-secret" };
            for (var tries = 0; ; tries++)
            {
                var test = await new WebDavCredentialTest().TestAsync(credentials, null!, CancellationToken.None);
                if (test.Succeeded)
                    return credentials;
                if (tries >= 40)
                    throw new InvalidOperationException(test.Message);
                await Task.Delay(500);
            }
        }
        catch (Exception e)
        {
            _whyNot = e.Message;
            return null;
        }
    }
}
