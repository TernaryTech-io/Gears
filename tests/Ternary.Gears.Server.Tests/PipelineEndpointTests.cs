using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Ternary.Data;
using Ternary.Gears.Licensing;
using Ternary.Gears.Records;
using Ternary.Gears.Workspaces;
using static Ternary.Gears.Server.Tests.GearsApp;

namespace Ternary.Gears.Server.Tests;

/// <summary>
/// Automation A3, step 1: the pipelines in .gears/pipelines, which the canvas edits. A save commits
/// to Development without a build; a file that's broken is refused, and node types the palette
/// doesn't have (Gears' own, the node packages', a Worker's) are reported but saved; other
/// environments read theirs at their commit.
/// </summary>
public class PipelineEndpointTests
{
    private static object Greetings(string name = "greetings", string greetType = "Greet") => new
    {
        pipeline = new
        {
            name,
            description = "Greets everyone.",
            stages = new[] { new { id = "organize", name = "Organize" }, new { id = "transform", name = "Transform & Map" } },
            nodes = new object[]
            {
                new { id = "split", type = "SplitNames", stage = "organize", position = new { x = 40.0, y = 64.0 } },
                new { id = "greet", type = greetType, stage = "transform", worker = "greeter", settings = new { greeting = "Hi" } }
            },
            connections = new[] { new { from = "split", output = "Name", to = "greet" } }
        }
    };

    [Fact]
    public async Task Pipelines_are_saved_as_files_and_commits_on_development()
    {
        using var app = new GearsApp(Edition.Enterprise);
        var owner = await app.ActivateAsync();
        var id = (await Ok<JsonElement>(await owner.PostAsJsonAsync("/api/projects", new { name = "Mill", provider = "SqlLite" }, Json))).GetProperty("id").GetString()!;
        await Problem(await owner.PostAsJsonAsync($"/api/projects/{id}/pipelines", Greetings(), Json), 409, "conflict");
        await SaveModelAsync(owner, id, new { models = new[] { new { name = "Person", relations = Array.Empty<object>(), properties = new object[] { new { name = "Name", type = "String", nullable = false, required = true, maxLength = 100 } } } } });
        var viewer = await MemberAsync(app, owner, id, "viewer@example.com", "Viewer");
        await AddEnvironmentsAsync(owner, id, "Testing");

        Assert.Empty((await Ok<JsonElement>(await viewer.GetAsync($"/api/projects/{id}/pipelines"))).GetProperty("pipelines").EnumerateArray());
        await Problem(await viewer.PostAsJsonAsync($"/api/projects/{id}/pipelines", Greetings(), Json), 403, "forbidden");

        // Saved as a file at the head of Development, which stays applied.
        var saved = await owner.PostAsJsonAsync($"/api/projects/{id}/pipelines", Greetings(), Json);
        Assert.Equal(System.Net.HttpStatusCode.Created, saved.StatusCode);
        var state = await saved.Content.ReadFromJsonAsync<JsonElement>(Json);
        var commit = state.GetProperty("commit").GetString();
        // The project has neither node type (no node package, no Worker in its code): reported, and saved anyway.
        Assert.Equal(["nodes[split]", "nodes[greet]"], state.GetProperty("issues").EnumerateArray()
            .Where(i => i.GetProperty("code").GetString() == "node-type").Select(i => i.GetProperty("path").GetString()));
        var development = await Ok<JsonElement>(await owner.GetAsync($"/api/projects/{id}/environments/development"));
        Assert.Equal(commit, development.GetProperty("appliedCommit").GetString());
        var project = app.Services.GetRequiredService<IDataSourceProvider<IGearsRecord, Key>>().Find<GearsProject>(q => q.ToList()).Single(p => p.Id.ToString() == id);
        var root = app.Services.GetRequiredService<ProjectWorkspace>().Root(project);
        var file = File.ReadAllText(Path.Combine(root, ".gears", "pipelines", "greetings.json"));
        Assert.DoesNotContain("\r", file);
        Assert.Contains("\"worker\": \"greeter\"", file);
        Assert.Contains("\"x\": 40", file); // where the canvas drew it
        Assert.Equal(1, System.Text.RegularExpressions.Regex.Count(file, "\"position\"")); // and none for a node it lays out

        var list = await Ok<JsonElement>(await viewer.GetAsync($"/api/projects/{id}/pipelines"));
        var summary = Assert.Single(list.GetProperty("pipelines").EnumerateArray());
        Assert.Equal(("greetings", "Greets everyone.", 2, 1), (summary.GetProperty("name").GetString(), summary.GetProperty("description").GetString(),
            summary.GetProperty("nodes").GetInt32(), summary.GetProperty("connections").GetInt32()));
        Assert.Equal(["default", "greeter"], summary.GetProperty("workers").EnumerateArray().Select(w => w.GetString()));
        var one = await Ok<JsonElement>(await viewer.GetAsync($"/api/projects/{id}/pipelines/GREETINGS"));
        Assert.Equal("Hi", one.GetProperty("pipeline").GetProperty("nodes")[1].GetProperty("settings").GetProperty("greeting").GetString());
        await Problem(await viewer.GetAsync($"/api/projects/{id}/pipelines/nowhere"), 404, "not_found");

        // Broken as a file: refused.
        await Problem(await owner.PostAsJsonAsync($"/api/projects/{id}/pipelines", Greetings("no spaces please"), Json), 400, "validation");
        await Problem(await owner.PostAsJsonAsync($"/api/projects/{id}/pipelines", new
        {
            pipeline = new { name = "twins", nodes = new[] { new { id = "a", type = "X" }, new { id = "a", type = "Y" } }, connections = Array.Empty<object>() }
        }, Json), 400, "validation");
        await Problem(await owner.PostAsJsonAsync($"/api/projects/{id}/pipelines", new
        {
            pipeline = new { name = "astray", nodes = new[] { new { id = "a", type = "X" } }, connections = new[] { new { from = "a", output = "Success", to = "b" } } }
        }, Json), 400, "validation");
        await Problem(await owner.PostAsJsonAsync($"/api/projects/{id}/pipelines", Greetings(), Json), 409, "conflict");

        // Before any Worker build, Gears' own node types are offered, with their kinds.
        var standard = await Ok<JsonElement>(await viewer.GetAsync($"/api/projects/{id}/nodes"));
        Assert.False(standard.GetProperty("described").GetBoolean());
        Assert.Contains(standard.GetProperty("nodeTypes").EnumerateArray(),
            t => t.GetProperty("key").GetString() == "Map" && t.GetProperty("standard").GetBoolean() && t.GetProperty("kind").GetString() == "Transform");

        // With a catalog (as a Worker build leaves one), node types it lacks are reported, and saved.
        app.Services.GetRequiredService<IDataSourceProvider<IGearsRecord, Key>>().Insert(new GearsNodeCatalog
        {
            ProjectId = project.Id, Commit = "built-earlier", Described = DateTime.UtcNow,
            Json = """{"nodeTypes":[{"key":"SplitNames","name":"Split names","gather":"Item","changesShape":false,"outputs":["Success","Failure","Name"],"settings":[]},{"key":"Greet","name":"Greet","gather":"Item","changesShape":false,"outputs":["Success","Failure"],"settings":[{"name":"greeting","type":"text","label":"Greeting","required":false}]}],"pipelines":[],"unreadable":[]}"""
        });
        var nodes = await Ok<JsonElement>(await viewer.GetAsync($"/api/projects/{id}/nodes"));
        Assert.True(nodes.GetProperty("described").GetBoolean());
        Assert.Equal("built-earlier", nodes.GetProperty("builtAt").GetString());
        // The Worker's own beside the standard ones.
        var keys = nodes.GetProperty("nodeTypes").EnumerateArray().Select(t => t.GetProperty("key").GetString()).ToList();
        Assert.Contains("Greet", keys);
        Assert.Contains("Validate", keys);
        var draft = await Ok<JsonElement>(await owner.PutAsJsonAsync($"/api/projects/{id}/pipelines/greetings", Greetings(greetType: "Translate"), Json));
        var issue = Assert.Single(draft.GetProperty("issues").EnumerateArray());
        Assert.Equal(("node-type", "nodes[greet]", "Error"), (issue.GetProperty("code").GetString(), issue.GetProperty("path").GetString(), issue.GetProperty("severity").GetString()));
        Assert.Contains("\"Translate\"", File.ReadAllText(Path.Combine(root, ".gears", "pipelines", "greetings.json")));
        var check = await Ok<JsonElement>(await viewer.PostAsJsonAsync($"/api/projects/{id}/pipelines/check", new
        {
            pipeline = new { name = "x", nodes = new[] { new { id = "split", type = "SplitNames" }, new { id = "g", type = "Greet" } }, connections = new[] { new { from = "split", output = "Nope", to = "g" } } }
        }, Json));
        Assert.Equal("output", Assert.Single(check.EnumerateArray()).GetProperty("code").GetString());

        // Renamed, then deleted: each a commit.
        await Ok<JsonElement>(await owner.PutAsJsonAsync($"/api/projects/{id}/pipelines/greetings", Greetings("welcomes"), Json));
        Assert.False(File.Exists(Path.Combine(root, ".gears", "pipelines", "greetings.json")));
        Assert.Equal(["welcomes"], (await Ok<JsonElement>(await viewer.GetAsync($"/api/projects/{id}/pipelines"))).GetProperty("pipelines").EnumerateArray()
            .Select(p => p.GetProperty("name").GetString()));
        await Problem(await viewer.DeleteAsync($"/api/projects/{id}/pipelines/welcomes"), 403, "forbidden");
        await Ok<JsonElement>(await owner.DeleteAsync($"/api/projects/{id}/pipelines/welcomes"));
        Assert.Empty((await Ok<JsonElement>(await viewer.GetAsync($"/api/projects/{id}/pipelines"))).GetProperty("pipelines").EnumerateArray());
        await Problem(await owner.DeleteAsync($"/api/projects/{id}/pipelines/welcomes"), 404, "not_found");

        // Testing has its own commit, with nothing promoted yet.
        var testing = await Ok<JsonElement>(await viewer.GetAsync($"/api/projects/{id}/pipelines?environment=testing"));
        Assert.Equal(JsonValueKind.Null, testing.GetProperty("commit").ValueKind);
        Assert.Empty(testing.GetProperty("pipelines").EnumerateArray());
    }
}
