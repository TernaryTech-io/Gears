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
/// Automation A2, step 2: a Builder adds a Worker to a project, and Gears runs it in Development
/// beside the app, with the workers its pipelines name and their settings there. Real builds and
/// processes; needs a package feed with Ternary.Gears.Runtime (build/pack-local.ps1, or
/// GEARS_PACKAGE_FEED). A few minutes.
/// </summary>
[Trait("Category", "Integration")]
public class WorkerHostingTests
{
    [Fact]
    public async Task A_builder_adds_a_worker_and_gears_runs_it_with_its_workers_settings()
    {
        Assert.SkipUnless(Directory.Exists(PackageFeed) && Directory.EnumerateFiles(PackageFeed, "Ternary.Gears.Runtime.*.nupkg").Any(),
            "No Ternary.Gears.Runtime in the package feed: run build/pack-local.ps1 (or set GEARS_PACKAGE_FEED).");
        using var app = new GearsApp(Edition.Enterprise);
        var owner = await app.ActivateAsync();
        var id = (await Ok<JsonElement>(await owner.PostAsJsonAsync("/api/projects", new { name = "Greeter Shop", provider = "SqlLite" }, Json))).GetProperty("id").GetString()!;
        await SaveModelAsync(owner, id, new
        {
            models = new[] { new
            {
                name = "Person", relations = Array.Empty<object>(),
                properties = new object[] { new { name = "Name", type = "String", nullable = false, required = true, maxLength = 200 } }
            } }
        });
        var viewer = await MemberAsync(app, owner, id, "viewer@example.com", "Viewer");

        // No Worker yet: nothing to start.
        Assert.False((await Ok<JsonElement>(await owner.GetAsync($"/api/projects/{id}/worker"))).GetProperty("hasWorker").GetBoolean());
        await Problem(await owner.PostAsync($"/api/projects/{id}/environments/development/worker/start", null), 409, "conflict");
        await Problem(await viewer.PostAsync($"/api/projects/{id}/worker", null), 403, "forbidden");

        var added = await Ok<JsonElement>(await owner.PostAsync($"/api/projects/{id}/worker", null));
        Assert.True(added.GetProperty("hasWorker").GetBoolean());
        await Problem(await owner.PostAsync($"/api/projects/{id}/worker", null), 409, "conflict");
        var worker = await Ok<JsonElement>(await viewer.GetAsync($"/api/projects/{id}/environments/development/worker"));
        Assert.True(worker.GetProperty("hasWorker").GetBoolean());
        Assert.Equal("Stopped", worker.GetProperty("status").GetString());
        Assert.Empty(worker.GetProperty("workers").EnumerateArray());

        // A developer's node types and a pipeline, committed with the next change Gears makes.
        var project = app.Services.GetRequiredService<IDataSourceProvider<IGearsRecord, Key>>().Find<GearsProject>(q => q.ToList()).Single(p => p.Id.ToString() == id);
        var root = app.Services.GetRequiredService<ProjectWorkspace>().Root(project);
        var nodes = Path.Combine(WorkerProject.Folder(root, project.RootNamespace), "Nodes");
        Directory.CreateDirectory(nodes);
        File.WriteAllText(Path.Combine(nodes, "Greetings.cs"), $$"""
            using Ternary.Gears.Pipelines;

            namespace {{project.RootNamespace}}.Worker.Nodes;

            [NodeType("Greet")]
            public sealed class Greet : Node<NoSettings>
            {
                public override Task<NodeResult> RunAsync(NodeContext context)
                {
                    context.State.Set("greeting", $"Hello, {context.State.Get<string>("name")}!");
                    return Task.FromResult(Success());
                }
            }

            [NodeType("Split names")]
            [Outputs("Name")]
            public sealed class SplitNames : Node<NoSettings>
            {
                public override Task<NodeResult> RunAsync(NodeContext context)
                {
                    foreach (var name in context.State.Get<string[]>("names") ?? [])
                        context.Emit(WorkState.Of(new System.Text.Json.Nodes.JsonObject { ["name"] = name }), "Name");
                    return Task.FromResult(Success());
                }
            }
            """);
        Directory.CreateDirectory(Path.Combine(root, ".gears", "pipelines"));
        File.WriteAllText(Path.Combine(root, ".gears", "pipelines", "greetings.json"), """
            {
              "name": "greetings",
              "nodes": [
                { "id": "split", "type": "SplitNames" },
                { "id": "greet", "type": "Greet", "worker": "greeter" }
              ],
              "connections": [{ "from": "split", "output": "Name", "to": "greet" }]
            }
            """);
        await Ok<JsonElement>(await owner.PutAsJsonAsync($"/api/projects/{id}/api-builder/documentation", new { enabled = true }, Json));

        worker = await Ok<JsonElement>(await viewer.GetAsync($"/api/projects/{id}/environments/development/worker"));
        Assert.Equal(["greetings"], worker.GetProperty("pipelines").EnumerateArray().Select(p => p.GetString()));
        var workers = worker.GetProperty("workers").EnumerateArray().ToList();
        Assert.Equal(["default", "greeter"], workers.Select(w => w.GetProperty("name").GetString()));
        Assert.Equal(["greetings/greet"], workers[1].GetProperty("nodes").EnumerateArray().Select(n => n.GetString()));
        Assert.Equal((true, 4, 2000), (workers[1].GetProperty("enabled").GetBoolean(), workers[1].GetProperty("concurrency").GetInt32(), workers[1].GetProperty("batchSize").GetInt32()));

        // Settings per environment: checked, then saved.
        await Problem(await owner.PutAsJsonAsync($"/api/projects/{id}/environments/development/worker/settings",
            new { workers = new[] { new { name = "greeter", enabled = true, concurrency = 0, batchSize = 10 } } }, Json), 400, "validation");
        await Problem(await viewer.PutAsJsonAsync($"/api/projects/{id}/environments/development/worker/settings",
            new { workers = new[] { new { name = "greeter", enabled = false, concurrency = 2, batchSize = 10 } } }, Json), 403, "forbidden");
        worker = await Ok<JsonElement>(await owner.PutAsJsonAsync($"/api/projects/{id}/environments/development/worker/settings",
            new { workers = new[] { new { name = "greeter", enabled = false, concurrency = 2, batchSize = 10 } } }, Json));
        var greeter = worker.GetProperty("workers").EnumerateArray().Single(w => w.GetProperty("name").GetString() == "greeter");
        Assert.Equal((false, 2, 10), (greeter.GetProperty("enabled").GetBoolean(), greeter.GetProperty("concurrency").GetInt32(), greeter.GetProperty("batchSize").GetInt32()));

        // Gears builds and runs it, with those settings.
        await RunSucceedsAsync(owner, id, await Ok<JsonElement>(await owner.PostAsync($"/api/projects/{id}/environments/development/worker/start", null)));
        worker = await Ok<JsonElement>(await viewer.GetAsync($"/api/projects/{id}/environments/development/worker"));
        Assert.Equal(("Running", true), (worker.GetProperty("status").GetString(), worker.GetProperty("wanted").GetBoolean()));
        var lines = (await Ok<JsonElement>(await owner.GetAsync($"/api/projects/{id}/environments/development/worker/logs"))).GetProperty("lines")
            .EnumerateArray().Select(l => l.GetProperty("text").GetString()!).ToList();
        Assert.Contains(lines, l => l.Contains("Application started"));
        await Problem(await viewer.GetAsync($"/api/projects/{id}/environments/development/worker/logs"), 403, "forbidden");
        // The app is a separate process, still stopped.
        Assert.Equal("Stopped", (await Ok<JsonElement>(await viewer.GetAsync($"/api/projects/{id}/environments/development/app"))).GetProperty("status").GetString());

        var stopped = await Ok<JsonElement>(await owner.PostAsync($"/api/projects/{id}/environments/development/worker/stop", null));
        Assert.Equal(("Stopped", false), (stopped.GetProperty("status").GetString(), stopped.GetProperty("wanted").GetBoolean()));
    }
}
