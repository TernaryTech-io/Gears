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
/// AI-Build-Quality-Plan step 2: pages that look finished. The design guidance in the prompt of the
/// places that make pages, and describe design's whole examples, which save as they are on the
/// models they're written for; and the forms Gears makes for models, made in the turn so a record
/// page can place them before it's committed.
/// </summary>
public class AiDesignTests
{
    private static async Task<(GearsHost Host, AiDraft Draft, Dictionary<string, AIFunction> Tools, AiToolset Toolset)> SetUpAsync()
    {
        var host = new GearsHost(Edition.Enterprise);
        var admin = await host.ActivateAsync();
        var project = host.Projects.Create(admin, "Field Desk", null, DataSourceProvider.SqlLite);
        var draft = new AiDraft(project, new ModelDocument(), new(StringComparer.Ordinal));
        var toolset = host.Services.GetRequiredService<AiToolset>();
        return (host, draft, toolset.For(draft, AiReference.Places.Scaffold).ToDictionary(t => t.Name), toolset);
    }

    private static async Task<string> CallAsync(Dictionary<string, AIFunction> tools, string tool, string arguments)
        => JsonSerializer.Serialize(await tools[tool].InvokeAsync(new AIFunctionArguments(JsonSerializer.Deserialize<Dictionary<string, object?>>(arguments)!)), AiSpecs.Json);

    private const string Models = """
        [ { "dataset": { "name": "JobStatus", "values": [ { "value": "open", "display": "Open" }, { "value": "done", "display": "Done" } ] } } ]
        """;
    private const string Customer = """{ "model": { "name": "Customer", "properties": [ { "name": "Name", "type": "String", "required": true, "maxLength": 100 } ] } }""";
    private const string Job = """
        { "model": { "name": "Job", "properties": [ { "name": "Title", "type": "String", "required": true, "maxLength": 200 }, { "name": "Due", "type": "Date", "nullable": true },
            { "name": "Price", "type": "Decimal", "nullable": true, "precision": 18, "scale": 2 } ],
          "relations": [ { "name": "Customer", "kind": "HasOne", "target": "Customer" }, { "name": "Status", "kind": "HasOne", "target": "JobStatus" } ] } }
        """;
    private const string JobPage = """
        { "page": { "name": "Job", "params": [ { "name": "id", "type": "text" } ], "props": { "title": "{{ page.record.Title }}" },
          "data": [ { "name": "job", "model": "Job", "one": true, "recordId": "{{ page.params.id }}", "pageRecord": true } ], "components": [] } }
        """;

    [Fact]
    public async Task The_design_examples_save_as_they_are_with_the_forms_made_in_the_turn()
    {
        var (host, draft, tools, _) = await SetUpAsync();
        using var _host = host;
        Assert.Contains("\"saved\":true", await CallAsync(tools, "save_dataset", JsonNode.Parse(Models)![0]!.ToJsonString()));
        Assert.Contains("\"saved\":true", await CallAsync(tools, "save_model", Customer));
        Assert.Contains("\"saved\":true", await CallAsync(tools, "save_model", Job));

        // The forms Gears makes are there in the turn, for the models it added (not the dataset), and the overview names them.
        Assert.Equal(["Customer details", "Customer form", "Job details", "Job form"],
            draft.Files.Keys.Where(k => k.StartsWith(ModuleRules.Folder + "/", StringComparison.Ordinal)).Select(k => k[(ModuleRules.Folder.Length + 1)..^5]).Order(StringComparer.Ordinal));
        var form = ModuleRules.Parse(draft.Files[ModuleRules.PathOf("Job form")]!.ToJsonString(), "Job form");
        Assert.Equal(("Job", "form"), (form.Generated!.Model, form.Generated.Kind));
        Assert.Contains("Modules Gears made from the models", AiTools.Overview(draft));
        Assert.Contains("Customer details", AiTools.Overview(draft));

        // describe design's examples save as they are: the dashboard, and the record page placing the forms.
        Assert.Contains("\"saved\":true", await CallAsync(tools, "save_page", JobPage));
        var dashboard = await CallAsync(tools, "save_page", new JsonObject { ["page"] = JsonNode.Parse(AiReference.DashboardExample) }.ToJsonString());
        Assert.Contains("\"saved\":true", dashboard);
        var customer = await CallAsync(tools, "save_page", new JsonObject { ["page"] = JsonNode.Parse(AiReference.RecordPageExample) }.ToJsonString());
        Assert.Contains("\"saved\":true", customer);
    }

    [Fact]
    public async Task Forms_made_in_the_turn_follow_their_model_and_an_edit_is_kept()
    {
        var (host, draft, tools, _) = await SetUpAsync();
        using var _host = host;
        await CallAsync(tools, "save_model", Customer);
        var made = draft.Files[ModuleRules.PathOf("Customer form")]!.ToJsonString();
        Assert.DoesNotContain("Email", made);
        // A change to the model: its form follows.
        await CallAsync(tools, "save_model", """
            { "model": { "name": "Customer", "properties": [ { "name": "Name", "type": "String", "required": true, "maxLength": 100 },
              { "name": "Email", "type": "String", "nullable": true, "maxLength": 200 } ] } }
            """);
        Assert.Contains("Email", draft.Files[ModuleRules.PathOf("Customer form")]!.ToJsonString());
        // A rename: its forms are named for it.
        Assert.Contains("\"saved\":true", await CallAsync(tools, "rename_model", """{ "from": "Customer", "to": "Client" }"""));
        Assert.True(draft.Files.ContainsKey(ModuleRules.PathOf("Client form")));
        Assert.False(draft.Files.ContainsKey(ModuleRules.PathOf("Customer form")));
        // The AI edits one: it's kept as it is through the next change; a removal takes the others.
        var edited = JsonNode.Parse(draft.Files[ModuleRules.PathOf("Client details")]!.ToJsonString())!;
        edited["description"] = "The client, as the office reads it.";
        draft.Files[ModuleRules.PathOf("Client details")] = edited;
        await CallAsync(tools, "save_model", """{ "model": { "name": "Client", "properties": [ { "name": "Name", "type": "String", "required": true, "maxLength": 100 } ] } }""");
        Assert.Contains("as the office reads it", draft.Files[ModuleRules.PathOf("Client details")]!.ToJsonString());
        Assert.Contains("\"saved\":true", await CallAsync(tools, "remove_model", """{ "name": "Client" }"""));
        Assert.False(draft.Files.ContainsKey(ModuleRules.PathOf("Client form")));
        Assert.True(draft.Files.ContainsKey(ModuleRules.PathOf("Client details")));
    }

    [Fact]
    public void The_places_that_make_pages_are_told_how_pages_should_look()
    {
        Assert.Contains("How pages should look", AiReference.Instructions(AiReference.Places.AppBuilder));
        Assert.Contains("How pages should look", AiReference.Instructions(AiReference.Places.Scaffold));
        Assert.DoesNotContain("How pages should look", AiReference.Instructions(AiReference.Places.ModelBuilder));
        var design = AiReference.Topic("design");
        Assert.Contains("A dashboard", design);
        Assert.Contains("\"type\": \"trendCard\"", design);
        Assert.Contains("\"module\": \"Customer details\"", design);
        Assert.Contains("describe design", AiReference.Topic("pages"));
        Assert.Contains("design", AiReference.TopicList);
    }
}
