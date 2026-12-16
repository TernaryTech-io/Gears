using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Ternary.Gears.Licensing;
using static Ternary.Gears.Server.Tests.GearsApp;

namespace Ternary.Gears.Server.Tests;

/// <summary>
/// File-Storage-Plan S8 step 6: Start from a template. The templates are listed by kind; building
/// one gives an ordinary definition (unsaved) with what a check finds, which saves like any other.
/// A value it needs, and a Viewer, are refused.
/// </summary>
public class AutomationTemplateRouteTests
{
    [Fact]
    public async Task Templates_are_listed_by_kind_and_built_into_definitions_that_save()
    {
        using var app = new GearsApp(Edition.Enterprise);
        var owner = await app.ActivateAsync();
        var id = (await Ok<JsonElement>(await owner.PostAsJsonAsync("/api/projects", new { name = "Templates", provider = "Sqlite" }, Json))).GetProperty("id").GetString()!;
        await SaveModelAsync(owner, id, new { models = new[] { new { name = "Note", properties = new[] { new { name = "Text", type = "String", maxLength = 100 } } } } });
        var viewer = await MemberAsync(app, owner, id, "viewer@example.com", "Viewer");
        var templates = $"/api/projects/{id}/automation-templates";

        Assert.Equal(["backup", "index", "orphans", "tiering"], (await Ok<JsonElement>(await owner.GetAsync($"{templates}?kind=pipeline"))).EnumerateArray()
            .Select(t => t.GetProperty("id").GetString()).Order());
        var intake = Assert.Single((await Ok<JsonElement>(await owner.GetAsync($"{templates}?kind=workflow"))).EnumerateArray());
        Assert.Contains(intake.GetProperty("parameters").EnumerateArray(), p => p.GetProperty("name").GetString() == "pattern" && p.GetProperty("required").GetBoolean());

        var built = await Ok<JsonElement>(await owner.PostAsJsonAsync($"{templates}/tiering", new { name = "to-cold", values = new { to = "App files", days = "30" } }, Json));
        Assert.DoesNotContain(built.GetProperty("issues").EnumerateArray(), i => i.GetProperty("severity").GetString() == "Error");
        var pipeline = built.GetProperty("pipeline");
        Assert.Equal("to-cold", pipeline.GetProperty("name").GetString());
        Assert.Equal(["daily", "list", "move", "now"], pipeline.GetProperty("nodes").EnumerateArray().Select(n => n.GetProperty("id").GetString()).Order());
        // An ordinary definition: it saves as any pipeline does.
        var saved = await Ok<JsonElement>(await owner.PostAsJsonAsync($"/api/projects/{id}/pipelines", new { pipeline }, Json));
        Assert.Equal("to-cold", saved.GetProperty("pipeline").GetProperty("name").GetString());

        await Problem(await owner.PostAsJsonAsync($"{templates}/tiering", new { name = "x", values = new { } }, Json), 400, "validation");
        await Problem(await owner.PostAsJsonAsync($"{templates}/nothing", new { name = "x" }, Json), 404, "not_found");
        Assert.Equal(HttpStatusCode.Forbidden, (await viewer.PostAsJsonAsync($"{templates}/tiering", new { name = "x", values = new { to = "App files" } }, Json)).StatusCode);
    }
}
