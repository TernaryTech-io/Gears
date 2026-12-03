using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Ternary.Gears.Licensing;
using static Ternary.Gears.Server.Tests.GearsApp;

namespace Ternary.Gears.Server.Tests;

/// <summary>
/// The app's own REST API and storages (File-Storage-Plan S3 step 3b), on SQLite with Path
/// storages in temp folders: the app is built with <c>GearsStorage.cs</c> and its targets, reads
/// <c>.gears/storage.json</c> and its vault, and its <c>files</c> routes upload to a storage (in one
/// request and in parts), download whole and in ranges, and refuse a read-only storage. Real
/// builds and a running app; needs the local package feed.
/// </summary>
[Trait("Category", "Integration")]
public class AppStorageTests
{
    [Fact]
    public async Task The_apps_files_routes_keep_files_in_the_projects_storages()
    {
        Assert.SkipUnless(Directory.Exists(PackageFeed), "Run build/pack-local.ps1 first (or set GEARS_PACKAGE_FEED).");
        var top = Path.Combine(Path.GetTempPath(), "gears-app-storage", Guid.NewGuid().ToString("N"));
        var archive = Path.Combine(top, "archive");
        var shared = Path.Combine(top, "shared");
        Directory.CreateDirectory(shared);
        try
        {
            using var app = new GearsApp(Edition.Enterprise);
            var owner = await app.ActivateAsync();
            var id = (await Ok<JsonElement>(await owner.PostAsJsonAsync("/api/projects", new { name = "Shelved", provider = "SqlLite" }, Json))).GetProperty("id").GetString()!;
            var development = $"/api/projects/{id}/environments/development";

            // The storages: starting the app builds it with them.
            await SaveModelAsync(owner, id, new { models = new[] { new { name = "Note", properties = new[] { new { name = "Text", type = "String", maxLength = 100 } } } } });
            await Ok<JsonElement>(await owner.PostAsJsonAsync($"/api/projects/{id}/storages", new { name = "Archive", kind = "Path", managed = true }, Json));
            await Ok<JsonElement>(await owner.PutAsJsonAsync($"{development}/storages/Archive/location", new { settings = new { root = archive, createRoot = true } }, Json));
            await Ok<JsonElement>(await owner.PostAsJsonAsync($"/api/projects/{id}/storages", new { name = "Shared", kind = "Path", readOnly = true }, Json));
            await Ok<JsonElement>(await owner.PutAsJsonAsync($"{development}/storages/Shared/location", new { settings = new { root = shared } }, Json));

            // The API project has the storage files Gears owns.
            var api = Directory.EnumerateDirectories(app.DataPath, "Shelved.Api", SearchOption.AllDirectories).First();
            Assert.True(File.Exists(Path.Combine(api, "GearsStorage.cs")));
            Assert.Contains("Ternary.Gears.Integrations.S3", File.ReadAllText(Path.Combine(api, "Directory.Build.targets")));

            await RunSucceedsAsync(owner, id, await Ok<JsonElement>(await owner.PostAsync($"{development}/app/start", null)));
            var document = await Ok<JsonElement>(await owner.GetAsync($"/api/projects/{id}/model"));
            var files = $"/apps/{id}/development/api/{Segment(document.GetProperty("document").GetProperty("interface").GetString()!)}/files";

            // One request, to the storage: in its folder; then whole, and a range.
            var letter = "Dear archive, keep this."u8.ToArray();
            using (var form = new MultipartFormDataContent { { Bytes(letter, "text/plain"), "file", "letter.txt" } })
            {
                var created = await owner.PostAsync($"{files}?storage=Archive", form);
                Assert.True(created.StatusCode == HttpStatusCode.Created, await created.Content.ReadAsStringAsync());
                var stored = await created.Content.ReadFromJsonAsync<JsonElement>();
                Assert.Equal("Archive", stored.GetProperty("storage").GetString());
                Assert.Equal(letter, File.ReadAllBytes(Path.Combine(archive, "letter.txt")));
                var key = stored.GetProperty("id").GetString()!;
                Assert.Equal(letter, await owner.GetByteArrayAsync($"{files}/{key}"));
                var range = new HttpRequestMessage(HttpMethod.Get, $"{files}/{key}");
                range.Headers.Range = new RangeHeaderValue(5, 11);
                var part = await owner.SendAsync(range);
                Assert.Equal(HttpStatusCode.PartialContent, part.StatusCode);
                Assert.Equal("archive", await part.Content.ReadAsStringAsync());
                Assert.Equal("Archive", (await Ok<JsonElement>(await owner.GetAsync($"{files}/{key}/info"))).GetProperty("storage").GetString());
            }

            // In parts, to the storage.
            var big = new byte[2_500_000];
            new Random(11).NextBytes(big);
            var session = await Ok<JsonElement>(await owner.PostAsJsonAsync($"{files}/uploads", new { fileName = "scan.bin", length = big.Length, storage = "Archive" }, Json));
            var sessionId = session.GetProperty("id").GetString()!;
            await Ok<JsonElement>(await owner.PutAsync($"{files}/uploads/{sessionId}?offset=0", Bytes(big[..1_200_000])));
            Assert.Equal(1_200_000, (await Ok<JsonElement>(await owner.GetAsync($"{files}/uploads/{sessionId}"))).GetProperty("received").GetInt64());
            await Ok<JsonElement>(await owner.PutAsync($"{files}/uploads/{sessionId}?offset=1200000", Bytes(big[1_200_000..])));
            var finished = await owner.PostAsync($"{files}/uploads/{sessionId}/finish", null);
            Assert.True(finished.StatusCode == HttpStatusCode.Created, await finished.Content.ReadAsStringAsync());
            Assert.Equal(big, File.ReadAllBytes(Path.Combine(archive, "scan.bin")));

            // App files still work as before; a read-only storage refuses; an unknown one is a bad request.
            using (var form = new MultipartFormDataContent { { Bytes("plain"u8.ToArray(), "text/plain"), "file", "plain.txt" } })
            {
                var plain = await (await owner.PostAsync(files, form)).Content.ReadFromJsonAsync<JsonElement>();
                Assert.Equal("plain", await owner.GetStringAsync($"{files}/{plain.GetProperty("id").GetString()}"));
            }
            using (var form = new MultipartFormDataContent { { Bytes("x"u8.ToArray(), "text/plain"), "file", "x.txt" } })
                Assert.Equal(HttpStatusCode.Forbidden, (await owner.PostAsync($"{files}?storage=Shared", form)).StatusCode);
            Assert.False(File.Exists(Path.Combine(shared, "x.txt")));
            using (var form = new MultipartFormDataContent { { Bytes("x"u8.ToArray(), "text/plain"), "file", "x.txt" } })
                Assert.Equal(HttpStatusCode.BadRequest, (await owner.PostAsync($"{files}?storage=Nowhere", form)).StatusCode);

            // The Studio sees the app's uploads, with their storage.
            var listed = await Ok<JsonElement>(await owner.GetAsync($"{development}/files"));
            Assert.Equal("Archive", listed.EnumerateArray().Single(f => f.GetProperty("fileName").GetString() == "scan.bin").GetProperty("storage").GetString());

            // A record's files through the app's API (File-Storage-Plan S5 step 4): linked, listed, unlinked.
            var scanId = listed.EnumerateArray().Single(f => f.GetProperty("fileName").GetString() == "scan.bin").GetProperty("id").GetString()!;
            await Ok<JsonElement>(await owner.PostAsJsonAsync($"{files}/{scanId}/links", new { recordType = "Shelf", recordKey = "S-1", property = "Scan" }, Json));
            var recordFiles = await Ok<JsonElement>(await owner.GetAsync($"{files}/linked/Shelf/S-1"));
            Assert.Equal(("scan.bin", "Scan"), (Assert.Single(recordFiles.EnumerateArray()).GetProperty("file").GetProperty("fileName").GetString(),
                recordFiles[0].GetProperty("property").GetString()));
            Assert.Equal(HttpStatusCode.NoContent, (await owner.DeleteAsync($"{files}/{scanId}/links?recordType=Shelf&recordKey=S-1&property=Scan")).StatusCode);
            Assert.Empty((await Ok<JsonElement>(await owner.GetAsync($"{files}/linked/Shelf/S-1"))).EnumerateArray());
            Assert.Equal(HttpStatusCode.NotFound, (await owner.DeleteAsync($"{files}/{scanId}/links?recordType=Shelf&recordKey=S-1&property=Scan")).StatusCode);

            await Ok<JsonElement>(await owner.PostAsync($"{development}/app/stop", null));
        }
        finally
        {
            if (Directory.Exists(top))
                Directory.Delete(top, recursive: true);
        }
    }

    /// <summary>The route segment of a record interface: <c>IShelved</c> → <c>shelved</c>, <c>IOrderRecord</c> → <c>order-record</c>.</summary>
    private static string Segment(string recordInterface)
    {
        var name = recordInterface.StartsWith('I') ? recordInterface[1..] : recordInterface;
        return string.Concat(name.Select((c, i) => char.IsUpper(c) && i > 0 ? $"-{char.ToLowerInvariant(c)}" : char.ToLowerInvariant(c).ToString()));
    }

    private static ByteArrayContent Bytes(byte[] bytes, string type = "application/octet-stream")
    {
        var content = new ByteArrayContent(bytes);
        content.Headers.ContentType = new MediaTypeHeaderValue(type);
        return content;
    }
}
