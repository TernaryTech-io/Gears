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
/// Automation A2, step 2, with Project-Build-Plan step 4a: a project's Worker is in its code
/// (<c>src/{Project}.Worker</c>), and Gears runs it in Development beside the app, with the
/// workers its pipelines name and their settings there. A node project in <c>nodes/</c> is
/// referenced by the Worker once Gears refreshes the project's files (here, as the Worker starts),
/// and its node types are the Worker's. Real builds and processes; needs a package feed with
/// Ternary.Gears.Core (build/pack-local.ps1, or GEARS_PACKAGE_FEED). A few minutes.
/// </summary>
[Trait("Category", "Integration")]
public class WorkerHostingTests
{
    [Fact]
    public async Task The_worker_in_the_code_runs_a_node_projects_types_with_its_workers_settings()
    {
        Assert.SkipUnless(Directory.Exists(PackageFeed) && Directory.EnumerateFiles(PackageFeed, "Ternary.Gears.Core.*.nupkg").Any(),
            "No Ternary.Gears.Core in the package feed: run build/pack-local.ps1 (or set GEARS_PACKAGE_FEED).");
        using var app = new GearsApp(Edition.Enterprise);
        var owner = await app.ActivateAsync();
        var id = (await Ok<JsonElement>(await owner.PostAsJsonAsync("/api/projects", new { name = "Greeter Shop", provider = "Sqlite" }, Json))).GetProperty("id").GetString()!;
        await SaveModelAsync(owner, id, new
        {
            models = new[] { new
            {
                name = "Person", relations = Array.Empty<object>(),
                properties = new object[] { new { name = "Name", type = "String", nullable = false, required = true, maxLength = 200 } }
            } }
        });
        var viewer = await MemberAsync(app, owner, id, "viewer@example.com", "Viewer");
        var project = app.Services.GetRequiredService<IDataSourceProvider<IGearsRecord, Key>>().Find<GearsProject>(q => q.ToList()).Single(p => p.Id.ToString() == id);
        var workspace = app.Services.GetRequiredService<ProjectWorkspace>();
        var root = workspace.Root(project);

        // The Worker is in the code from the start, in the current layout, with no node projects yet.
        Assert.True(WorkerProject.IsCurrent(root, project.RootNamespace));
        Assert.Contains("GreeterShop.Worker.csproj", File.ReadAllText(Path.Combine(root, "GreeterShop.slnx")));
        var projectWorker = await Ok<JsonElement>(await viewer.GetAsync($"/api/projects/{id}/worker"));
        Assert.Equal((true, "src/GreeterShop.Worker", 0), (projectWorker.GetProperty("hasWorker").GetBoolean(), projectWorker.GetProperty("folder").GetString(),
            projectWorker.GetProperty("nodeProjects").GetArrayLength()));
        var worker = await Ok<JsonElement>(await viewer.GetAsync($"/api/projects/{id}/environments/development/worker"));
        Assert.True(worker.GetProperty("hasWorker").GetBoolean());
        Assert.Equal("Stopped", worker.GetProperty("status").GetString());
        Assert.Empty(worker.GetProperty("workers").EnumerateArray());

        // A developer's node project in nodes/ (the server's template, as gears nodes new writes it)
        // and a pipeline, committed with the next change Gears makes.
        var nodeProject = Path.Combine(root, "nodes", "GreeterShop.Nodes");
        foreach (var (path, text) in workspace.ConnectorFiles(project, "GreeterShop.Nodes", ConnectorTemplateOptions.NodesOnly).Where(f => f.Path != "Nodes/GreetingNode.cs"))
        {
            var file = Path.Combine(nodeProject, path.Replace('/', Path.DirectorySeparatorChar));
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            File.WriteAllText(file, text);
        }
        Directory.CreateDirectory(Path.Combine(nodeProject, "Nodes"));
        File.WriteAllText(Path.Combine(nodeProject, "Nodes", "Greetings.cs"), """
            using Ternary.Gears.Pipelines;

            namespace GreeterShop.Nodes.Nodes;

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

        // Gears refreshes the project's files as the Worker starts: the Worker references the node
        // project (committed), and it builds and runs with it, with those settings.
        var started = await RunSucceedsAsync(owner, id, await Ok<JsonElement>(await owner.PostAsync($"/api/projects/{id}/environments/development/worker/start", null)));
        Assert.Contains("SplitNames", started.GetProperty("log").GetString());
        var head = await workspace.HeadAsync(project);
        Assert.Contains(@"nodes\GreeterShop.Nodes\GreeterShop.Nodes.csproj",
            System.Text.Encoding.UTF8.GetString((await workspace.ReadBytesAtAsync(project, head, "src/GreeterShop.Worker/Directory.Build.targets"))!));
        Assert.Contains("nodes/GreeterShop.Nodes/GreeterShop.Nodes.csproj", File.ReadAllText(Path.Combine(root, "GreeterShop.slnx")));
        projectWorker = await Ok<JsonElement>(await viewer.GetAsync($"/api/projects/{id}/worker"));
        Assert.Equal(["nodes/GreeterShop.Nodes/GreeterShop.Nodes.csproj"], projectWorker.GetProperty("nodeProjects").EnumerateArray().Select(p => p.GetString()));
        worker = await Ok<JsonElement>(await viewer.GetAsync($"/api/projects/{id}/environments/development/worker"));
        Assert.Equal(("Running", true), (worker.GetProperty("status").GetString(), worker.GetProperty("wanted").GetBoolean()));
        var lines = (await Ok<JsonElement>(await owner.GetAsync($"/api/projects/{id}/environments/development/worker/logs"))).GetProperty("lines")
            .EnumerateArray().Select(l => l.GetProperty("text").GetString()!).ToList();
        Assert.Contains(lines, l => l.Contains("Application started"));
        await Problem(await viewer.GetAsync($"/api/projects/{id}/environments/development/worker/logs"), 403, "forbidden");
        // The app is a separate process, still stopped.
        Assert.Equal("Stopped", (await Ok<JsonElement>(await viewer.GetAsync($"/api/projects/{id}/environments/development/app"))).GetProperty("status").GetString());

        // The node project's types are the Worker's, in the palette.
        var catalog = await Ok<JsonElement>(await viewer.GetAsync($"/api/projects/{id}/nodes"));
        Assert.Equal(["Greet", "SplitNames"], catalog.GetProperty("nodeTypes").EnumerateArray()
            .Where(t => t.GetProperty("assembly").GetString() == "GreeterShop.Nodes").Select(t => t.GetProperty("key").GetString()));

        var stopped = await Ok<JsonElement>(await owner.PostAsync($"/api/projects/{id}/environments/development/worker/stop", null));
        Assert.Equal(("Stopped", false), (stopped.GetProperty("status").GetString(), stopped.GetProperty("wanted").GetBoolean()));
    }
}
