using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using Ternary.Data;
using Ternary.Gears.Ai;
using Ternary.Gears.Licensing;
using Ternary.Gears.Modeling;
using Ternary.Gears.Pages;

namespace Ternary.Gears.Core.Tests;

/// <summary>
/// AI-Studio-Plan step 2b: the App Builder's and Automations' tools over a turn's draft. Pages
/// checked as the Page Builder checks them, against the draft's models and pages (so a turn can
/// add a model and the page that lists it); modules, the menu and the footer; workflows against
/// the node catalog; the whole check, which reports what a turn broke and not what was wrong
/// before; each chat's tools by where it is; and the reference made from Gears' catalogs.
/// </summary>
public class AiAppToolsTests
{
    private static async Task<(GearsHost Host, AiDraft Draft, AiToolset Tools, AiChecker Checker)> SetUpAsync()
    {
        var host = new GearsHost(Edition.Enterprise);
        var admin = await host.ActivateAsync();
        var project = host.Projects.Create(admin, "Field Desk", null, DataSourceProvider.SqlLite);
        var draft = new AiDraft(project, new ModelDocument(), new(StringComparer.Ordinal));
        AiTools.SaveModel(draft, new AiModel
        {
            Name = "Job",
            Properties = [new() { Name = "Title", Type = PropertyType.String, Required = true, MaxLength = 200 }, new() { Name = "Status", Type = PropertyType.String, Nullable = true, MaxLength = 20 }]
        });
        return (host, draft, host.Services.GetRequiredService<AiToolset>(), host.Services.GetRequiredService<AiChecker>());
    }

    private static JsonElement Json(string json) => JsonDocument.Parse(json).RootElement;

    private const string JobsPage = """
        { "name": "Jobs", "props": { "title": "Jobs" },
          "data": [ { "name": "jobs", "model": "Job", "filters": [ { "field": "Status", "operator": "Equals", "value": "open" } ] } ],
          "components": [ { "type": "table", "name": "jobsTable", "layout": { "x": 0, "y": 0, "w": 12, "h": 40 }, "props": { "data": { "item": "jobs", "pageSize": 25 } },
            "events": [ { "event": "rowClick", "action": "goTo", "params": { "page": "Job", "values": { "id": "{{ jobsTable.selectedRow.Id }}" } } } ] } ] }
        """;

    private const string JobPage = """
        { "name": "Job", "params": [ { "name": "id", "type": "text" } ], "props": { "title": "{{ page.record.Title }}" },
          "data": [ { "name": "job", "model": "Job", "one": true, "recordId": "{{ page.params.id }}", "pageRecord": true, "filters": [] } ],
          "components": [] }
        """;

    [Fact]
    public async Task Pages_are_checked_against_the_drafts_models_and_pages()
    {
        var (host, draft, tools, _) = await SetUpAsync();
        using var _host = host;

        // It goes to the Job page, which isn't there yet.
        var early = await tools.SavePageAsync(draft, Json(JobsPage));
        Assert.False(early.Saved);
        Assert.Contains(early.Issues, i => i.Contains("Job", StringComparison.Ordinal));

        Assert.True((await tools.SavePageAsync(draft, Json(JobPage))).Saved);
        var saved = await tools.SavePageAsync(draft, Json(JobsPage));
        Assert.True(saved.Saved, string.Join("\n", saved.Issues));
        // Ids are given to what had none.
        var page = PageRules.Parse(draft.Files[PageRules.PathOf("Jobs")]!.ToJsonString(), "Jobs");
        Assert.StartsWith("c-", page.Components[0].Id);
        Assert.StartsWith("d-", page.Data[0].Id);
        Assert.StartsWith("h-", page.Components[0].Events[0].Id);

        // A model the draft hasn't, a field its model hasn't, a component Gears hasn't: refused.
        Assert.Contains((await tools.SavePageAsync(draft, Json(JobsPage.Replace("\"model\": \"Job\"", "\"model\": \"Van\"")))).Issues, i => i.Contains("no model Van", StringComparison.Ordinal));
        Assert.Contains((await tools.SavePageAsync(draft, Json(JobsPage.Replace("\"field\": \"Status\"", "\"field\": \"Colour\"")))).Issues, i => i.Contains("Colour", StringComparison.Ordinal));
        Assert.False((await tools.SavePageAsync(draft, Json(JobsPage.Replace("\"type\": \"table\"", "\"type\": \"hologram\"")))).Saved);
        Assert.Contains("not saved", (await tools.SavePageAsync(draft, Json("""{ "name": 7 }"""))).Summary, StringComparison.OrdinalIgnoreCase);

        Assert.Equal(["Add the model Job", "Add the page Job", "Add the page Jobs"], draft.Changes);
        Assert.Contains("Pages: Job, Jobs.", AiTools.Overview(draft));
    }

    [Fact]
    public async Task The_menu_modules_and_footer_and_what_removing_a_page_would_break()
    {
        var (host, draft, tools, _) = await SetUpAsync();
        using var _host = host;
        var app = tools.App(draft).ToDictionary(t => t.Name);
        async Task<string> Call(string tool, string arguments)
            => JsonSerializer.Serialize(await app[tool].InvokeAsync(new AIFunctionArguments(JsonSerializer.Deserialize<Dictionary<string, object?>>(arguments)!)), AiSpecs.Json);

        Assert.Contains("\"saved\":true", await Call("save_page", $$"""{ "page": {{JobPage}} }"""));
        Assert.Contains("\"saved\":true", await Call("save_page", $$"""{ "page": {{JobsPage}} }"""));

        // The menu names pages there are.
        Assert.Contains("Ghost", await Call("save_menu", """{ "menu": { "menu": [ { "name": "Ghost" } ] } }"""));
        Assert.Contains("\"saved\":true", await Call("save_menu", """{ "menu": { "menu": [ { "name": "Jobs" } ], "hidden": [ "Job" ] } }"""));

        // Jobs goes to Job: Job can't go until it stops. Jobs can, and leaves the menu.
        Assert.Contains("pages go to it", await Call("remove_page", """{ "name": "Job" }"""));
        Assert.Contains("\"saved\":true", await Call("remove_page", """{ "name": "jobs" }"""));
        Assert.DoesNotContain("Jobs", AiChecker.Navigation(draft).Menu.Select(m => m.Name));

        // A module, placed on a page: it can't go while it's placed.
        Assert.Contains("\"saved\":true", await Call("save_module", """
            { "module": { "name": "JobCard", "width": 6, "height": 20, "variables": [ { "name": "jobId", "type": "text", "input": true } ], "components": [], "data": [] } }
            """));
        Assert.Contains("\"saved\":true", await Call("save_page", """
            { "page": { "name": "Board", "components": [ { "type": "module", "name": "jobCard1", "layout": { "x": 0, "y": 0, "w": 6, "h": 20 }, "props": { "module": "JobCard", "inputs": { "jobId": "1" } } } ] } }
            """));
        Assert.Contains("pages place it", await Call("remove_module", """{ "name": "JobCard" }"""));

        // The footer takes what a footer takes.
        Assert.Contains("\"saved\":false", await Call("save_footer", """{ "footer": { "components": [ { "type": "table", "name": "t1", "layout": { "x": 0, "y": 0, "w": 12, "h": 10 }, "props": {} } ] } }"""));
        Assert.Contains("\"saved\":true", await Call("save_footer", """{ "footer": { "components": [ { "type": "text", "name": "copyright", "layout": { "x": 0, "y": 0, "w": 12, "h": 4 }, "props": { "value": "Field Desk" } } ] } }"""));
        Assert.Contains("Add the footer", draft.Changes);
        Assert.Contains("Change the menu", draft.Changes);
    }

    [Fact]
    public async Task Workflows_are_checked_against_the_node_catalog()
    {
        var (host, draft, tools, _) = await SetUpAsync();
        using var _host = host;
        const string workflow = """
            { "name": "Remind", "nodes": [ { "id": "start", "type": "ManualTrigger", "settings": {} },
              { "id": "mail", "type": "Email", "settings": { "to": "ops@example.com", "subject": "Jobs to do", "body": "Look at the board." } } ],
              "connections": [ { "from": "start", "output": "success", "to": "mail" } ] }
            """;
        var unknown = await tools.SaveWorkflowAsync(draft, Json(workflow.Replace("\"Email\"", "\"Teleport\"")));
        Assert.False(unknown.Saved);
        Assert.Contains(unknown.Issues, i => i.Contains("Teleport", StringComparison.Ordinal));
        var saved = await tools.SaveWorkflowAsync(draft, Json(workflow));
        Assert.True(saved.Saved, string.Join("\n", saved.Issues));
        Assert.Contains("Workflows: Remind.", AiTools.Overview(draft));
        Assert.Equal("Add the workflow Remind", draft.Changes[^1]);
    }

    [Fact]
    public async Task The_whole_check_reports_what_the_turn_broke_not_what_was_wrong_before()
    {
        var (host, draft, tools, checker) = await SetUpAsync();
        using var _host = host;
        Assert.True((await tools.SavePageAsync(draft, Json(JobPage))).Saved);
        Assert.True((await tools.SavePageAsync(draft, Json(JobsPage))).Saved);
        // A page that was already broken (it reads a model there isn't), as a builder left it.
        draft.Files[PageRules.PathOf("Old")] = JsonNode.Parse("""{ "name": "Old", "data": [ { "id": "d1", "name": "vans", "model": "Van", "filters": [] } ], "components": [] }""");
        // The turn begins here: what it found is what was there before.
        var turn = new AiDraft(draft.Project, draft.Model, new(draft.Files, StringComparer.Ordinal));
        Assert.Empty(await checker.AllAsync(turn));

        // Removing Status breaks the Jobs page's filter: that's reported; Old's Van isn't.
        var job = AiSpecs.Of(turn.Model.Models.Single());
        job.Properties.RemoveAll(p => p.Name == "Status");
        Assert.True(AiTools.SaveModel(turn, job).Saved);
        var issues = await checker.AllAsync(turn);
        Assert.Contains(issues, i => i.StartsWith("Page Jobs:", StringComparison.Ordinal) && i.Contains("Status", StringComparison.Ordinal));
        Assert.DoesNotContain(issues, i => i.Contains("Van", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Each_chat_has_its_places_tools()
    {
        var (host, draft, tools, _) = await SetUpAsync();
        using var _host = host;
        string[] Names(string place) => [.. tools.For(draft, place).Select(t => t.Name)];
        Assert.Contains("save_model", Names(AiReference.Places.ModelBuilder));
        Assert.DoesNotContain("save_page", Names(AiReference.Places.ModelBuilder));
        Assert.Contains("save_page", Names(AiReference.Places.AppBuilder));
        Assert.Contains("get_model", Names(AiReference.Places.AppBuilder));
        Assert.DoesNotContain("save_model", Names(AiReference.Places.AppBuilder));
        Assert.Contains("save_workflow", Names(AiReference.Places.Automations));
        Assert.DoesNotContain("save_page", Names(AiReference.Places.Automations));
        Assert.Superset(Names(AiReference.Places.ModelBuilder).Concat(Names(AiReference.Places.AppBuilder)).Concat(Names(AiReference.Places.Automations)).ToHashSet(),
            Names(AiReference.Places.Scaffold).ToHashSet());
        Assert.All(new[] { AiReference.Places.ModelBuilder, AiReference.Places.AppBuilder, AiReference.Places.Automations },
            place => Assert.Equal(["gears_overview", "describe", "check_project"], Names(place)[..3]));
        Assert.Equal("Everything checks.", (await tools.Common(draft)[2].InvokeAsync())?.ToString());
    }

    [Fact]
    public void The_reference_is_made_from_Gears_catalogs()
    {
        var components = AiReference.Topic("components");
        foreach (var type in ComponentCatalog.Types.Where(t => t.Placement != ComponentPlacement.Page))
            Assert.Contains($"- {type.Type}: ", components);
        var table = AiReference.Topic("component table");
        Assert.Contains("rowClick", table);
        Assert.Contains("selectedRow", table);
        Assert.Equal(table, AiReference.Topic("table"));
        Assert.StartsWith("There's no component", AiReference.Topic("component hologram"));

        foreach (var action in ComponentCatalog.ActionTypes)
            Assert.Contains($"- {action.Name}: ", AiReference.Topic("actions"));
        foreach (var function in PageExpressions.Functions)
            Assert.Contains(function.Signature, AiReference.Topic("expressions"));
        Assert.Contains("Equals", AiReference.Topic("pages"));
        Assert.Contains("{{ page.params.id }}", AiReference.Topic("pages"));
        Assert.Contains("\"pageSize\": 25", AiReference.Topic("pages"));

        Assert.Contains("- Email: ", AiReference.Topic("nodes"));
        Assert.DoesNotContain("- Code: ", AiReference.Topic("nodes"));
        var email = AiReference.Topic("node Email");
        Assert.Contains("- to (", email);
        Assert.Contains("- subject (", email);
        Assert.Contains("text", AiReference.Topic("footer"));
    }
}
