using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Ternary.Gears.Licensing;
using static Ternary.Gears.Server.Tests.GearsApp;

namespace Ternary.Gears.Server.Tests;

/// <summary>
/// Files in storages through the server's file endpoints (File-Storage-Plan S3 step 3a), on SQLite
/// with Path storages in temp folders: streamed uploads to a storage, uploads in parts (to App
/// files and to a storage), downloads with ranges, a read-only storage refusing, a storage without
/// a location, and delete, restore and purge reaching the storage. Real builds; needs the feed.
/// </summary>
[Trait("Category", "Integration")]
public class StorageFilesTests
{
    [Fact]
    public async Task Files_go_to_storages_in_one_request_or_in_parts_and_come_back_whole_or_in_ranges()
    {
        Assert.SkipUnless(Directory.Exists(PackageFeed), "Run build/pack-local.ps1 first (or set GEARS_PACKAGE_FEED).");
        var top = Path.Combine(Path.GetTempPath(), "gears-storage-files", Guid.NewGuid().ToString("N"));
        var archive = Path.Combine(top, "archive");
        var shared = Path.Combine(top, "shared");
        Directory.CreateDirectory(shared);
        File.WriteAllText(Path.Combine(shared, "policy.txt"), "read me");
        try
        {
            using var app = new GearsApp(Edition.Enterprise);
            var owner = await app.ActivateAsync();
            var id = (await Ok<JsonElement>(await owner.PostAsJsonAsync("/api/projects", new { name = "Filed", provider = "SqlLite" }, Json))).GetProperty("id").GetString()!;
            await SaveModelAsync(owner, id, new { models = new[] { new { name = "Note", properties = new[] { new { name = "Text", type = "String", maxLength = 100 } } } } });
            var viewer = await MemberAsync(app, owner, id, "viewer@example.com", "Viewer");
            var development = $"/api/projects/{id}/environments/development";
            var files = $"{development}/files";

            // A managed storage (made here), a read-only connected one, and one with no location.
            await Ok<JsonElement>(await owner.PostAsJsonAsync($"/api/projects/{id}/storages", new { name = "Archive", kind = "Path", managed = true, maxUploadMb = 5 }, Json));
            await Ok<JsonElement>(await owner.PutAsJsonAsync($"{development}/storages/Archive/location", new { settings = new { root = archive } }, Json));
            await Ok<JsonElement>(await owner.PostAsync($"{development}/storages/Archive/create", null));
            await Ok<JsonElement>(await owner.PostAsJsonAsync($"/api/projects/{id}/storages", new { name = "Shared", kind = "Path", readOnly = true }, Json));
            await Ok<JsonElement>(await owner.PutAsJsonAsync($"{development}/storages/Shared/location", new { settings = new { root = shared } }, Json));
            await Ok<JsonElement>(await owner.PostAsJsonAsync($"/api/projects/{id}/storages", new { name = "Later", kind = "Path" }, Json));

            // One request, streamed, to a storage: the file is in its folder, and listed with its storage.
            var letter = "Dear archive, keep this."u8.ToArray();
            var stored = await Ok<JsonElement>(await owner.PostAsync($"{files}?fileName=letter.txt&tags=mail&storage=Archive", Body(letter)));
            Assert.Equal("Archive", stored.GetProperty("storage").GetString());
            Assert.Equal(letter.Length, stored.GetProperty("size").GetInt64());
            Assert.Equal(letter, File.ReadAllBytes(Path.Combine(archive, "letter.txt")));
            var letterId = stored.GetProperty("id").GetString()!;
            var listed = await Ok<JsonElement>(await viewer.GetAsync(files));
            Assert.Equal("Archive", listed.EnumerateArray().Single(f => f.GetProperty("id").GetString() == letterId).GetProperty("storage").GetString());

            // Whole, and a range of it.
            var whole = await viewer.GetAsync($"{files}/{letterId}/content");
            Assert.Equal(HttpStatusCode.OK, whole.StatusCode);
            Assert.Equal(letter, await whole.Content.ReadAsByteArrayAsync());
            var request = new HttpRequestMessage(HttpMethod.Get, $"{files}/{letterId}/content");
            request.Headers.Range = new RangeHeaderValue(5, 11);
            var part = await viewer.SendAsync(request);
            Assert.Equal(HttpStatusCode.PartialContent, part.StatusCode);
            Assert.Equal("archive", await part.Content.ReadAsStringAsync());
            Assert.Equal($"bytes 5-11/{letter.Length}", part.Content.Headers.ContentRange!.ToString());
            var open = new HttpRequestMessage(HttpMethod.Get, $"{files}/{letterId}/content");
            open.Headers.Range = new RangeHeaderValue(19, null);
            Assert.Equal("this.", await (await viewer.SendAsync(open)).Content.ReadAsStringAsync());

            // In parts, to the storage: three parts, what's arrived told between them, then finished.
            var big = new byte[2_500_000];
            new Random(7).NextBytes(big);
            var session = await Ok<JsonElement>(await owner.PostAsJsonAsync($"{files}/uploads", new { fileName = "scan.bin", length = big.Length, storage = "Archive", tags = new[] { "scans" } }, Json));
            var sessionId = session.GetProperty("id").GetString()!;
            Assert.Equal(0, session.GetProperty("received").GetInt64());
            await Ok<JsonElement>(await owner.PutAsync($"{files}/uploads/{sessionId}?offset=0", Body(big[..1_000_000])));
            Assert.Equal(1_000_000, (await Ok<JsonElement>(await owner.GetAsync($"{files}/uploads/{sessionId}"))).GetProperty("received").GetInt64());
            // A part that would leave a gap is refused (one ending within what's arrived is a resend, and skipped).
            await Problem(await owner.PutAsync($"{files}/uploads/{sessionId}?offset=2000000", Body(big[..10])), 400, "validation");
            await Ok<JsonElement>(await owner.PutAsync($"{files}/uploads/{sessionId}?offset=1000000", Body(big[1_000_000..2_000_000])));
            await Problem(await owner.PostAsync($"{files}/uploads/{sessionId}/finish", null), 400, "validation");
            await Ok<JsonElement>(await owner.PutAsync($"{files}/uploads/{sessionId}?offset=2000000", Body(big[2_000_000..])));
            var scan = await Ok<JsonElement>(await owner.PostAsync($"{files}/uploads/{sessionId}/finish", null));
            Assert.Equal("Archive", scan.GetProperty("storage").GetString());
            Assert.Equal(big, File.ReadAllBytes(Path.Combine(archive, "scan.bin")));
            Assert.Equal(["scans"], scan.GetProperty("tags").EnumerateArray().Select(t => t.GetString()));
            await Problem(await owner.GetAsync($"{files}/uploads/{sessionId}"), 404, "not_found");

            // In parts, to App files; and one cancelled.
            var appSession = (await Ok<JsonElement>(await owner.PostAsJsonAsync($"{files}/uploads", new { fileName = "notes.bin", length = big.Length }, Json))).GetProperty("id").GetString()!;
            await Ok<JsonElement>(await owner.PutAsync($"{files}/uploads/{appSession}?offset=0", Body(big[..1_500_000])));
            await Ok<JsonElement>(await owner.PutAsync($"{files}/uploads/{appSession}?offset=1500000", Body(big[1_500_000..])));
            var notes = await Ok<JsonElement>(await owner.PostAsync($"{files}/uploads/{appSession}/finish", null));
            Assert.Equal(JsonValueKind.Null, notes.GetProperty("storage").ValueKind);
            Assert.Equal(big, await (await viewer.GetAsync($"{files}/{notes.GetProperty("id").GetString()}/content")).Content.ReadAsByteArrayAsync());
            var dropped = (await Ok<JsonElement>(await owner.PostAsJsonAsync($"{files}/uploads", new { fileName = "dropped.bin", length = 10, storage = "Archive" }, Json))).GetProperty("id").GetString()!;
            Assert.Equal(204, (int)(await owner.DeleteAsync($"{files}/uploads/{dropped}")).StatusCode);

            // What's refused: past the storage's limit, a read-only storage, one with no location, one that isn't there, a viewer.
            await Problem(await owner.PostAsJsonAsync($"{files}/uploads", new { fileName = "huge.bin", length = 6L * 1024 * 1024, storage = "Archive" }, Json), 400, "validation");
            await Problem(await owner.PostAsJsonAsync($"{files}/uploads", new { fileName = "huge.bin", length = 101L * 1024 * 1024 }, Json), 400, "validation");
            await Problem(await owner.PostAsync($"{files}?fileName=x.txt&storage=Shared", Body("x"u8.ToArray())), 403, "forbidden");
            Assert.False(File.Exists(Path.Combine(shared, "x.txt")));
            var later = await owner.PostAsync($"{files}?fileName=x.txt&storage=Later", Body("x"u8.ToArray()));
            Assert.Contains("no location", await later.Content.ReadAsStringAsync());
            await Problem(later, 400, "validation");
            await Problem(await owner.PostAsync($"{files}?fileName=x.txt&storage=Nowhere", Body("x"u8.ToArray())), 400, "validation");
            await Problem(await viewer.PostAsync($"{files}?fileName=x.txt", Body("x"u8.ToArray())), 403, "forbidden");

            // Tags, delete (hidden; the content stays), restore, delete, purge (the content goes from the storage).
            var tagged = await Ok<JsonElement>(await owner.PutAsJsonAsync($"{files}/{letterId}/tags", new { tags = new[] { "mail", "kept" } }, Json));
            Assert.Equal(["mail", "kept"], tagged.GetProperty("tags").EnumerateArray().Select(t => t.GetString()));
            await Ok<JsonElement>(await owner.DeleteAsync($"{files}/{letterId}"));
            Assert.True(File.Exists(Path.Combine(archive, "letter.txt")));
            await Problem(await owner.PostAsync($"{files}/{scan.GetProperty("id").GetString()}/purge", null), 409, "conflict");
            await Ok<JsonElement>(await owner.PostAsync($"{files}/{letterId}/restore", null));
            await Ok<JsonElement>(await owner.DeleteAsync($"{files}/{letterId}"));
            Assert.Equal(204, (int)(await owner.PostAsync($"{files}/{letterId}/purge", null)).StatusCode);
            Assert.False(File.Exists(Path.Combine(archive, "letter.txt")));
            await Problem(await viewer.GetAsync($"{files}/{letterId}/content"), 404, "not_found");

            // App files in one request still take their 100 MB, and their files read back.
            var plain = await Ok<JsonElement>(await owner.PostAsync($"{files}?fileName=plain.txt", Body("plain"u8.ToArray())));
            Assert.Equal("plain", await viewer.GetStringAsync($"{files}/{plain.GetProperty("id").GetString()}/content"));

            // A recreate keeps a storage's file (a new id, its content where it is), and App files' with their content.
            await RunSucceedsAsync(owner, id, await Ok<JsonElement>(await owner.PostAsJsonAsync($"{development}/database/recreate", new { confirmed = true }, Json)));
            var after = await Ok<JsonElement>(await viewer.GetAsync(files));
            var scanAfter = after.EnumerateArray().Single(f => f.GetProperty("fileName").GetString() == "scan.bin");
            Assert.Equal("Archive", scanAfter.GetProperty("storage").GetString());
            var scanId = scanAfter.GetProperty("id").GetString()!;
            Assert.Equal(big, await (await viewer.GetAsync($"{files}/{scanId}/content")).Content.ReadAsByteArrayAsync());
            var plainAfter = after.EnumerateArray().Single(f => f.GetProperty("fileName").GetString() == "plain.txt");
            Assert.Equal("plain", await viewer.GetStringAsync($"{files}/{plainAfter.GetProperty("id").GetString()}/content"));
        }
        finally
        {
            if (Directory.Exists(top))
                Directory.Delete(top, recursive: true);
        }
    }

    private static ByteArrayContent Body(byte[] bytes)
    {
        var content = new ByteArrayContent(bytes);
        content.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
        return content;
    }
}
