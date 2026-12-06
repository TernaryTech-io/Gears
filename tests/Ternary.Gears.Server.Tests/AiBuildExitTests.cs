using System.Net;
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
/// AI-Build-Quality-Plan step 7, the exit test, with a scripted provider: an expense app planned as a
/// Q&amp;A on its database, then built step by step. A step whose provider fails is retried; a page
/// saved plain is told what to change and saved again; the record's page places the form Gears made
/// in the models' step; the dashboard filters a dataset by its value; a failing workflow step is
/// skipped; Gears builds it, and the dashboard's filter reads the right rows, here and once promoted.
/// The turn log has each turn, the failed ones with why. Real builds; needs the package feed.
/// </summary>
[Trait("Category", "Integration")]
public class AiBuildExitTests
{
    private const string Questions = """
        { "questions": [ { "question": "Who approves a report?", "header": "Approvals", "multiple": false,
            "options": [ { "label": "The submitter's manager", "recommended": true }, { "label": "Finance" } ] } ] }
        """;
    private const string Plan = """
        { "plan": { "name": "Expense Desk", "description": "Expense reports, reviewed by a manager.",
          "models": [ { "name": "ExpenseReport", "details": [ "Title", "SubmitterName", "Total, money", "Status, one ReportStatus" ] } ],
          "pickLists": [ { "name": "ReportStatus", "details": [ "New", "Submitted", "Approved", "Reimbursed" ] } ],
          "pages": [ { "name": "Reports", "description": "Every report" }, { "name": "Report", "description": "One report" }, { "name": "Dashboard", "description": "Totals by stage" } ],
          "workflows": [ { "name": "Mark reimbursed", "description": "Sets approved reports to Reimbursed." } ], "sampleData": true } }
        """;
    private const string Status = """
        { "dataset": { "name": "ReportStatus", "values": [ { "value": "New" }, { "value": "Submitted" }, { "value": "Approved" }, { "value": "Reimbursed" } ] } }
        """;
    private const string Report = """
        { "model": { "name": "ExpenseReport", "properties": [ { "name": "Title", "type": "String", "required": true, "maxLength": 200 },
            { "name": "SubmitterName", "type": "String", "nullable": true, "maxLength": 100 }, { "name": "Total", "type": "Decimal", "nullable": true, "precision": 18, "scale": 2 } ],
          "relations": [ { "name": "Status", "kind": "HasOne", "target": "ReportStatus" } ] } }
        """;
    private const string Samples = """
        { "model": "ExpenseReport", "records": [
          { "Title": "Chicago visit", "SubmitterName": "Avery Lane", "Total": 948.10, "Status": "Submitted" },
          { "Title": "Team lunch", "SubmitterName": "Jordan Pike", "Total": 146.35, "Status": "Submitted" },
          { "Title": "Software", "SubmitterName": "Sam Ortiz", "Total": 59.00, "Status": "Approved" },
          { "Title": "Mileage", "SubmitterName": "Riley Chen", "Total": 82.20, "Status": "New" } ] }
        """;
    // The list, first as a plain table (every field, the status's key shown as it is), then as it should be.
    private const string PlainReports = """
        { "page": { "name": "Reports", "data": [ { "name": "reports", "model": "ExpenseReport" } ],
          "components": [ { "type": "table", "name": "reportsTable", "layout": { "x": 0, "y": 0, "w": 12, "h": 40 }, "props": { "data": { "item": "reports", "pageSize": 25 } } } ] } }
        """;
    private const string Reports = """
        { "page": { "name": "Reports", "props": { "title": "Reports" }, "data": [ { "name": "reports", "model": "ExpenseReport" } ],
          "components": [ { "type": "container", "name": "reportsBox", "layout": { "x": 0, "y": 0, "w": 12, "h": 50 }, "props": { "title": "Every report" },
            "slots": { "body": [ { "type": "advancedTable", "name": "reportsTable", "layout": { "x": 0, "y": 0, "w": 12, "h": 40 },
              "props": { "data": { "item": "reports", "pageSize": 25, "sort": { "field": "Title" } }, "columns": [ { "field": "Title" }, { "field": "SubmitterName", "label": "Submitter" },
                { "field": "Total", "format": "currency" }, { "field": "StatusId", "label": "Status", "format": "tag" } ] } } ] } } ] } }
        """;
    private const string ReportPage = """
        { "page": { "name": "Report", "params": [ { "name": "id", "type": "text" } ], "props": { "title": "{{ report.record.Title }}" },
          "data": [ { "name": "report", "model": "ExpenseReport", "kind": "record", "recordId": "{{ page.params.id }}" } ],
          "components": [ { "type": "module", "name": "reportDetails", "layout": { "x": 0, "y": 0, "w": 12, "h": 60 },
            "props": { "module": "ExpenseReport details", "inputs": { "recordId": "{{ report.record.Id }}" } } } ] } }
        """;
    // The dashboard: what's waiting, by the status's value (not its key, which each environment's database gives its own).
    private const string Dashboard = """
        { "page": { "name": "Dashboard", "props": { "title": "Dashboard" },
          "data": [ { "name": "submitted", "model": "ExpenseReport" },
                    { "name": "reports", "model": "ExpenseReport" } ],
          "components": [
            { "type": "columns", "name": "kpis", "layout": { "x": 0, "y": 0, "w": 12, "h": 1 }, "props": { "columns": [ { "id": "col1", "span": 6, "tablet": 12 }, { "id": "col2", "span": 6, "tablet": 12 } ] },
              "slots": {
                "col1": [ { "type": "statCard", "name": "waitingCard", "layout": { "x": 0, "y": 0, "w": 12, "h": 10 },
                  "props": { "label": "Waiting for review", "data": { "item": "submitted", "filters": [ { "field": "StatusId", "operator": "Equals", "value": "Submitted" } ] }, "total": { "aggregate": "Count" }, "icon": "hourglass", "color": "warning" } } ],
                "col2": [ { "type": "container", "name": "byStatusBox", "layout": { "x": 0, "y": 0, "w": 12, "h": 47 }, "props": { "title": "Reports by status" },
                  "slots": { "body": [ { "type": "pieChart", "name": "byStatus", "layout": { "x": 0, "y": 0, "w": 12, "h": 40 },
                    "props": { "data": { "item": "reports" }, "chart": { "x": { "field": "StatusId" }, "series": [ { "aggregate": "Count", "label": "Reports" } ] }, "donut": true } } ] } } ]
              } } ] } }
        """;

    private static List<JsonElement> Events(string body) => [.. body.Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(l => JsonDocument.Parse(l).RootElement)];
    private static IEnumerable<JsonElement> OfType(List<JsonElement> events, string type) => events.Where(e => e.GetProperty("type").GetString() == type);

    [Fact]
    public async Task An_app_is_planned_by_questions_and_built_step_by_step_through_failures()
    {
        Assert.SkipUnless(Directory.Exists(PackageFeed), "Run build/pack-local.ps1 first.");
        static Reply[] Fails() => [new Failure(HttpStatusCode.InternalServerError, "overloaded"), new Failure(HttpStatusCode.InternalServerError, "overloaded"), new Failure(HttpStatusCode.InternalServerError, "overloaded")];
        var provider = new FakeAiProvider([
            // Planning: a question, then (answered) the plan.
            new Tool("ask_builder", Questions),
            new Tool("propose_plan", Plan), new Text("Here's a first version."),
            // 1. The pick lists and models.
            new Tool("save_dataset", Status), new Tool("save_model", Report), new Text("Made ReportStatus and ExpenseReport."),
            // 2. The sample data: the provider fails.
            .. Fails()]);
        using var app = new GearsApp(Edition.Enterprise, services => services.AddHttpClient(GearsAi.ClientName).ConfigurePrimaryHttpMessageHandler(() => provider));
        var owner = await app.ActivateAsync();
        await Ok<JsonElement>(await owner.PutAsJsonAsync("/api/ai/settings", new { enabled = true, protocol = "Messages", apiKey = "sk-ant-test", model = "claude-opus-5-5", access = "Builders" }, Json));

        // ---- Planned: the database first; a question as a card, and the turn waits; then, answered, the plan ----
        var asked = Events(await (await owner.PostAsJsonAsync("/api/ai/plan", new { message = "An expense tracker.", provider = "SqlLite" }, Json)).Content.ReadAsStringAsync());
        Assert.Contains("Who approves a report?", OfType(asked, "questions").Single().GetProperty("text").GetString());
        Assert.Empty(OfType(asked, "plan"));
        Assert.Contains("database is SQLite", provider.Requests[0].Body["system"]!.ToJsonString());
        var answered = Events(await (await owner.PostAsJsonAsync("/api/ai/plan", new
        {
            history = new[] { new { role = "user", text = "An expense tracker." } }, message = "My answers:\n- Who approves a report? The submitter's manager", provider = "SqlLite"
        }, Json)).Content.ReadAsStringAsync());
        var plan = JsonDocument.Parse(OfType(answered, "plan").Single().GetProperty("text").GetString()!).RootElement;

        // ---- Made step by step: the models; then the sample data fails, and the build waits ----
        var made = Events(await (await owner.PostAsJsonAsync("/api/ai/scaffold", new { name = "Expense Desk", provider = "SqlLite", plan, build = true }, Json)).Content.ReadAsStringAsync());
        var id = OfType(made, "project").Single().GetProperty("text").GetString()!;
        var builds = $"/api/projects/{id}/ai/builds";
        var latest = await Ok<JsonElement>(await owner.GetAsync($"{builds}/latest"));
        var build = latest.GetProperty("id").GetString()!;
        string[] States(JsonElement b) => [.. b.GetProperty("steps").EnumerateArray().Select(s => s.GetProperty("state").GetString()!)];
        Assert.Equal(["models", "samples", "page", "page", "dashboard", "menu", "workflow", "check"],
            latest.GetProperty("steps").EnumerateArray().Select(s => s.GetProperty("kind").GetString()));
        Assert.Equal("Paused", latest.GetProperty("state").GetString());
        Assert.Equal(["Done", "Failed", "Pending", "Pending", "Pending", "Pending", "Pending", "Pending"], States(latest));
        var steps = latest.GetProperty("steps").EnumerateArray().Select(s => s.GetProperty("id").GetString()!).ToList();
        // The project knows what it's for.
        Assert.Contains((await Ok<JsonElement>(await owner.GetAsync($"/api/projects/{id}/ai/notes"))).EnumerateArray(),
            n => n.GetProperty("text").GetString()!.Contains("reviewed by a manager", StringComparison.Ordinal));

        // ---- Retried: the samples; the list, saved plain, is told what to change and saved again; the record's page places
        // the form Gears made; the dashboard; the menu; then the workflow fails, and waits ----
        provider.Then(
            new Tool("save_samples", Samples), new Text("Added four reports."),
            new Tool("save_page", PlainReports), new Tool("save_page", Reports), new Text("Made Reports."),
            new Tool("save_page", ReportPage), new Text("Made the Report page, with the report's details."),
            new Tool("save_page", Dashboard), new Text("Made the dashboard."),
            new Tool("save_menu", """{ "menu": { "menu": [ { "name": "Dashboard" }, { "name": "Reports" } ], "hidden": [ "Report" ] } }"""), new Text("Made the menu."));
        provider.Then(Fails());
        var retried = Events(await (await owner.PostAsJsonAsync($"{builds}/{build}/run", new { action = "retry", step = steps[1], build = true }, Json)).Content.ReadAsStringAsync());
        var after = JsonDocument.Parse(OfType(retried, "staged").Last().GetProperty("text").GetString()!).RootElement;
        Assert.Equal("Paused", after.GetProperty("state").GetString());
        Assert.Equal(["Done", "Done", "Done", "Done", "Done", "Done", "Failed", "Pending"], States(after));
        // The plain list was saved, and told what to change; it was then saved as it should be.
        var reportsStep = after.GetProperty("steps")[2];
        var turn = await Ok<JsonElement>(await owner.GetAsync($"/api/ai/turns/{reportsStep.GetProperty("turnId").GetString()}"));
        var results = turn.GetProperty("steps").EnumerateArray().Where(s => s.GetProperty("kind").GetString() == "result").Select(s => s.GetProperty("text").GetString()!).ToList();
        Assert.Contains("reportsTable shows every field", results[0]);
        Assert.DoesNotContain("shows every field", results[1]);

        // ---- Skipped: the workflow; the last check; then Gears builds it ----
        provider.Then(new Tool("check_project", "{}"), new Text("Expense Desk is ready: reports, a dashboard, and samples to try."));
        var skipped = Events(await (await owner.PostAsJsonAsync($"{builds}/{build}/run", new { action = "skip", step = steps[6], build = true }, Json)).Content.ReadAsStringAsync());
        var done = JsonDocument.Parse(OfType(skipped, "staged").Last().GetProperty("text").GetString()!).RootElement;
        Assert.Equal("Done", done.GetProperty("state").GetString());
        Assert.Equal(["Done", "Done", "Done", "Done", "Done", "Done", "Skipped", "Done"], States(done));
        var run = await RunSucceedsAsync(owner, id, JsonDocument.Parse($$"""{ "run": { "id": "{{OfType(skipped, "build").Single().GetProperty("text").GetString()}}" } }""").RootElement);
        Assert.Contains("Loaded the sample data: 4 ExpenseReport.", run.GetProperty("log").GetString());

        // Each step that changed something is its own change: the models, the samples, the three pages, the menu.
        var subjects = (await Ok<JsonElement>(await owner.GetAsync($"/api/projects/{id}/commits"))).EnumerateArray().Select(c => c.GetProperty("subject").GetString()!).ToList();
        Assert.Equal(6, subjects.Count(s => s.StartsWith(AiDrafts.Mark, StringComparison.Ordinal)));
        // The turn log: the planning, each step's turn, and the two that failed, with why.
        var failed = (await Ok<JsonElement>(await owner.GetAsync($"/api/ai/turns?project={id}&outcome=Failed"))).EnumerateArray().ToList();
        Assert.Equal(2, failed.Count);
        Assert.All(failed, t => Assert.StartsWith("The provider had a problem.", t.GetProperty("error").GetString()));

        // ---- The dashboard's card filters by the status's value: the two reports waiting ----
        // (The page sends the card's filter; the server turns the value into the environment's record.)
        var data = $"/api/projects/{id}/environments/development/page-data";
        var submitted = new { kind = "group", logic = "And", children = new[] { new { kind = "condition", field = "StatusId", @operator = "Equals", value = "Submitted" } } };
        var waiting = await Ok<JsonElement>(await owner.PostAsJsonAsync(data,
            new { page = "Dashboard", item = "submitted", component = "waitingCard", filter = submitted, skip = 0, take = 25 }, Json));
        Assert.Equal(2, waiting.GetProperty("rows").GetArrayLength());
        var page = await owner.GetStringAsync($"/api/projects/{id}/pages/Dashboard");
        Assert.Contains("\"Submitted\"", page);

        // ---- Promoted: the same page reads Testing's own records, by the value, with no Development key in it ----
        await AddEnvironmentsAsync(owner, id, "Testing");
        var head = (await Ok<JsonElement>(await owner.GetAsync($"/api/projects/{id}/environments/development"))).GetProperty("appliedCommit").GetString();
        await RunSucceedsAsync(owner, id, await Ok<JsonElement>(await owner.PostAsync($"/api/projects/{id}/environments/testing/promotion/preview", null)));
        await RunSucceedsAsync(owner, id, await Ok<JsonElement>(await owner.PostAsJsonAsync($"/api/projects/{id}/environments/testing/promotion", new { commit = head, confirmed = true }, Json)));
        var inTesting = await Ok<JsonElement>(await owner.PostAsJsonAsync($"/api/projects/{id}/environments/testing/page-data",
            new { page = "Dashboard", item = "submitted", component = "waitingCard", filter = submitted, skip = 0, take = 25 }, Json));
        Assert.Equal(0, inTesting.GetProperty("rows").GetArrayLength());
    }
}
