using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Ternary.Gears.Licensing;
using static Ternary.Gears.Server.Tests.GearsApp;

namespace Ternary.Gears.Server.Tests;

/// <summary>
/// File Storage end to end on SQLite: an environment's Project Database file store opened by Gears
/// directly. Unavailable before the database exists; then upload with tags, totals, download, tags,
/// delete (hidden) and restore, purge, and a recreate of the database that keeps the files. Real
/// builds; needs the local package feed.
/// </summary>
[Trait("Category", "Integration")]
public class FileStorageTests
{
    [Fact]
    public async Task Files_are_uploaded_tagged_deleted_restored_purged_and_kept_through_a_recreate()
    {
        Assert.SkipUnless(Directory.Exists(Path.Combine(GearsRoot, "artifacts", "packages")), "Run build/pack-local.ps1 first.");
        using var app = new GearsApp(Edition.Enterprise);
        var owner = await app.ActivateAsync();
        var id = (await Ok<JsonElement>(await owner.PostAsJsonAsync("/api/projects", new { name = "Office", provider = "SqlLite" }, Json))).GetProperty("id").GetString()!;
        var files = $"/api/projects/{id}/environments/development/files";

        // Before the database exists, reading its file store creates nothing.
        var totals = await Ok<JsonElement>(await owner.GetAsync($"{files}/totals"));
        Assert.False(totals.GetProperty("available").GetBoolean());
        Assert.Contains("no database yet", totals.GetProperty("message").GetString());

        await SaveModelAsync(owner, id, new { models = new[] { new { name = "Note", properties = new[] { new { name = "Text", type = "String", maxLength = 100 } } } } });
        totals = await Ok<JsonElement>(await owner.GetAsync($"{files}/totals"));
        Assert.True(totals.GetProperty("available").GetBoolean());
        Assert.Equal(0, totals.GetProperty("files").GetInt32());

        // Upload, with tags.
        var report = await UploadAsync(owner, $"{files}?fileName=report.pdf&tags=Tax,2026,tax", new byte[2048]);
        Assert.Equal(["Tax", "2026"], report.GetProperty("tags").EnumerateArray().Select(t => t.GetString()));
        Assert.Equal("application/pdf", report.GetProperty("mimeType").GetString());
        Assert.False(string.IsNullOrEmpty(report.GetProperty("uploadedBy").GetString()));
        Assert.NotEqual(JsonValueKind.Null, report.GetProperty("uploadedAt").ValueKind);
        var notes = await UploadAsync(owner, $"{files}?fileName=notes.txt", Encoding.UTF8.GetBytes("Remember the milk."));
        var reportId = report.GetProperty("id").GetString()!;
        var notesId = notes.GetProperty("id").GetString()!;

        Assert.Equal(2, (await ListAsync(owner, files)).Count);
        Assert.Equal(["2026", "Tax"], (await Ok<JsonElement>(await owner.GetAsync($"{files}/tags"))).EnumerateArray().Select(t => t.GetString()));
        totals = await Ok<JsonElement>(await owner.GetAsync($"{files}/totals"));
        Assert.Equal(2, totals.GetProperty("files").GetInt32());
        Assert.Equal(2048 + 18, totals.GetProperty("bytes").GetInt64());
        Assert.Equal(["application/pdf", "text/plain"], totals.GetProperty("byType").EnumerateArray().Select(t => t.GetProperty("label").GetString()));
        Assert.Single(totals.GetProperty("byMonth").EnumerateArray());
        Assert.Equal("report.pdf", totals.GetProperty("largest")[0].GetProperty("fileName").GetString());

        // Download, and tags.
        Assert.Equal("Remember the milk.", await owner.GetStringAsync($"{files}/{notesId}/content"));
        var tagged = await Ok<JsonElement>(await owner.PutAsJsonAsync($"{files}/{notesId}/tags", new { tags = new[] { "Notes", " notes " } }, Json));
        Assert.Equal(["Notes"], tagged.GetProperty("tags").EnumerateArray().Select(t => t.GetString()));

        // Purging needs a delete first; a delete hides the file, and it can be restored.
        Assert.Equal(HttpStatusCode.Conflict, (await owner.PostAsync($"{files}/{reportId}/purge", null)).StatusCode);
        var deleted = await Ok<JsonElement>(await owner.DeleteAsync($"{files}/{reportId}"));
        Assert.Contains("Deleted", deleted.GetProperty("status").GetString());
        Assert.False(string.IsNullOrEmpty(deleted.GetProperty("deletedBy").GetString()));
        Assert.Equal(["notes.txt"], (await ListAsync(owner, files)).Select(f => f.GetProperty("fileName").GetString()));
        Assert.Equal(["report.pdf"], (await ListAsync(owner, $"{files}?deleted=true")).Select(f => f.GetProperty("fileName").GetString()));
        totals = await Ok<JsonElement>(await owner.GetAsync($"{files}/totals"));
        Assert.Equal(1, totals.GetProperty("deletedFiles").GetInt32());
        Assert.Equal(2048, totals.GetProperty("deletedBytes").GetInt64());
        var restored = await Ok<JsonElement>(await owner.PostAsync($"{files}/{reportId}/restore", null));
        Assert.Equal("None", restored.GetProperty("status").GetString());
        Assert.Equal(2, (await ListAsync(owner, files)).Count);

        // A recreate empties the database, but keeps the file store's files, with their details.
        var run = await RunSucceedsAsync(owner, id, await Ok<JsonElement>(await owner.PostAsJsonAsync($"/api/projects/{id}/environments/development/database/recreate",
            new { confirmed = true }, Json)));
        Assert.Contains("Wrote back 2 files", run.GetProperty("log").GetString());
        var kept = await ListAsync(owner, files);
        Assert.Equal(["notes.txt", "report.pdf"], kept.Select(f => f.GetProperty("fileName").GetString()).Order());
        var keptNotes = kept.Single(f => f.GetProperty("fileName").GetString() == "notes.txt");
        Assert.Equal(["Notes"], keptNotes.GetProperty("tags").EnumerateArray().Select(t => t.GetString()));
        Assert.Equal(notes.GetProperty("uploadedAt").GetDateTime(), keptNotes.GetProperty("uploadedAt").GetDateTime(), TimeSpan.FromSeconds(1));
        notesId = keptNotes.GetProperty("id").GetString()!;
        Assert.Equal("Remember the milk.", await owner.GetStringAsync($"{files}/{notesId}/content"));

        // Purged for good.
        await Ok<JsonElement>(await owner.DeleteAsync($"{files}/{notesId}"));
        Assert.Equal(HttpStatusCode.NoContent, (await owner.PostAsync($"{files}/{notesId}/purge", null)).StatusCode);
        Assert.Empty(await ListAsync(owner, $"{files}?deleted=true"));
        Assert.Equal(HttpStatusCode.NotFound, (await owner.GetAsync($"{files}/{notesId}/content")).StatusCode);
    }

    private static async Task<JsonElement> UploadAsync(HttpClient client, string url, byte[] content)
        => await Ok<JsonElement>(await client.PostAsync(url, new ByteArrayContent(content)));

    private static async Task<List<JsonElement>> ListAsync(HttpClient client, string url)
        => [.. (await Ok<JsonElement>(await client.GetAsync(url))).EnumerateArray()];
}
