using System.Net.Http.Json;
using System.Text.Json;
using Ternary.Gears.Licensing;
using static Ternary.Gears.Server.Tests.GearsApp;

namespace Ternary.Gears.Server.Tests;

/// <summary>
/// AI-Studio-Plan step 7, through the running server: a builder's notes are theirs alone, and a
/// project's are its Builders' (a Viewer's aren't).
/// </summary>
[Trait("Category", "Integration")]
public class AiNotesServerTests
{
    [Fact]
    public async Task A_builders_notes_are_theirs_and_a_projects_are_its_builders()
    {
        using var app = new GearsApp(Edition.Enterprise);
        var owner = await app.ActivateAsync();
        var id = (await Ok<JsonElement>(await owner.PostAsJsonAsync("/api/projects", new { name = "Field Desk", provider = "SqlLite" }, Json))).GetProperty("id").GetString()!;
        var builder = await MemberAsync(app, owner, id, "sam@example.com", "Builder");
        var viewer = await MemberAsync(app, owner, id, "vic@example.com", "Viewer");

        var mine = await Ok<JsonElement>(await owner.PostAsJsonAsync("/api/ai/notes", new { text = "I like short page titles." }, Json));
        Assert.Equal("me", mine.GetProperty("about").GetString());
        Assert.Empty((await Ok<JsonElement>(await builder.GetAsync("/api/ai/notes"))).EnumerateArray());
        await Problem(await builder.DeleteAsync($"/api/ai/notes/{mine.GetProperty("id").GetString()}"), 404, "not_found");

        var theirs = await Ok<JsonElement>(await builder.PostAsJsonAsync($"/api/projects/{id}/ai/notes", new { text = "We call it Status, not State." }, Json));
        Assert.Equal("project", theirs.GetProperty("about").GetString());
        Assert.Equal("sam", (await Ok<JsonElement>(await owner.GetAsync($"/api/projects/{id}/ai/notes")))[0].GetProperty("writtenBy").GetString());
        await Problem(await viewer.GetAsync($"/api/projects/{id}/ai/notes"), 403, "forbidden");
        await Problem(await owner.PostAsJsonAsync($"/api/projects/{id}/ai/notes", new { text = " " }, Json), 400, "validation");

        var noteId = theirs.GetProperty("id").GetString();
        Assert.Equal("We call it Status.", (await Ok<JsonElement>(await owner.PutAsJsonAsync($"/api/projects/{id}/ai/notes/{noteId}", new { text = "We call it Status." }, Json)))
            .GetProperty("text").GetString());
        Assert.True((await owner.DeleteAsync($"/api/projects/{id}/ai/notes/{noteId}")).IsSuccessStatusCode);
        Assert.Empty((await Ok<JsonElement>(await owner.GetAsync($"/api/projects/{id}/ai/notes"))).EnumerateArray());
    }
}
