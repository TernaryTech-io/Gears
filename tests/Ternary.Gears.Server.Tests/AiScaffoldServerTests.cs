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
/// proposes a plan (no project yet); the approved plan makes the project, the AI builds it step by
/// step (AI-Build-Quality-Plan step 6), each step its own change, and Gears builds it, so its pages
/// read its sample data. Real builds; needs the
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
            // Building it, step by step: the models,
            new Tool("save_model", """{ "model": { "name": "Customer", "properties": [ { "name": "Name", "type": "String", "required": true, "maxLength": 100 } ] } }"""),
            new Tool("save_model", """{ "model": { "name": "Job", "properties": [ { "name": "Title", "type": "String", "required": true, "maxLength": 200 } ], "relations": [ { "name": "Customer", "kind": "HasOne", "target": "Customer" } ] } }"""),
            new Text("Made Customer and Job."),
            // the sample data,
            new Tool("save_samples", """{ "model": "Customer", "records": [ { "ref": "acme", "Name": "Acme Plumbing" } ] }"""),
            new Tool("save_samples", """{ "model": "Job", "records": [ { "Title": "Fix the boiler", "Customer": "acme" }, { "Title": "Fit a sink", "Customer": "acme" } ] }"""),
            new Text("Added a customer and two jobs."),
            // the page,
            new Tool("save_page", """
                { "page": { "name": "Jobs", "data": [ { "name": "jobs", "model": "Job", "filters": [] } ],
                  "components": [ { "type": "table", "name": "jobsTable", "layout": { "x": 0, "y": 0, "w": 12, "h": 40 }, "props": { "data": { "item": "jobs", "pageSize": 25 } } } ] } }
                """),
            new Text("Made the Jobs page."),
            // the menu,
            new Tool("save_menu", """{ "menu": { "menu": [ { "name": "Jobs" } ] } }"""),
            new Text("Put Jobs in the menu."),
            // and the last check.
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

        // Approved: the project's made, built by the AI step by step, each step its own change, then built.
        var made = Events(await (await owner.PostAsJsonAsync("/api/ai/scaffold", new { name = "Field Desk", provider = "SqlLite", plan, build = true }, Json)).Content.ReadAsStringAsync());
        Assert.Equal(["project", "staged"], made.Take(2).Select(e => e.GetProperty("type").GetString()));
        var id = TextOf(made, "project")!;
        Assert.Equal(["AI: Add the model Customer, add the model Job", "AI: Add the sample data for Customer, add the sample data for Job", "AI: Add the page Jobs", "AI: Change the menu"],
            made.Where(e => e.GetProperty("type").GetString() == "saved").Select(e => e.GetProperty("text").GetString()));
        Assert.Null(TextOf(made, "error"));
        var buildId = TextOf(made, "build")!;
        Assert.Equal("done", made[^1].GetProperty("type").GetString());

        // What the first step was told: the plan, and its part of it.
        Assert.Contains("step 1 of 5: The pick lists and models", provider.Requests[2].Body["messages"]!.ToJsonString());
        // The build, kept: every step done; carrying it on has nothing left to do.
        var latest = await Ok<JsonElement>(await owner.GetAsync($"/api/projects/{id}/ai/builds/latest"));
        Assert.Equal("Done", latest.GetProperty("state").GetString());
        Assert.All(latest.GetProperty("steps").EnumerateArray(), s => Assert.Equal("Done", s.GetProperty("state").GetString()));
        Assert.Equal(5, latest.GetProperty("steps").GetArrayLength());

        var run = await RunSucceedsAsync(owner, id, JsonDocument.Parse($$"""{ "run": { "id": "{{buildId}}" } }""").RootElement);
        Assert.Contains("Loaded the sample data: 1 Customer, 2 Job.", run.GetProperty("log").GetString());
        var jobs = await Ok<JsonElement>(await owner.PostAsJsonAsync($"/api/projects/{id}/environments/development/page-data", new { page = "Jobs", item = "jobs", skip = 0, take = 25 }, Json));
        Assert.Equal(2, jobs.GetProperty("rows").GetArrayLength());
        Assert.Equal("Field Desk", (await Ok<JsonElement>(await owner.GetAsync($"/api/projects/{id}"))).GetProperty("name").GetString());
    }
}
