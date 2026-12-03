using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using Ternary.Data;
using Ternary.Gears.Ai;
using Ternary.Gears.Licensing;
using Ternary.Gears.Modeling;
using Ternary.Gears.Records;
using Ternary.Gears.Workspaces;

namespace Ternary.Gears.Core.Tests;

/// <summary>
/// AI-Studio-Plan step 2a: the AI's tools over a turn's draft. Models and datasets saved whole
/// (keeping what a builder set by hand), checked as the Studio checks them, refused with what's
/// wrong by name; renames that relations follow; the turn's changes listed for its commit; the
/// tools' schemas as a provider sees them; and a turn committed as one commit marked as AI,
/// nothing built.
/// </summary>
public class AiToolsTests
{
    private static AiDraft Draft(params RecordModel[] models)
        => new(new GearsProject { Name = "Field Desk", Provider = DataSourceProvider.SqlLite }, new ModelDocument { Models = [.. models] }, new(StringComparer.Ordinal));

    private static AiModel Customer() => new()
    {
        Name = "Customer",
        Properties = [new() { Name = "Name", Type = PropertyType.String, Required = true, MaxLength = 100 }, new() { Name = "Email", Type = PropertyType.String, Nullable = true, MaxLength = 200, Unique = true }]
    };

    private static AiModel Job() => new()
    {
        Name = "Job",
        Properties = [new() { Name = "Title", Type = PropertyType.String, Required = true, MaxLength = 200 }, new() { Name = "Due", Type = PropertyType.Date, Nullable = true }],
        Relations = [new() { Name = "Customer", Kind = RelationKind.HasOne, Target = "Customer" }]
    };

    [Fact]
    public void Models_are_saved_whole_and_checked_as_the_Studio_checks_them()
    {
        var draft = Draft();
        // A relation to a model there isn't yet: refused, said by name.
        var early = AiTools.SaveModel(draft, Job());
        Assert.False(early.Saved);
        Assert.Contains("Job.Customer: There's no model or dataset named Customer.", early.Issues);
        Assert.Empty(draft.Model.Models);

        Assert.True(AiTools.SaveModel(draft, Customer()).Saved);
        Assert.True(AiTools.SaveModel(draft, Job()).Saved);
        Assert.Equal(["Customer", "Job"], draft.Model.Models.Select(m => m.Name));
        Assert.True(draft.Model.Models[0].Properties[1].Unique);
        Assert.Contains("Customer: Name (String, required), Email (String)", AiTools.Overview(draft));
        Assert.Contains("- Job: Title (String, required), Due (Date); relations: Customer (HasOne Customer)", AiTools.Overview(draft));

        var bad = AiTools.SaveModel(draft, new AiModel { Name = "2nd" });
        Assert.Contains("A model name must be a C# identifier", Assert.Single(bad.Issues));
        Assert.Empty(AiChecks.Model(draft));
    }

    [Fact]
    public void A_save_keeps_what_a_builder_set_by_hand_and_says_what_a_removal_loses()
    {
        var customer = AiSpecs.Apply(Customer(), null);
        customer.OriginalName = "Customer";
        customer.Properties[0].OriginalName = "Name";
        customer.Properties[0].Form = new PropertyForm();
        customer.Properties[0].StoredName = "customer_name";
        var draft = Draft(customer);

        var spec = AiSpecs.Of(customer);
        spec.Properties.RemoveAt(1);
        spec.Properties[0].Label = "Full name";
        var result = AiTools.SaveModel(draft, spec);

        Assert.True(result.Saved);
        Assert.Equal("This removes Email from Customer: their values go at the next build.", Assert.Single(result.Warnings));
        var name = Assert.Single(draft.Model.Models[0].Properties);
        Assert.Equal(("Full name", "Name", "customer_name"), (name.Label, name.OriginalName, name.StoredName));
        Assert.NotNull(name.Form);
        Assert.Equal("Customer", draft.Model.Models[0].OriginalName);
    }

    [Fact]
    public async Task Tools_take_what_a_model_sends_and_renames_follow()
    {
        using var host = new GearsHost();
        var draft = Draft();
        var tools = host.Services.GetRequiredService<AiToolset>().For(draft, AiReference.Places.ModelBuilder).ToDictionary(t => t.Name);
        Assert.Equal(["gears_overview", "describe", "check_project", "get_model", "save_model", "remove_model", "rename_model", "rename_property", "get_dataset", "save_dataset", "remove_dataset", "get_samples", "save_samples", "remove_samples"], tools.Keys);

        // The schema a provider sees: enums by name, with the descriptions.
        var schema = tools["save_model"].JsonSchema.GetRawText();
        Assert.Contains("\"String\"", schema);
        Assert.Contains("HasMany", schema);
        Assert.Contains("left out are removed", schema);
        Assert.Contains("PascalCase", schema);

        async Task<string> Call(string tool, string arguments)
        {
            var args = new AIFunctionArguments(JsonSerializer.Deserialize<Dictionary<string, object?>>(arguments)!);
            return JsonSerializer.Serialize(await tools[tool].InvokeAsync(args), AiSpecs.Json);
        }
        Assert.Contains("\"saved\":true", await Call("save_dataset", """{ "dataset": { "name": "JobStatus", "values": [ { "value": "open", "display": "Open" }, { "value": "done" } ] } }"""));
        Assert.Contains("\"saved\":true", await Call("save_model", """{ "model": { "name": "Customer", "properties": [ { "name": "Name", "type": "String", "required": true, "maxLength": 100 } ] } }"""));
        Assert.Contains("\"saved\":true", await Call("save_model", """
            { "model": { "name": "Job", "properties": [ { "name": "Title", "type": "String", "required": true, "maxLength": 200 } ],
              "relations": [ { "name": "Customer", "kind": "HasOne", "target": "Customer" }, { "name": "Status", "kind": "HasOne", "target": "JobStatus" } ] } }
            """));

        // A rename: the relation to it follows; a relation's rename too.
        Assert.Contains("\"saved\":true", await Call("rename_model", """{ "from": "Customer", "to": "Client" }"""));
        Assert.Equal("Client", draft.Model.Models.Single(m => m.Name == "Job").Relations[0].Target);
        Assert.Contains("\"saved\":true", await Call("rename_property", """{ "model": "Job", "from": "Customer", "to": "Client" }"""));
        Assert.Contains("\"name\":\"Client\"", await Call("get_model", """{ "name": "job" }"""));
        Assert.Contains("There's no model named Nope", await Call("get_model", """{ "name": "Nope" }"""));

        // Removing what a relation targets: refused until the relation goes.
        Assert.Contains("There's no model or dataset named Client", await Call("remove_model", """{ "name": "Client" }"""));
        Assert.Contains("HasMany", await Call("describe", """{ "topic": "relations" }"""));

        // What the turn did, for its commit: the client added (by its new name), the job and the status added.
        Assert.Equal(["Add the dataset JobStatus", "Add the model Client", "Add the model Job"], draft.Changes);
        Assert.Equal("Add the dataset JobStatus, add the model Client, add the model Job", AiDrafts.Summary(draft.Changes));
        Assert.Equal("A, b, c and 2 more", AiDrafts.Summary(["A", "B", "C", "D", "E"]));
    }

    [Fact]
    public void Added_then_removed_is_nothing_and_the_reference_names_what_Gears_has()
    {
        var draft = Draft();
        AiTools.SaveModel(draft, Customer());
        var tools = AiTools.Models(draft).ToDictionary(t => t.Name);
        draft.Note("model", "Customer", "Change");
        draft.Note("model", "Customer", "Remove");
        Assert.Empty(draft.Changes);

        foreach (var type in Enum.GetNames<PropertyType>())
            Assert.Contains(type, AiReference.Topic("properties"));
        Assert.Contains("You never write code", AiReference.Instructions(AiReference.Places.ModelBuilder));
        Assert.Contains("Model Builder", AiReference.Instructions(AiReference.Places.ModelBuilder));
        Assert.StartsWith("There's no topic", AiReference.Topic("spaceships"));
        Assert.Contains("\"inverseProperty\": \"Jobs\"", AiReference.Topic("models"));
    }

    [Fact]
    public async Task A_turn_is_committed_as_one_commit_marked_as_the_AIs_and_nothing_is_built()
    {
        Assert.SkipUnless(Directory.Exists(GearsHost.PackageFeed), "Run build/pack-local.ps1 first.");
        using var host = new GearsHost(Edition.Enterprise);
        var admin = await host.ActivateAsync();
        var project = host.Projects.Create(admin, "Field Desk", null, DataSourceProvider.SqlLite);
        var drafts = host.Services.GetRequiredService<AiDrafts>();
        var workspace = host.Services.GetRequiredService<ProjectWorkspace>();
        var models = host.Services.GetRequiredService<ModelService>();
        var token = TestContext.Current.CancellationToken;

        // A new project: nothing saved yet. Nothing changed, nothing committed.
        var draft = await drafts.OpenAsync(project, token);
        Assert.Null((await drafts.CommitAsync(draft, admin, token)).Commit);
        AiTools.SaveModel(draft, Customer());
        AiTools.SaveModel(draft, Job());
        draft.Files[".gears/notes.json"] = JsonNode.Parse("""{ "by": "the AI" }""");
        var page = JsonDocument.Parse("""{ "name": "Jobs", "data": [ { "name": "jobs", "model": "Job", "filters": [] } ], "components": [] }""").RootElement;
        Assert.True((await host.Services.GetRequiredService<AiToolset>().SavePageAsync(draft, page, token)).Saved);
        var first = await drafts.CommitAsync(draft, admin, token);
        Assert.Empty(first.Issues);
        Assert.Equal("AI: Add the model Customer, add the model Job, add the page Jobs", first.Message);
        Assert.True(File.Exists(Path.Combine(workspace.Root(project), ".gears", "pages", "Jobs.json")));
        Assert.Equal(first.Commit, await workspace.HeadAsync(project, token));
        var log = await workspace.LogAsync(project, 5, token);
        Assert.Equal(first.Message, log[0].Subject);
        Assert.Equal(["Customer", "Job"], (await models.ReadAsync(project, token)).Document.Models.Select(m => m.Name));
        // Saved, not built: the build still has it to do.
        Assert.True(models.PreviewBuild(project).Needed);

        // The next turn sees it; a removed file goes, a changed model is one commit.
        var next = await drafts.OpenAsync(project, token);
        Assert.Contains(".gears/notes.json", next.Files.Keys);
        next.Files.Remove(".gears/notes.json");
        var job = AiSpecs.Of(next.Model.Models.Single(m => m.Name == "Job"));
        job.Properties.Add(new AiProperty { Name = "Notes", Type = PropertyType.String, Nullable = true, MaxLength = 4000 });
        Assert.True(AiTools.SaveModel(next, job).Saved);
        var second = await drafts.CommitAsync(next, admin, token);
        Assert.Equal("AI: Change the model Job", second.Message);
        Assert.False(File.Exists(Path.Combine(workspace.Root(project), ".gears", "notes.json")));
        Assert.Equal(log.Count + 1, (await workspace.LogAsync(project, 10, token)).Count);

        // A draft of a project that changed since it was opened: refused, nothing written.
        var stale = await drafts.OpenAsync(project, token);
        var other = await drafts.OpenAsync(project, token);
        AiTools.SaveModel(other, new AiModel { Name = "Technician", Properties = [new() { Name = "Name", Type = PropertyType.String, MaxLength = 100 }] });
        await drafts.CommitAsync(other, admin, token);
        AiTools.SaveModel(stale, new AiModel { Name = "Van", Properties = [new() { Name = "Plate", Type = PropertyType.String, MaxLength = 20 }] });
        Assert.Equal(GearsError.Conflict, (await Assert.ThrowsAsync<GearsException>(() => drafts.CommitAsync(stale, admin, token))).Error);
    }
}
