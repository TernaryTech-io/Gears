using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using DotNet.Testcontainers.Builders;
using Ternary.Gears.Connectors.Sftp;
using Ternary.Gears.Licensing;
using static Ternary.Gears.Server.Tests.GearsApp;

namespace Ternary.Gears.Server.Tests;

/// <summary>
/// The exit of Connectors-Plan C8's SFTP step, end to end on SQLite against an OpenSSH container
/// (atmoz/sftp):
/// <list type="bullet">
/// <item>an SFTP password in the Vault, saved with no host key: its test signs in and gives the
/// server's host key, which saving again pins;</item>
/// <item>an SFTP storage on a folder passes its test, and the folder picker lists it;</item>
/// <item>the File Explorer, on the server, uploads, makes a folder, renames and moves there;</item>
/// <item>the Worker builds with the shipped connector and its Index pipeline scans what was on
/// the server already.</item>
/// </list>
/// Real builds and a running Worker; needs the package feed (build/pack-local.ps1). Minutes.
/// </summary>
[Trait("Category", "Integration")]
public class SftpExitTests
{
    private const string Writable = "upload";
    private static SftpPasswordCredentials? _server;
    private static string? _whyNot;
    private static readonly SemaphoreSlim Starting = new(1, 1);

    [Fact]
    public async Task An_sftp_folder_is_browsed_and_scanned_with_a_vault_password_and_a_pinned_host_key()
    {
        Assert.SkipUnless(Directory.Exists(PackageFeed) && Directory.EnumerateFiles(PackageFeed, "Ternary.Gears.Connectors.Sftp.*.nupkg").Any(),
            "No Ternary.Gears.Connectors.Sftp in the package feed: run build/pack-local.ps1 (or set GEARS_PACKAGE_FEED).");
        var server = await ServerAsync();
        var token = TestContext.Current.CancellationToken;
        var folder = $"{Writable}/gears-exit-{Guid.NewGuid():N}"[..(Writable.Length + 21)];

        // What's on the server before Gears looks: a folder, with a report in a folder of its own.
        using var outside = new SftpStorageProvider(server, new SftpLocation { Folder = folder, CreateFolder = true });
        var reports = await outside.CreateFolderAsync(null, "Reports", token);
        await outside.WriteAsync(reports.Id, "q1.txt", new MemoryStream("the first quarter"u8.ToArray()), null, token);
        await outside.WriteAsync(null, "notes.txt", new MemoryStream("some notes"u8.ToArray()), null, token);
        try
        {
            using var app = new GearsApp(Edition.Enterprise);
            var owner = await app.ActivateAsync();
            var id = (await Ok<JsonElement>(await owner.PostAsJsonAsync("/api/projects", new { name = "Secure Files", provider = "Sqlite" }, Json))).GetProperty("id").GetString()!;
            await SaveModelAsync(owner, id, new { models = new[] { new { name = "Note", properties = new[] { new { name = "Text", type = "String", maxLength = 100 } } } } });
            var env = $"/api/projects/{id}/environments/development";

            // ---- The password, saved with no host key: its test gives the server's, and saving again pins it ----
            object Fields(string hostKey) => new { host = server.Host, port = server.Port, user = server.User, password = server.Password, hostKey };
            await Ok<JsonElement>(await owner.PutAsJsonAsync($"{env}/vault/Files/credential", new { shape = "sftp-password", fields = Fields("") }, Json));
            var learned = await Ok<JsonElement>(await owner.PostAsync($"{env}/vault/Files/credential/test", null));
            Assert.True(learned.GetProperty("succeeded").GetBoolean(), learned.GetProperty("message").GetString());
            var hostKey = learned.GetProperty("fill").GetProperty("hostKey").GetString()!;
            Assert.Equal(server.HostKey, hostKey);
            await Ok<JsonElement>(await owner.PutAsJsonAsync($"{env}/vault/Files/credential", new { shape = "sftp-password", fields = Fields(hostKey) }, Json));
            var pinned = await Ok<JsonElement>(await owner.PostAsync($"{env}/vault/Files/credential/test", null));
            Assert.True(pinned.GetProperty("succeeded").GetBoolean(), pinned.GetProperty("message").GetString());
            Assert.False(pinned.TryGetProperty("fill", out var none) && none.ValueKind == JsonValueKind.Object);

            // ---- A storage on the folder, which the picker lists ----
            var picked = await Ok<JsonElement>(await owner.PostAsJsonAsync($"{env}/connectors/options/sftp.folders",
                new { settings = new { credential = "Files" }, filter = folder[..^4] }, Json));
            Assert.Contains(picked.GetProperty("items").EnumerateArray(), i => i.GetProperty("value").GetString() == folder);
            await Ok<JsonElement>(await owner.PostAsJsonAsync($"/api/projects/{id}/storages", new { name = "Files", kind = "Sftp", credential = "Files" }, Json));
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
            using var root = new SftpStorageProvider(server, new SftpLocation { Folder = Writable });
            if (await root.GetAsync("/" + folder[(Writable.Length + 1)..]) is { } made)
                await root.DeleteAsync(made);
        }
    }

    private static async Task<byte[]> ReadAsync(SftpStorageProvider storage, string id)
    {
        var entry = await storage.GetAsync(id, TestContext.Current.CancellationToken) ?? throw new InvalidOperationException($"{id} isn't on the server.");
        await using var stream = await storage.OpenReadAsync(entry, null, TestContext.Current.CancellationToken);
        using var copy = new MemoryStream();
        await stream.CopyToAsync(copy, TestContext.Current.CancellationToken);
        return copy.ToArray();
    }

    /// <summary>The SSH server: an OpenSSH container started once for the run, its host key learned (skipping when there's no Docker).</summary>
    private static async Task<SftpPasswordCredentials> ServerAsync()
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
        Assert.SkipWhen(_server is null, $"No SFTP server: {_whyNot}");
        return _server!;
    }

    private static async Task<SftpPasswordCredentials?> StartAsync()
    {
        try
        {
            var container = new ContainerBuilder()
                .WithImage("atmoz/sftp:alpine@sha256:a4d5c4c5d7e43148f42ff049af68258f6b0a9dadacccd279bc6ef66de5ab680d")
                .WithCommand($"gears:gears-test-secret:::{Writable}")
                .WithPortBinding(22, assignRandomHostPort: true)
                .WithWaitStrategy(Wait.ForUnixContainer().UntilInternalTcpPortIsAvailable(22))
                .Build();
            await container.StartAsync();
            var credentials = new SftpPasswordCredentials { Host = container.Hostname, Port = container.GetMappedPublicPort(22), User = "gears", Password = "gears-test-secret" };
            for (var tries = 0; ; tries++)
            {
                var test = await new SftpCredentialTest().TestAsync(credentials, null!, CancellationToken.None);
                if (test.Succeeded)
                {
                    credentials.HostKey = test.Fill!["hostKey"];
                    return credentials;
                }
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
