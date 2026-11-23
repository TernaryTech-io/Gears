using System.Net.Http.Json;
using System.Text.Json;
using Ternary.Gears.Licensing;
using static Ternary.Gears.Server.Tests.GearsApp;

namespace Ternary.Gears.Server.Tests;

/// <summary>
/// Storages through the API, on SQLite (File-Storage-Plan S3 step 1): definitions in
/// <c>.gears/storage.json</c> saved to Development, each environment's location as a Vault secret
/// checked against the kind, Test and Create on the server, and what's refused. On Gears' own
/// Path kind, in a temp folder. Real builds; needs the local package feed.
/// </summary>
[Trait("Category", "Integration")]
public class StorageTests
{
    [Fact]
    public async Task Storages_are_defined_located_per_environment_tested_and_made()
    {
        Assert.SkipUnless(Directory.Exists(PackageFeed), "Run build/pack-local.ps1 first (or set GEARS_PACKAGE_FEED).");
        var folder = Path.Combine(Path.GetTempPath(), "gears-storage-tests", Guid.NewGuid().ToString("N"), "archive");
        try
        {
            using var app = new GearsApp(Edition.Enterprise);
            var owner = await app.ActivateAsync();
            var id = (await Ok<JsonElement>(await owner.PostAsJsonAsync("/api/projects", new { name = "Stored", provider = "SqlLite" }, Json))).GetProperty("id").GetString()!;
            await SaveModelAsync(owner, id, new { models = new[] { new { name = "Note", properties = new[] { new { name = "Text", type = "String", maxLength = 100 } } } } });
            var editor = await MemberAsync(app, owner, id, "editor@example.com", "Editor");
            var development = $"/api/projects/{id}/environments/development/storages";

            // None yet; the kinds the environment knows: Gears' folders and the shipped S3.
            var empty = await Ok<JsonElement>(await editor.GetAsync(development));
            Assert.Empty(empty.GetProperty("storages").EnumerateArray());
            var kinds = empty.GetProperty("kinds").EnumerateArray().ToList();
            Assert.True(Assert.Single(kinds, k => k.GetProperty("kind").GetString() == "Path").GetProperty("creatable").GetBoolean());
            Assert.Equal("s3", Assert.Single(kinds, k => k.GetProperty("kind").GetString() == "S3").GetProperty("credentials").GetString());

            // Added to Development as a commit; Development stays applied.
            var added = await Ok<JsonElement>(await owner.PostAsJsonAsync($"/api/projects/{id}/storages",
                new { name = "Archive", kind = "path", managed = true, maxUploadMb = 500, description = " Old orders " }, Json));
            Assert.Equal("Path", added.GetProperty("storage").GetProperty("kind").GetString());
            Assert.Equal("Old orders", added.GetProperty("storage").GetProperty("description").GetString());
            Assert.False(added.GetProperty("locationSet").GetBoolean());
            Assert.Equal("Folder or share", added.GetProperty("kind").GetProperty("name").GetString());
            var environment = await Ok<JsonElement>(await owner.GetAsync($"/api/projects/{id}/environments/development"));
            Assert.Equal(environment.GetProperty("appliedCommit").GetString(), (await Ok<JsonElement>(await editor.GetAsync(development))).GetProperty("commit").GetString());

            // What's refused.
            await Problem(await owner.PostAsJsonAsync($"/api/projects/{id}/storages", new { name = "archive", kind = "Path" }, Json), 409, "conflict");
            await Problem(await owner.PostAsJsonAsync($"/api/projects/{id}/storages", new { name = "2 drives", kind = "Path" }, Json), 400, "validation");
            await Problem(await owner.PostAsJsonAsync($"/api/projects/{id}/storages", new { name = "Cold", kind = "S3" }, Json), 400, "validation");
            await Problem(await owner.PostAsJsonAsync($"/api/projects/{id}/storages", new { name = "Drive", kind = "Dropbox" }, Json), 400, "validation");
            await Problem(await editor.PostAsJsonAsync($"/api/projects/{id}/storages", new { name = "Mine", kind = "Path" }, Json), 403, "forbidden");
            await Problem(await owner.PutAsJsonAsync($"/api/projects/{id}/storages/Archive", new { kind = "S3", credential = "Key" }, Json), 400, "validation");
            await Problem(await owner.PutAsJsonAsync($"/api/projects/{id}/storages/Archive", new { kind = "Path", managed = true, readOnly = true }, Json), 400, "validation");
            await Problem(await owner.PutAsJsonAsync($"/api/projects/{id}/storages/Nope", new { kind = "Path" }, Json), 404, "not_found");

            // Its location in Development: a Vault secret of the kind's settings, checked.
            var location = $"{development}/Archive/location";
            var unset = await Ok<JsonElement>(await owner.GetAsync(location));
            Assert.False(unset.GetProperty("set").GetBoolean());
            Assert.False(unset.GetProperty("settings").GetProperty("createRoot").GetBoolean());
            await Problem(await owner.PostAsync($"{development}/Archive/test", null), 400, "validation");
            await Problem(await owner.PutAsJsonAsync(location, new { settings = new { root = folder, bucket = "x" } }, Json), 400, "validation");
            await Problem(await owner.PutAsJsonAsync(location, new { settings = new { root = "" } }, Json), 400, "validation");
            await Problem(await editor.PutAsJsonAsync(location, new { settings = new { root = folder } }, Json), 403, "forbidden");
            await Problem(await editor.GetAsync(location), 403, "forbidden");
            var located = await Ok<JsonElement>(await owner.PutAsJsonAsync(location, new { settings = new { root = folder } }, Json));
            Assert.Equal(folder, located.GetProperty("settings").GetProperty("root").GetString());
            Assert.True((await Ok<JsonElement>(await owner.GetAsync(location))).GetProperty("set").GetBoolean());
            Assert.True((await Ok<JsonElement>(await editor.GetAsync($"{development}/Archive"))).GetProperty("locationSet").GetBoolean());
            var vault = await Ok<JsonElement>(await owner.GetAsync($"/api/projects/{id}/environments/development/vault"));
            Assert.Contains(vault.GetProperty("secrets").EnumerateArray(), s => s.GetProperty("name").GetString() == "Storage.Archive");

            // Test before the folder is there; Create makes it (once); then Test reaches it.
            var missing = await Ok<JsonElement>(await owner.PostAsync($"{development}/Archive/test", null));
            Assert.False(missing.GetProperty("succeeded").GetBoolean());
            var made = await Ok<JsonElement>(await owner.PostAsync($"{development}/Archive/create", null));
            Assert.True(made.GetProperty("created").GetBoolean());
            Assert.True(Directory.Exists(folder));
            Assert.False((await Ok<JsonElement>(await owner.PostAsync($"{development}/Archive/create", null))).GetProperty("created").GetBoolean());
            File.WriteAllText(Path.Combine(folder, "order-1.pdf"), "pdf");
            var tested = await Ok<JsonElement>(await owner.PostAsync($"{development}/Archive/test", null));
            Assert.True(tested.GetProperty("succeeded").GetBoolean(), tested.GetProperty("message").GetString());
            Assert.Contains("1 item", tested.GetProperty("message").GetString());

            // Saved as connected and read-only: it keeps its name, and Create is refused.
            var saved = await Ok<JsonElement>(await owner.PutAsJsonAsync($"/api/projects/{id}/storages/ARCHIVE", new { kind = "Path", readOnly = true }, Json));
            Assert.Equal("Archive", saved.GetProperty("storage").GetProperty("name").GetString());
            Assert.True(saved.GetProperty("storage").GetProperty("readOnly").GetBoolean());
            await Problem(await owner.PostAsync($"{development}/Archive/create", null), 400, "validation");

            // Testing doesn't have it until it's promoted.
            await AddEnvironmentsAsync(owner, id, "Testing");
            Assert.Empty((await Ok<JsonElement>(await owner.GetAsync($"/api/projects/{id}/environments/testing/storages"))).GetProperty("storages").EnumerateArray());
            await Problem(await owner.GetAsync($"/api/projects/{id}/environments/testing/storages/Archive"), 404, "not_found");

            // Removed from Development.
            Assert.Equal(204, (int)(await owner.DeleteAsync($"/api/projects/{id}/storages/Archive")).StatusCode);
            await Problem(await owner.GetAsync($"{development}/Archive"), 404, "not_found");
            await Problem(await owner.DeleteAsync($"/api/projects/{id}/storages/Archive"), 404, "not_found");
        }
        finally
        {
            var top = Path.GetDirectoryName(folder)!;
            if (Directory.Exists(top))
                Directory.Delete(top, recursive: true);
        }
    }
}
