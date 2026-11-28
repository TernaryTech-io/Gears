using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Ternary.Gears.Ai;
using Ternary.Gears.Core.Tests;
using Ternary.Gears.Licensing;
using static Ternary.Gears.Core.Tests.FakeAiProvider;
using static Ternary.Gears.Server.Tests.GearsApp;

namespace Ternary.Gears.Server.Tests;

/// <summary>
/// AI-Studio-Plan step 6, through the running server: "What do you want to build?". A planning turn
/// proposes a plan (no project yet); the approved plan makes the project, the AI builds all of it as
/// one change, and Gears builds it, so its pages read its sample data. Real builds; needs the
/// package feed. A minute or two.
/// </summary>
[Trait("Category", "Integration")]
public class AiScaffoldServerTests
{
    private const string Plan = """
        { "plan": { "name": "Field Desk", "models": [ { "name": "Customer", "details": [ "Name" ] }, { "name": "Job", "details": [ "Title", "Customer" ] } ],
          "pickLists": [], "pages": [ { "name": "Jobs" } ], "workflows": [], "sampleData": true } }
        """;

    private static List<JsonElement> Events(string body)
        => [.. body.Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(l => JsonDocument.Parse(l).RootElement)];

    private static string? TextOf(List<JsonElement> events, string type)
        => events.FirstOrDefault(e => e.GetProperty("type").GetString() == type) is { ValueKind: JsonValueKind.Object } e && e.TryGetProperty("text", out var t) ? t.GetString() : null;

    [Fact]
    public async Task A_plan_becomes_a_built_project_with_its_samples()
    {
        Assert.SkipUnless(Directory.Exists(Path.Combine(GearsRoot, "artifacts", "packages")) || Environment.GetEnvironmentVariable("GEARS_PACKAGE_FEED") is { Length: > 0 },
            "Run build/pack-local.ps1 first.");
        var provider = new FakeAiProvider(
            // Planning.
            new Tool("propose_plan", Plan), new Text("Here's a first version."),
            // Building it.
            new Tool("save_model", """{ "model": { "name": "Customer", "properties": [ { "name": "Name", "type": "String", "required": true, "maxLength": 100 } ] } }"""),
            new Tool("save_model", """{ "model": { "name": "Job", "properties": [ { "name": "Title", "type": "String", "required": true, "maxLength": 200 } ], "relations": [ { "name": "Customer", "kind": "HasOne", "target": "Customer" } ] } }"""),
            new Tool("save_samples", """{ "model": "Customer", "records": [ { "ref": "acme", "Name": "Acme Plumbing" } ] }"""),
            new Tool("save_samples", """{ "model": "Job", "records": [ { "Title": "Fix the boiler", "Customer": "acme" }, { "Title": "Fit a sink", "Customer": "acme" } ] }"""),
            new Tool("save_page", """
                { "page": { "name": "Jobs", "data": [ { "name": "jobs", "model": "Job", "filters": [] } ],
                  "components": [ { "type": "table", "name": "jobsTable", "layout": { "x": 0, "y": 0, "w": 12, "h": 40 }, "props": { "data": { "item": "jobs", "pageSize": 25 } } } ] } }
                """),
            new Tool("save_menu", """{ "menu": { "menu": [ { "name": "Jobs" } ] } }"""),
            new Tool("check_project", "{}"),
            new Text("Field Desk has customers and their jobs, a Jobs page in the menu, and samples to try."));
        using var app = new GearsApp(Edition.Enterprise, services => services.AddHttpClient(GearsAi.ClientName).ConfigurePrimaryHttpMessageHandler(() => provider));
        var owner = await app.ActivateAsync();
        await Ok<JsonElement>(await owner.PutAsJsonAsync("/api/ai/settings", new { enabled = true, protocol = "Messages", apiKey = "sk-ant-test", model = "claude-opus-5-5", access = "Builders" }, Json));

        // Planning: a plan, and no project.
        var planned = Events(await (await owner.PostAsJsonAsync("/api/ai/plan", new { message = "A field desk for jobs and customers." }, Json)).Content.ReadAsStringAsync());
        var plan = JsonDocument.Parse(TextOf(planned, "plan")!).RootElement;
        Assert.Equal("Field Desk", plan.GetProperty("name").GetString());
        Assert.Empty((await Ok<JsonElement>(await owner.GetAsync("/api/projects"))).EnumerateArray());

        // Approved: the project's made, built by the AI as one change, then built.
        var made = Events(await (await owner.PostAsJsonAsync("/api/ai/scaffold", new { name = "Field Desk", provider = "SqlLite", plan, build = true }, Json)).Content.ReadAsStringAsync());
        Assert.Equal(["project"], made.Take(1).Select(e => e.GetProperty("type").GetString()));
        var id = TextOf(made, "project")!;
        Assert.Equal("AI: Add the model Customer, add the model Job, add the sample data for Customer and 3 more", TextOf(made, "saved"));
        Assert.Null(TextOf(made, "error"));
        var buildId = TextOf(made, "build")!;
        Assert.Equal("done", made[^1].GetProperty("type").GetString());

        // What the scaffold turn was told: the plan, to build.
        Assert.Contains("Build this new project, Field Desk", provider.Requests[2].Body["messages"]!.ToJsonString());

        var run = await RunSucceedsAsync(owner, id, JsonDocument.Parse($$"""{ "run": { "id": "{{buildId}}" } }""").RootElement);
        Assert.Contains("Loaded the sample data: 1 Customer, 2 Job.", run.GetProperty("log").GetString());
        var jobs = await Ok<JsonElement>(await owner.PostAsJsonAsync($"/api/projects/{id}/environments/development/page-data", new { page = "Jobs", item = "jobs", skip = 0, take = 25 }, Json));
        Assert.Equal(2, jobs.GetProperty("rows").GetArrayLength());
        Assert.Equal("Field Desk", (await Ok<JsonElement>(await owner.GetAsync($"/api/projects/{id}"))).GetProperty("name").GetString());
    }
}
