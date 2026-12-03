using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Ternary.Gears.Licensing;
using static Ternary.Gears.Server.Tests.GearsApp;

namespace Ternary.Gears.Server.Tests;

/// <summary>
/// File-Storage-Plan S5 step 4: a record's files, as the Record files component reads them. Files
/// are linked to a record without a File property (as something, or plainly), listed with what
/// they're linked as, and unlinked; a deleted file isn't listed. Viewers read, Editors link.
/// </summary>
public class RecordFilesTests
{
    [Fact]
    public async Task A_records_files_are_linked_listed_and_unlinked()
    {
        using var app = new GearsApp(Edition.Enterprise);
        var owner = await app.ActivateAsync();
        var id = (await Ok<JsonElement>(await owner.PostAsJsonAsync("/api/projects", new { name = "Works", provider = "SqlLite" }, Json))).GetProperty("id").GetString()!;
        await SaveModelAsync(owner, id, new { models = new[] { new { name = "Project", properties = new[] { new { name = "Number", type = "String", maxLength = 20 } } } } });
        var files = $"/api/projects/{id}/environments/development/files";
        async Task<string> Upload(string name) => (await Ok<JsonElement>(await owner.PostAsync($"{files}?fileName={name}", new ByteArrayContent(Encoding.UTF8.GetBytes(name)))))
            .GetProperty("id").GetString()!;
        var plan = await Upload("plan.pdf");
        var photo = await Upload("photo.jpg");
        var gone = await Upload("old.pdf");
        const string record = "6b0596f5419fb6676dc5b240";
        async Task<List<(string Name, string? As)>> Linked(HttpClient client)
            => [.. (await Ok<JsonElement>(await client.GetAsync($"{files}/linked?model=Project&record={record}"))).EnumerateArray()
                .Select(l => (l.GetProperty("file").GetProperty("fileName").GetString()!, l.GetProperty("property").GetString()))];

        var linked = await Ok<JsonElement>(await owner.PostAsJsonAsync($"{files}/{plan}/links", new { model = "Project", record, property = "Drawing" }, Json));
        Assert.Equal(("plan.pdf", "Drawing"), (linked.GetProperty("file").GetProperty("fileName").GetString(), linked.GetProperty("property").GetString()));
        Assert.Contains("Attached", linked.GetProperty("file").GetProperty("status").GetString());
        await Ok<JsonElement>(await owner.PostAsJsonAsync($"{files}/{photo}/links", new { model = "Project", record }, Json));
        await Ok<JsonElement>(await owner.PostAsJsonAsync($"{files}/{gone}/links", new { model = "Project", record }, Json));
        Assert.True((await owner.DeleteAsync($"{files}/{gone}")).IsSuccessStatusCode);
        var viewer = await MemberAsync(app, owner, id, "viewer@example.com", "Viewer");
        Assert.Equal([("photo.jpg", null), ("plan.pdf", "Drawing")], await Linked(viewer));

        // Unlinked: listed no more, and Orphaned; a link that isn't there is 404.
        Assert.True((await owner.DeleteAsync($"{files}/{plan}/links?model=Project&record={record}&property=Drawing")).IsSuccessStatusCode);
        Assert.Equal([("photo.jpg", null)], await Linked(owner));
        Assert.Contains("Orphaned", (await Ok<JsonElement>(await owner.GetAsync(files))).EnumerateArray().Single(f => f.GetProperty("id").GetString() == plan)
            .GetProperty("status").GetString());
        Assert.Equal(404, (int)(await owner.DeleteAsync($"{files}/{plan}/links?model=Project&record={record}&property=Drawing")).StatusCode);

        // Refused: a Viewer linking, a link with no record.
        await Problem(await viewer.PostAsJsonAsync($"{files}/{plan}/links", new { model = "Project", record }, Json), 403, "forbidden");
        await Problem(await owner.PostAsJsonAsync($"{files}/{plan}/links", new { model = "Project", record = "" }, Json), 400, "validation");
        await Problem(await owner.GetAsync($"{files}/linked?model=Project&record="), 400, "validation");
    }
}
