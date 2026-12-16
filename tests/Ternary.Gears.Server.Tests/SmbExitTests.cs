using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using DotNet.Testcontainers.Builders;
using Ternary.Gears.Connectors.Smb;
using Ternary.Gears.Licensing;
using static Ternary.Gears.Server.Tests.GearsApp;

namespace Ternary.Gears.Server.Tests;

/// <summary>
/// The exit of Connectors-Plan C8's SMB step, end to end on SQLite against a Samba container
/// (or <c>TERNARY_SMB</c>: <c>server|port|share|user|password</c>), with nothing mounted:
/// <list type="bullet">
/// <item>an SMB account in the Vault signs in (its test), and the share picker lists the share;</item>
/// <item>an SMB storage on a folder of the share passes its test;</item>
/// <item>the File Explorer, on the server, uploads, makes a folder and renames there;</item>
/// <item>the Worker builds with the shipped connector and its Index pipeline scans what was on
/// the share already.</item>
/// </list>
/// Real builds and a running Worker; needs the package feed (build/pack-local.ps1). Minutes.
/// </summary>
[Trait("Category", "Integration")]
public class SmbExitTests
{
    private static (SmbCredentials Credentials, string Share)? _server;
    private static string? _whyNot;
    private static readonly SemaphoreSlim Starting = new(1, 1);

    [Fact]
    public async Task An_smb_share_is_browsed_and_scanned_with_a_vault_credential_and_nothing_mounted()
    {
        Assert.SkipUnless(Directory.Exists(PackageFeed) && Directory.EnumerateFiles(PackageFeed, "Ternary.Gears.Connectors.Smb.*.nupkg").Any(),
            "No Ternary.Gears.Connectors.Smb in the package feed: run build/pack-local.ps1 (or set GEARS_PACKAGE_FEED).");
        var (credentials, share) = await ServerAsync();
        var folder = "gears-exit-" + Guid.NewGuid().ToString("N")[..10];

        // What's on the share before Gears looks: a folder, with a report in a folder of its own.
        using var outside = new SmbStorageProvider(credentials, new SmbLocation { Share = share, Folder = folder, CreateFolder = true });
        var reports = await outside.CreateFolderAsync(null, "Reports", TestContext.Current.CancellationToken);
        await outside.WriteAsync(reports.Id, "q1.txt", new MemoryStream("the first quarter"u8.ToArray()), null, TestContext.Current.CancellationToken);
        await outside.WriteAsync(null, "notes.txt", new MemoryStream("some notes"u8.ToArray()), null, TestContext.Current.CancellationToken);
        try
        {
            using var app = new GearsApp(Edition.Enterprise);
            var owner = await app.ActivateAsync();
            var id = (await Ok<JsonElement>(await owner.PostAsJsonAsync("/api/projects", new { name = "Shared Drive", provider = "Sqlite" }, Json))).GetProperty("id").GetString()!;
            await SaveModelAsync(owner, id, new { models = new[] { new { name = "Note", properties = new[] { new { name = "Text", type = "String", maxLength = 100 } } } } });
            var env = $"/api/projects/{id}/environments/development";

            // ---- It's shipped: the environment has it without adding anything ----
            var known = await Ok<JsonElement>(await owner.GetAsync($"{env}/connectors"));
            Assert.Contains(known.GetProperty("connectors").EnumerateArray(), c => c.GetProperty("key").GetString() == "smb");

            // ---- The account: its test, and the share picker, on the server ----
            await Ok<JsonElement>(await owner.PutAsJsonAsync($"{env}/vault/Nas/credential", new
            {
                shape = "smb", fields = new { server = credentials.Server, port = credentials.Port, user = credentials.User, password = credentials.Password }
            }, Json));
            var tested = await Ok<JsonElement>(await owner.PostAsync($"{env}/vault/Nas/credential/test", null));
            Assert.True(tested.GetProperty("succeeded").GetBoolean(), tested.GetProperty("message").GetString());
            var shares = await Ok<JsonElement>(await owner.PostAsJsonAsync($"{env}/connectors/options/smb.shares", new { settings = new { credential = "Nas" } }, Json));
            Assert.Contains(shares.GetProperty("items").EnumerateArray(), i => i.GetProperty("value").GetString() == share);

            // ---- A storage on the folder ----
            await Ok<JsonElement>(await owner.PostAsJsonAsync($"/api/projects/{id}/storages", new { name = "Nas", kind = "Smb", credential = "Nas" }, Json));
            await Ok<JsonElement>(await owner.PutAsJsonAsync($"{env}/storages/Nas/location", new { settings = new { share, folder } }, Json));
            var storageTest = await Ok<JsonElement>(await owner.PostAsync($"{env}/storages/Nas/test", null));
            Assert.True(storageTest.GetProperty("succeeded").GetBoolean(), storageTest.GetProperty("message").GetString());
            Assert.Equal("It's reachable: 2 items at the top.", storageTest.GetProperty("message").GetString());

            // ---- The File Explorer, on the server: each change is made on the share ----
            var explorer = $"{env}/explorer";
            var listed = Assert.Single((await Ok<JsonElement>(await owner.GetAsync($"{explorer}/drives"))).EnumerateArray(), d => d.GetProperty("id").GetString() == "Nas");
            Assert.False(listed.TryGetProperty("unavailable", out var why) && why.ValueKind == JsonValueKind.String, why.ToString());
            var memo = (await Ok<JsonElement>(await owner.PostAsync($"{env}/files?fileName=memo.txt&storage=Nas", new ByteArrayContent("a memo"u8.ToArray())))).GetProperty("id").GetString()!;
            Assert.Equal("a memo", Encoding.UTF8.GetString(await ReadAsync(outside, "/memo.txt")));
            var archive = (await Ok<JsonElement>(await owner.PostAsJsonAsync($"{explorer}/folders", new { drive = "Nas", name = "Archive" }, Json))).GetProperty("id").GetString()!;
            Assert.True((await outside.GetAsync("/Archive", TestContext.Current.CancellationToken))!.IsFolder);
            await Ok<JsonElement>(await owner.PutAsJsonAsync($"{explorer}/items/{memo}/name", new { name = "minutes.txt" }, Json));
            Assert.Null(await outside.GetAsync("/memo.txt", TestContext.Current.CancellationToken));
            Assert.Equal(System.Net.HttpStatusCode.NoContent, (await owner.PostAsJsonAsync($"{explorer}/move", new { items = new[] { memo }, folder = archive }, Json)).StatusCode);
            Assert.Equal("a memo", Encoding.UTF8.GetString(await ReadAsync(outside, "/Archive/minutes.txt")));

            // ---- The Worker builds with the shipped connector, and scans what was on the share already ----
            await RunSucceedsAsync(owner, id, await Ok<JsonElement>(await owner.PostAsync($"{env}/worker/start", null)));
            var worker = default(JsonElement);
            await WaitForAsync(async () =>
            {
                worker = await Ok<JsonElement>(await owner.GetAsync($"{env}/worker"));
                return worker.GetProperty("status").GetString() is not ("Starting" or "Building" or "Queued");
            });
            Assert.True(worker.GetProperty("status").GetString() == "Running", worker.GetRawText());
            var scan = (await Ok<JsonElement>(await owner.PostAsync($"{env}/storages/Nas/scan", null))).GetProperty("runId").GetString();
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
            using var root = new SmbStorageProvider(credentials, new SmbLocation { Share = share });
            if (await root.GetAsync("/" + folder) is { } made)
                await root.DeleteAsync(made);
        }
    }

    private static async Task<byte[]> ReadAsync(SmbStorageProvider storage, string id)
    {
        var entry = await storage.GetAsync(id, TestContext.Current.CancellationToken) ?? throw new InvalidOperationException($"{id} isn't on the share.");
        await using var stream = await storage.OpenReadAsync(entry, null, TestContext.Current.CancellationToken);
        using var copy = new MemoryStream();
        await stream.CopyToAsync(copy, TestContext.Current.CancellationToken);
        return copy.ToArray();
    }

    /// <summary>The SMB server: <c>TERNARY_SMB</c>, or a Samba container started once for the run (skipping when there's neither).</summary>
    private static async Task<(SmbCredentials Credentials, string Share)> ServerAsync()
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
        Assert.SkipWhen(_server is null, $"No SMB server: {_whyNot}");
        return _server!.Value;
    }

    private static async Task<(SmbCredentials, string)?> StartAsync()
    {
        if (Environment.GetEnvironmentVariable("TERNARY_SMB") is { Length: > 0 } given)
        {
            var parts = given.Split('|');
            return (new SmbCredentials { Server = parts[0], Port = int.Parse(parts[1]), User = parts[3], Password = parts[4] }, parts[2]);
        }
        try
        {
            var container = new ContainerBuilder()
                .WithImage("dockurr/samba:4.23.10")
                .WithEnvironment("NAME", "gears")
                .WithEnvironment("USER", "gears")
                .WithEnvironment("PASS", "gears-test-secret")
                .WithPortBinding(445, assignRandomHostPort: true)
                .WithWaitStrategy(Wait.ForUnixContainer().UntilInternalTcpPortIsAvailable(445))
                .Build();
            await container.StartAsync();
            var credentials = new SmbCredentials { Server = container.Hostname, Port = container.GetMappedPublicPort(445), User = "gears", Password = "gears-test-secret" };
            for (var tries = 0; ; tries++)
            {
                var test = await new SmbCredentialTest().TestAsync(credentials, null!, CancellationToken.None);
                if (test.Succeeded)
                    return (credentials, "gears");
                if (tries >= 30)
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
