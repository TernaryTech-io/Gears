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
/// AI-Studio-Plan step 8, the exit test, with a scripted provider (no key, no cost). An administrator
/// sets up the provider and tests it; a builder describes an app and gets a plan; the approved plan
/// becomes a project (pick list, models, sample data, a list page that opens a record's page, the
/// menu, a workflow, and a note the AI keeps), built so its pages read the samples; a follow-up chat
/// in the Model Builder starts with that note and adds a field and its samples as one more change,
/// which the next build loads. Every AI change is its own commit, marked as the AI's; the month's
/// tokens are counted, and a limit stops the chats. Real builds; needs the package feed. Minutes.
/// </summary>
[Trait("Category", "Integration")]
public class AiStudioExitTests
{
    private const string Plan = """
        { "plan": { "name": "Field Desk", "description": "Jobs for customers, scheduled by the day.",
          "models": [ { "name": "Customer", "details": [ "Name" ] }, { "name": "Job", "details": [ "Title", "Due", "Customer", "Status" ] } ],
          "pickLists": [ { "name": "JobStatus", "details": [ "open", "done" ] } ],
          "pages": [ { "name": "Jobs" }, { "name": "Job" } ], "workflows": [ { "name": "Remind" } ], "sampleData": true } }
        """;

    private static string Job(bool priority) => $$"""
        { "model": { "name": "Job", "properties": [ { "name": "Title", "type": "String", "required": true, "maxLength": 200 }, { "name": "Due", "type": "Date", "nullable": true }
          {{(priority ? """, { "name": "Priority", "type": "Int", "nullable": true }""" : "")}} ],
          "relations": [ { "name": "Customer", "kind": "HasOne", "target": "Customer" }, { "name": "Status", "kind": "HasOne", "target": "JobStatus" } ] } }
        """;

    private static string Jobs(bool priority) => $$"""
        { "model": "Job", "records": [
          { "ref": "boiler", "Title": "Fix the boiler", "Due": "2026-12-03", "Customer": "acme", "Status": "open"{{(priority ? """, "Priority": 1""" : "")}} },
          { "ref": "sink", "Title": "Fit a sink", "Customer": "birch", "Status": "done"{{(priority ? """, "Priority": 3""" : "")}} },
          { "ref": "rads", "Title": "Bleed the radiators", "Customer": "acme", "Status": "open"{{(priority ? """, "Priority": 2""" : "")}} } ] }
        """;

    private const string JobsPage = """
        { "page": { "name": "Jobs", "props": { "title": "Jobs" }, "data": [ { "name": "jobs", "model": "Job", "sort": { "field": "Due" }, "filters": [] } ],
          "components": [ { "type": "table", "name": "jobsTable", "layout": { "x": 0, "y": 0, "w": 12, "h": 40 }, "props": { "data": { "item": "jobs", "pageSize": 25 } },
            "events": [ { "event": "rowClick", "action": "goTo", "params": { "page": "Job", "values": { "id": "{{ jobsTable.selectedRow.Id }}" } } } ] } ] } }
        """;

    private const string JobPage = """
        { "page": { "name": "Job", "params": [ { "name": "id", "type": "text" } ], "props": { "title": "{{ page.record.Title }}" },
          "data": [ { "name": "job", "model": "Job", "one": true, "recordId": "{{ page.params.id }}", "pageRecord": true, "filters": [] } ],
          "components": [ { "type": "text", "name": "due", "layout": { "x": 0, "y": 0, "w": 12, "h": 5 }, "props": { "value": "Due {{ page.record.Due }}" } } ] } }
        """;

    private const string Remind = """
        { "workflow": { "name": "Remind", "nodes": [ { "id": "start", "type": "ManualTrigger", "settings": {} },
          { "id": "mail", "type": "Email", "settings": { "to": "office@example.com", "subject": "Jobs to do", "body": "Look at the board." } } ],
          "connections": [ { "from": "start", "output": "success", "to": "mail" } ] } }
        """;

    private static List<JsonElement> Events(string body) => [.. body.Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(l => JsonDocument.Parse(l).RootElement)];

    private static string? TextOf(List<JsonElement> events, string type)
        => events.LastOrDefault(e => e.GetProperty("type").GetString() == type) is { ValueKind: JsonValueKind.Object } e && e.TryGetProperty("text", out var t) ? t.GetString() : null;

    private static List<string?> Column(JsonElement result, string name)
    {
        var index = result.GetProperty("columns").EnumerateArray().Select(c => c.GetProperty("name").GetString()).ToList().IndexOf(name);
        Assert.True(index >= 0, $"No column {name}.");
        return [.. result.GetProperty("rows").EnumerateArray().Select(r => r[index].ValueKind == JsonValueKind.Null ? null : r[index].ToString())];
    }

    [Fact]
    public async Task A_described_app_is_planned_made_built_and_refined_by_chat()
    {
        Assert.SkipUnless(Directory.Exists(Path.Combine(GearsRoot, "artifacts", "packages")) || Environment.GetEnvironmentVariable("GEARS_PACKAGE_FEED") is { Length: > 0 },
            "Run build/pack-local.ps1 first.");
        var provider = new FakeAiProvider(
            // The connection test.
            new Tool("gears_ping", """{ "word": "gears" }"""), new Text("The connection works."),
            // Planning.
            new Tool("propose_plan", Plan), new Text("Here's a first version."),
            // The scaffold.
            new Tool("gears_overview", "{}"),
            new Tool("save_dataset", """{ "dataset": { "name": "JobStatus", "values": [ { "value": "open", "display": "Open" }, { "value": "done", "display": "Done" } ] } }"""),
            new Tool("save_model", """{ "model": { "name": "Customer", "properties": [ { "name": "Name", "type": "String", "required": true, "maxLength": 100 } ] } }"""),
            new Tool("save_model", Job(priority: false)),
            new Text("Made JobStatus, Customer and Job."),
            new Tool("save_samples", """{ "model": "Customer", "records": [ { "ref": "acme", "Name": "Acme Plumbing" }, { "ref": "birch", "Name": "Birch & Co" } ] }"""),
            new Tool("save_samples", Jobs(priority: false)),
            new Text("Added two customers and three jobs."),
            // The Jobs page goes to one not made yet: refused, and the fix.
            new Tool("save_page", JobsPage), new Tool("save_page", JobPage), new Tool("save_page", JobsPage),
            new Text("Made Jobs, and the Job page it opens."),
            new Text("The Job page is made already."),
            new Tool("save_menu", """{ "menu": { "menu": [ { "name": "Jobs" } ], "hidden": [ "Job" ] } }"""),
            new Text("Jobs is in the menu; Job is hidden."),
            new Tool("save_workflow", Remind),
            new Tool("remember", """{ "text": "Jobs are scheduled by the day, not the hour.", "about": "project" }"""),
            new Text("Made Remind."),
            new Tool("check_project", "{}"),
            new Text("Field Desk: customers and their jobs, a Jobs page that opens each job, a Remind workflow, and samples to try."),
            // The follow-up chat in the Model Builder.
            new Tool("get_model", """{ "name": "Job" }"""), new Tool("save_model", Job(priority: true)), new Tool("save_samples", Jobs(priority: true)),
            new Text("Jobs have a Priority now, and the samples have one each. Build to add the column."));
        using var app = new GearsApp(Edition.Enterprise, services => services.AddHttpClient(GearsAi.ClientName).ConfigurePrimaryHttpMessageHandler(() => provider));
        var admin = await app.ActivateAsync();
        var builder = await MemberAsync(app, admin, null, "sam@example.com", null);

        // ---- Administration › AI: set up, tested, on ----
        var settings = new { enabled = true, protocol = "Messages", apiKey = "sk-ant-test", model = "claude-opus-5-5", access = "Builders" };
        var tested = await Ok<JsonElement>(await admin.PostAsJsonAsync("/api/ai/test", new { settings }, Json));
        Assert.True(tested.GetProperty("calledTool").GetBoolean(), tested.ToString());
        await Ok<JsonElement>(await admin.PutAsJsonAsync("/api/ai/settings", settings, Json));
        Assert.True((await Ok<JsonElement>(await builder.GetAsync("/api/ai/status"))).GetProperty("available").GetBoolean());

        // ---- What do you want to build? A plan, then the project ----
        var planned = Events(await (await builder.PostAsJsonAsync("/api/ai/plan", new { message = "A field desk: customers, jobs with a status, a reminder." }, Json)).Content.ReadAsStringAsync());
        var plan = JsonDocument.Parse(TextOf(planned, "plan")!).RootElement;
        var made = Events(await (await builder.PostAsJsonAsync("/api/ai/scaffold", new { name = "Field Desk", provider = "SqlLite", plan, build = true }, Json)).Content.ReadAsStringAsync());
        var id = TextOf(made, "project")!;
        Assert.Null(TextOf(made, "error"));
        // The refused page, then its fix: what Gears said came back to the AI.
        var refused = made.First(e => e.GetProperty("type").GetString() == "result" && e.TryGetProperty("saved", out var s) && s.ValueKind == JsonValueKind.False);
        Assert.Contains("Job", refused.GetProperty("text").GetString());
        // Built step by step (AI-Build-Quality-Plan step 6): each step that changed something, its own change.
        Assert.Equal(["AI: Add the dataset JobStatus, add the model Customer, add the model Job", "AI: Add the sample data for Customer, add the sample data for Job",
            "AI: Add the page Job, add the page Jobs", "AI: Change the menu", "AI: Add the workflow Remind"],
            made.Where(e => e.GetProperty("type").GetString() == "saved").Select(e => e.GetProperty("text").GetString()));

        var built = await RunSucceedsAsync(builder, id, JsonDocument.Parse($$"""{ "run": { "id": "{{TextOf(made, "build")}}" } }""").RootElement);
        Assert.Contains("Loaded the sample data: 2 Customer, 3 Job.", built.GetProperty("log").GetString());

        // ---- The app reads them: the Jobs page lists the jobs; the Job page loads one ----
        var data = $"/api/projects/{id}/environments/development/page-data";
        async Task<JsonElement> ReadAsync(string page, string item, object? values = null)
            => await Ok<JsonElement>(await builder.PostAsJsonAsync(data, new { page, item, values, skip = 0, take = 25, timeZone = "UTC" }, Json));
        var jobs = await ReadAsync("Jobs", "jobs");
        Assert.Equal(["Bleed the radiators", "Fit a sink", "Fix the boiler"], Column(jobs, "Title").Order());
        var boiler = Column(jobs, "Id")[Column(jobs, "Title").IndexOf("Fix the boiler")]!;
        Assert.Equal(["Fix the boiler"], Column(await ReadAsync("Job", "job", new Dictionary<string, object> { ["$record"] = boiler }), "Title"));
        var workflows = await Ok<JsonElement>(await builder.GetAsync($"/api/projects/{id}/workflows"));
        Assert.Equal("Remind", workflows.GetProperty("pipelines")[0].GetProperty("name").GetString());
        // The note it kept, and what the project is for, from the plan.
        var kept = (await Ok<JsonElement>(await builder.GetAsync($"/api/projects/{id}/ai/notes"))).EnumerateArray().Select(n => n.GetProperty("text").GetString()).ToList();
        Assert.Contains("Jobs are scheduled by the day, not the hour.", kept);
        Assert.Contains("What Field Desk is for, as planned: Jobs for customers, scheduled by the day.", kept);

        // ---- Refined by chat in the Model Builder: it starts with the note, and is one more change ----
        var before = provider.Requests.Count;
        var chat = Events(await (await builder.PostAsJsonAsync($"/api/projects/{id}/ai/chat",
            new { place = "model-builder", message = "Give jobs a priority, 1 to 3.", context = "The Model Builder, with the model Job open." }, Json)).Content.ReadAsStringAsync());
        Assert.Contains("Jobs are scheduled by the day", provider.Requests[before].Body["system"]!.ToJsonString());
        Assert.Equal("AI: Change the model Job, change the sample data for Job", TextOf(chat, "saved"));
        var model = await Ok<JsonElement>(await builder.GetAsync($"/api/projects/{id}/model"));
        Assert.Contains(model.GetProperty("document").GetProperty("models").EnumerateArray().Single(m => m.GetProperty("name").GetString() == "Job")
            .GetProperty("properties").EnumerateArray(), p => p.GetProperty("name").GetString() == "Priority");
        // Saved, not built: the next build adds the column and loads the samples again.
        built = await RunSucceedsAsync(builder, id, await Ok<JsonElement>(await builder.PostAsJsonAsync($"/api/projects/{id}/build", new { confirmed = true }, Json)));
        Assert.Contains("in place of 5 loaded before", built.GetProperty("log").GetString());
        Assert.Equal(["1", "2", "3"], Column(await ReadAsync("Jobs", "jobs"), "Priority").Order());

        // ---- Each AI change is its own commit, marked as the AI's ----
        var history = await Ok<JsonElement>(await builder.GetAsync($"/api/projects/{id}/commits"));
        var subjects = history.EnumerateArray().Select(c => c.GetProperty("subject").GetString()).ToList();
        // The build's five steps that changed something, and the chat's one.
        Assert.Equal(6, subjects.Count(s => s!.StartsWith(AiDrafts.Mark, StringComparison.Ordinal)));

        // ---- The month's tokens, and a limit that stops the chats ----
        var usage = await Ok<JsonElement>(await admin.GetAsync("/api/ai/usage"));
        Assert.Equal(provider.Requests.Count, usage.GetProperty("requests").GetInt32());
        // The builder's chats, and the administrator's connection test.
        Assert.Equal(["Dev Admin", "sam"], usage.GetProperty("users").EnumerateArray().Select(u => u.GetProperty("userName").GetString()).Order());
        await Ok<JsonElement>(await admin.PutAsJsonAsync("/api/ai/settings", new { enabled = true, protocol = "Messages", model = "claude-opus-5-5", access = "Builders", monthlyTokenLimit = 100 }, Json));
        Assert.Equal("This month's AI tokens are used up.", (await Ok<JsonElement>(await builder.GetAsync("/api/ai/status"))).GetProperty("reason").GetString());
        await Problem(await builder.PostAsJsonAsync($"/api/projects/{id}/ai/chat", new { place = "model-builder", message = "More, please." }, Json), 403, "forbidden");
    }
}
