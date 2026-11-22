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
/// Automation A4, step 1, in a real Worker: the project's Converters and shapes travel with its
/// build (beside it in gears/), a node type reaches the project's models by name (inserting and
/// finding a record through the model's data source) and tells a shape from a model, and the
/// catalog says which settings pick something. Real builds and processes; needs a package feed
/// with this Ternary.Gears.Core (build/pack-local.ps1, or GEARS_PACKAGE_FEED). A few minutes.
/// </summary>
[Trait("Category", "Integration")]
public class WorkerDefinitionsTests
{
    [Fact]
    public async Task A_workers_node_types_reach_the_projects_models_shapes_and_converters()
    {
        Assert.SkipUnless(Directory.Exists(PackageFeed) && Directory.EnumerateFiles(PackageFeed, "Ternary.Gears.Core.*.nupkg").Any(),
            "No Ternary.Gears.Core in the package feed: run build/pack-local.ps1 (or set GEARS_PACKAGE_FEED).");
        using var app = new GearsApp(Edition.Enterprise);
        var owner = await app.ActivateAsync();
        var id = (await Ok<JsonElement>(await owner.PostAsJsonAsync("/api/projects", new { name = "Ledger", provider = "SqlLite" }, Json))).GetProperty("id").GetString()!;
        await SaveModelAsync(owner, id, new
        {
            models = new object[]
            {
                new
                {
                    name = "Account", properties = new object[]
                    {
                        new { name = "Name", type = "String", required = true, maxLength = 100 },
                        new { name = "Balance", type = "Decimal", nullable = true }
                    }
                },
                new { name = "Statement", shape = true, properties = new object[] { new { name = "PlanNumber", type = "String", required = true, maxLength = 20 } } }
            }
        });
        await Ok<JsonElement>(await owner.PutAsJsonAsync($"/api/projects/{id}/converters", new
        {
            converters = new[] { new { name = "German money", output = "Decimal", culture = "de-DE", trim = true } }
        }, Json));
        // Balance uses it: set on its Conversions tab, saved with the model.
        var document = System.Text.Json.Nodes.JsonNode.Parse((await Ok<JsonElement>(await owner.GetAsync($"/api/projects/{id}/model"))).GetProperty("document").GetRawText())!;
        var balance = document["models"]!.AsArray().Single(m => (string?)m!["name"] == "Account")!["properties"]!.AsArray().Single(p => (string?)p!["name"] == "Balance")!;
        balance["conversions"] = new System.Text.Json.Nodes.JsonArray(new System.Text.Json.Nodes.JsonObject { ["converter"] = "German money" });
        await SaveModelAsync(owner, id, JsonDocument.Parse(document.ToJsonString()).RootElement);
        // A Worker in the repository, as a project from before decision 30 has (Gears compiles its code into the one it generates),
        // with the developer's node type, as a push would bring it: it uses what the Worker registers.
        var project = app.Services.GetRequiredService<IDataSourceProvider<IGearsRecord, Key>>().Find<GearsProject>(q => q.ToList()).Single(p => p.Id.ToString() == id);
        var root = app.Services.GetRequiredService<ProjectWorkspace>().Root(project);
        // The Worker is in the code from the start (Project-Build-Plan step 4a).
        Assert.True(WorkerProject.IsCurrent(root, project.RootNamespace));
        var nodes = Path.Combine(root, "src", "Ledger.Worker", "Nodes");
        Directory.CreateDirectory(nodes);
        File.WriteAllText(Path.Combine(nodes, "CheckDefinitions.cs"), """
            using System.Text.Json.Nodes;
            using Ternary.Data;
            using Ternary.Gears.Converters;
            using Ternary.Gears.Pipelines;
            using Ternary.Gears.Pipelines.Data;

            namespace Ledger.Worker.Nodes;

            public sealed class CheckSettings
            {
                [Picks(SettingPicks.Model)]
                public string Model { get; set; } = "Account";

                [Picks(SettingPicks.Property, Of = nameof(Model))]
                public string Key { get; set; } = "Name";
            }

            [NodeType("Check definitions", Category = "Tests")]
            public sealed class CheckDefinitions(GearsModels models, GearsDefinitions definitions) : Node<CheckSettings>
            {
                public override Task<NodeResult> RunAsync(NodeContext context)
                {
                    var account = models.Get(Settings.Model);
                    var converter = definitions.ConvertersFor("Account", "Balance", null).Single();
                    var balance = new ConverterRunner(converter).Run("1.234,50").Value;
                    models.Insert(account, [(IRecord)models.New(account, new JsonObject { ["name"] = "Ada", ["balance"] = JsonValue.Create((decimal)balance!) })]);
                    var found = models.FindBy(account, Settings.Key, "Ada");
                    var saved = found.Count == 1 ? GearsModels.ToJson(account, found[0]) : null;
                    context.State.SetField("Stored", saved is not null && (decimal?)saved["Balance"] == 1234.5m
                        ? FieldResult.Ok() : FieldResult.NeedsReview($"Found {found.Count}: {saved?.ToJsonString()}"));
                    context.State.SetField("Shape", models.Get("Statement").IsShape && definitions.Shape("Statement") is not null
                        ? FieldResult.Ok() : FieldResult.NeedsReview("The shape isn't one."));
                    return Task.FromResult(Success());
                }
            }
            """);
        await Ok<JsonElement>(await owner.PostAsJsonAsync($"/api/projects/{id}/pipelines", new
        {
            pipeline = new { name = "checks", nodes = new[] { new { id = "check", type = "CheckDefinitions" } }, connections = Array.Empty<object>() }
        }, Json));

        // The catalog says what the settings pick.
        await RunSucceedsAsync(owner, id, await Ok<JsonElement>(await owner.PostAsync($"/api/projects/{id}/nodes/refresh", null)));
        var catalog = await Ok<JsonElement>(await owner.GetAsync($"/api/projects/{id}/nodes"));
        var settings = catalog.GetProperty("nodeTypes").EnumerateArray().Single(t => t.GetProperty("key").GetString() == "CheckDefinitions").GetProperty("settings");
        Assert.Equal([("model", "model", null), ("key", "property", "model")],
            settings.EnumerateArray().Select(s => (s.GetProperty("name").GetString(), s.GetProperty("picks").GetString(), s.GetProperty("of").GetString())));

        // Run in Development: the definitions are beside the build, and the node reaches the models.
        await RunSucceedsAsync(owner, id, await Ok<JsonElement>(await owner.PostAsync($"/api/projects/{id}/environments/development/worker/start", null)));
        await WaitForAsync(async () =>
        {
            var worker = await Ok<JsonElement>(await owner.GetAsync($"/api/projects/{id}/environments/development/worker"));
            return worker.GetProperty("status").GetString() == "Running";
        });
        // Built where it is, in the code (Project-Build-Plan step 4a).
        var built = Directory.EnumerateDirectories(Path.Combine(root, "src", "Ledger.Worker", "bin"), "gears", SearchOption.AllDirectories).ToList();
        Assert.NotEmpty(built);
        Assert.All(built, folder => Assert.Equal(["converters.json", "shapes.json"], Directory.EnumerateFiles(folder).Select(Path.GetFileName).Order()));

        var runId = (await Ok<JsonElement>(await owner.PostAsJsonAsync($"/api/projects/{id}/environments/development/runs", new { pipeline = "checks" }, Json))).GetProperty("runId").GetString();
        JsonElement status = default;
        await WaitForAsync(async () =>
        {
            status = await Ok<JsonElement>(await owner.GetAsync($"/api/projects/{id}/environments/development/runs/{runId}"));
            return status.GetProperty("status").GetString() is "Completed" or "Failed";
        });
        Assert.Equal("Completed", status.GetProperty("status").GetString());
        Assert.Equal([("Shape", "Ok"), ("Stored", "Ok")], status.GetProperty("fields").EnumerateArray()
            .Select(f => (f.GetProperty("field").GetString(), f.GetProperty("status").GetString())).OrderBy(f => f.Item1));

        await Ok<JsonElement>(await owner.PostAsync($"/api/projects/{id}/environments/development/worker/stop", null));
    }
}
