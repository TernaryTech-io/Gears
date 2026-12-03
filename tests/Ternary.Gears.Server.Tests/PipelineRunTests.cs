using System.Net.Http.Json;
using System.Text.Json;
using Spectre.Console;
using Ternary.Gears.Cli;
using Ternary.Gears.Licensing;
using static Ternary.Gears.Server.Tests.GearsApp;

namespace Ternary.Gears.Server.Tests;

/// <summary>
/// Automation A2's exit, with node projects in the code (Project-Build-Plan step 4a): a developer
/// writes two node types in a node project in the clone's nodes/ (gears nodes new) and a pipeline
/// in .gears/pipelines, pushes them with the gears CLI, and they run in Development through the
/// server, in the project's Worker, which references the node project. The Worker's node types are read from its build (the
/// catalog), a run is started and followed to Completed, and a pipeline using a node type the
/// code doesn't have isn't promoted. Real builds and processes; needs a package feed with
/// Ternary.Gears.Core (build/pack-local.ps1, or GEARS_PACKAGE_FEED). A few minutes.
/// </summary>
[Trait("Category", "Integration")]
public class PipelineRunTests
{
    [Fact]
    public async Task A_pipeline_of_pushed_node_types_runs_in_development_and_a_broken_one_isnt_promoted()
    {
        Assert.SkipUnless(Directory.Exists(PackageFeed) && Directory.EnumerateFiles(PackageFeed, "Ternary.Gears.Core.*.nupkg").Any(),
            "No Ternary.Gears.Core in the package feed: run build/pack-local.ps1 (or set GEARS_PACKAGE_FEED).");
        using var app = new GearsApp(Edition.Enterprise);
        var owner = await app.ActivateAsync();
        var id = (await Ok<JsonElement>(await owner.PostAsJsonAsync("/api/projects", new { name = "Greeter Mill", provider = "SqlLite" }, Json))).GetProperty("id").GetString()!;
        await SaveModelAsync(owner, id, new
        {
            models = new[] { new
            {
                name = "Person", relations = Array.Empty<object>(),
                properties = new object[] { new { name = "Name", type = "String", nullable = false, required = true, maxLength = 200 } }
            } }
        });
        await AddEnvironmentsAsync(owner, id, "Testing");
        var viewer = await MemberAsync(app, owner, id, "viewer@example.com", "Viewer");

        // The developer clones the project with the CLI, writes two node types in a node project in the
        // clone's nodes/ and a pipeline, and pushes them.
        var token = (await Ok<JsonElement>(await owner.PostAsJsonAsync("/api/tokens", new { name = "cli" }, Json))).GetProperty("token").GetString()!;
        var output = new StringWriter();
        var console = AnsiConsole.Create(new AnsiConsoleSettings { Out = new AnsiConsoleOutput(output), Ansi = AnsiSupport.No, ColorSystem = ColorSystemSupport.NoColors });
        var config = new CliConfig { DefaultServer = "http://localhost", Servers = { ["http://localhost"] = new ServerCredential(token, "dev@ternary.local") } };
        var cli = new GearsCli(console, (uri, t) => new GearsClient(uri, t, app.CreateClient()), config);
        var cancel = TestContext.Current.CancellationToken;
        var root = Path.Combine(Path.GetTempPath(), "ternary-gears-pipelines", Guid.NewGuid().ToString("N"), "mill");
        Assert.Equal(0, await cli.CloneAsync("greeter-mill", root, null, cancel));
        const string ns = "GreeterMill";
        var nodeProject = Path.Combine(root, "nodes", $"{ns}.Nodes");
        Assert.True(await cli.NodesNewAsync(root, $"{ns}.Nodes", cancel: cancel) == 0, output.ToString());
        var nodes = Path.Combine(nodeProject, "Nodes");
        File.Delete(Path.Combine(nodes, "GreetingNode.cs"));
        File.WriteAllText(Path.Combine(nodes, "Greetings.cs"), $$"""
            using Ternary.Gears.Pipelines;

            namespace {{ns}}.Nodes.Nodes;

            public sealed class GreetSettings
            {
                public string Greeting { get; set; } = "Hello";
            }

            [NodeType("Greet", Category = "Transform & Map")]
            public sealed class Greet : Node<GreetSettings>
            {
                public override Task<NodeResult> RunAsync(NodeContext context)
                {
                    var name = context.State.Get<string>("name");
                    context.State.Set("greeting", $"{Settings.Greeting}, {name}!");
                    context.State.SetField("Greeting", name is null ? FieldResult.NeedsReview("No name.") : FieldResult.Ok("name"));
                    return Task.FromResult(Success());
                }
            }

            [NodeType("Split names", Category = "Organize")]
            [Outputs("Name")]
            public sealed class SplitNames : Node<NoSettings>
            {
                public override Task<NodeResult> RunAsync(NodeContext context)
                {
                    foreach (var name in context.State.Get<string[]>("names") ?? [])
                        context.Emit(WorkState.Of(new System.Text.Json.Nodes.JsonObject { ["name"] = name }), "Name", new SourceRef("Person", name));
                    return Task.FromResult(Success());
                }
            }
            """);
        var pipelines = Path.Combine(root, ".gears", "pipelines");
        Directory.CreateDirectory(pipelines);
        File.WriteAllText(Path.Combine(pipelines, "greetings.json"), """
            {
              "name": "greetings",
              "nodes": [
                { "id": "split", "type": "SplitNames", "stage": "organize" },
                { "id": "greet", "type": "Greet", "stage": "transform", "worker": "greeter", "settings": { "greeting": "Good morning" } }
              ],
              "connections": [{ "from": "split", "output": "Name", "to": "greet" }]
            }
            """);
        await PushAsync(cli, root, "Greet everyone", output, cancel);

        // The push's build references the node project from the Worker (committed by the server),
        // which the clone pulls. The catalog: not described until the Worker is built and read.
        var catalog = await Ok<JsonElement>(await viewer.GetAsync($"/api/projects/{id}/nodes"));
        Assert.False(catalog.GetProperty("described").GetBoolean());
        Assert.Equal(0, await cli.PullAsync(root, cancel));
        Assert.Contains($@"nodes\{ns}.Nodes\{ns}.Nodes.csproj", File.ReadAllText(Path.Combine(root, "src", $"{ns}.Worker", "Directory.Build.targets")));
        Assert.False(Directory.Exists(Path.Combine(root, ".gears", "nodes")));
        // gears build: the project's build script (build and node tests), then the model check.
        output.GetStringBuilder().Clear();
        Assert.True(await cli.BuildAsync(root, [], cancel: cancel) == 0, output.ToString());
        Assert.Contains("Running build/build-script.ps1", output.ToString());
        Assert.Contains("==> Build", output.ToString());
        Assert.Contains("Built.", output.ToString());
        await Problem(await viewer.PostAsync($"/api/projects/{id}/nodes/refresh", null), 403, "forbidden");
        output.GetStringBuilder().Clear();
        Assert.True(await cli.NodesListAsync(root, "development", refresh: true, cancel) == 0, output.ToString());
        Assert.Contains("SplitNames", output.ToString());
        Assert.Contains("Pipelines: greetings.", output.ToString());
        catalog = await Ok<JsonElement>(await viewer.GetAsync($"/api/projects/{id}/nodes"));
        Assert.True(catalog.GetProperty("described").GetBoolean());
        var all = catalog.GetProperty("nodeTypes").EnumerateArray().ToList();
        // The standard nodes (the runtime's own) are in every Worker's catalog; the project's are the rest.
        Assert.Contains(all, t => t.GetProperty("key").GetString() == "DataSource" && t.GetProperty("assembly").GetString() == "Ternary.Gears.Core");
        // So are the shipped integrations' (S3's), with their integration.
        Assert.Contains(all, t => t.GetProperty("key").GetString() == "S3CreateBucket" && t.GetProperty("integration").GetString() == "s3");
        var types = all.Where(t => t.GetProperty("assembly").GetString() is not ("Ternary.Gears.Core" or "Ternary.Gears.Integrations.S3")).ToList();
        Assert.Equal(["Greet", "SplitNames"], types.Select(t => t.GetProperty("key").GetString()));
        Assert.Equal("greeting", types[0].GetProperty("settings")[0].GetProperty("name").GetString());
        Assert.Equal(["Success", "Failure", "Name"], types[1].GetProperty("outputs").EnumerateArray().Select(o => o.GetString()));
        var check = Assert.Single(catalog.GetProperty("pipelines").EnumerateArray());
        Assert.Equal("greetings", check.GetProperty("name").GetString());
        Assert.Empty(check.GetProperty("issues").EnumerateArray());

        // A run needs the Worker running; then it goes to Completed.
        var request = new { pipeline = "greetings", values = new { names = new[] { "Ada", "Bob", "Cy" } } };
        await Problem(await owner.PostAsJsonAsync($"/api/projects/{id}/environments/development/runs", request, Json), 409, "conflict");
        await RunSucceedsAsync(owner, id, await Ok<JsonElement>(await owner.PostAsync($"/api/projects/{id}/environments/development/worker/start", null)));
        await Problem(await viewer.PostAsJsonAsync($"/api/projects/{id}/environments/development/runs", request, Json), 403, "forbidden");
        await Problem(await owner.PostAsJsonAsync($"/api/projects/{id}/environments/development/runs", new { pipeline = "nowhere" }, Json), 400, "validation");
        var runId = (await Ok<JsonElement>(await owner.PostAsJsonAsync($"/api/projects/{id}/environments/development/runs", request, Json))).GetProperty("runId").GetString();

        JsonElement status = default;
        await WaitForAsync(async () =>
        {
            status = await Ok<JsonElement>(await viewer.GetAsync($"/api/projects/{id}/environments/development/runs/{runId}"));
            return status.GetProperty("status").GetString() == "Completed";
        });
        var counts = status.GetProperty("nodes").EnumerateArray().ToList();
        int Count(string node, string state) => counts.Where(c => c.GetProperty("nodeId").GetString() == node && c.GetProperty("status").GetString() == state).Sum(c => c.GetProperty("count").GetInt32());
        Assert.Equal((1, 3), (Count("split", "Done"), Count("greet", "Done")));
        var field = Assert.Single(status.GetProperty("fields").EnumerateArray());
        Assert.Equal(("greet", "Greeting", "Ok", 3), (field.GetProperty("nodeId").GetString(), field.GetProperty("field").GetString(),
            field.GetProperty("status").GetString(), field.GetProperty("count").GetInt32()));

        // A pipeline using a node type the code doesn't have isn't promoted.
        File.WriteAllText(Path.Combine(pipelines, "translations.json"), """
            { "name": "translations", "nodes": [{ "id": "translate", "type": "Translate" }], "connections": [] }
            """);
        await PushAsync(cli, root, "Translate too", output, cancel);
        // The running Worker restarts on the new commit (a build run, which holds the project); its
        // start logs the broken pipeline, which it doesn't run.
        await WaitForAsync(async () =>
        {
            var worker = await Ok<JsonElement>(await viewer.GetAsync($"/api/projects/{id}/environments/development/worker"));
            return worker.GetProperty("status").GetString() == "Running" && worker.GetProperty("commit").GetString() == worker.GetProperty("environmentCommit").GetString();
        });
        var preview = await Ok<JsonElement>(await owner.PostAsync($"/api/projects/{id}/environments/testing/promotion/preview", null));
        var runIdOfPreview = preview.GetProperty("run").GetProperty("id").GetString();
        JsonElement run;
        do
        {
            await Task.Delay(1000);
            run = await Ok<JsonElement>(await owner.GetAsync($"/api/projects/{id}/builds/{runIdOfPreview}"));
        }
        while (run.GetProperty("status").GetString() is "Running" or "Queued");
        var log = run.GetProperty("log").GetString()!;
        Assert.True(run.GetProperty("status").GetString() == "Failed", log);
        Assert.Contains("There's no node type Translate", log);
        Assert.Contains("isn't promoted", log);

        try { foreach (var file in Directory.EnumerateFiles(Path.GetDirectoryName(root)!, "*", SearchOption.AllDirectories)) File.SetAttributes(file, FileAttributes.Normal); Directory.Delete(Path.GetDirectoryName(root)!, recursive: true); }
        catch (IOException) { /* a file still in use; the temp folder is cleaned up later */ }
    }

    private static async Task PushAsync(GearsCli cli, string repo, string message, StringWriter output, CancellationToken cancel)
    {
        Assert.True((await Processes.RunAsync("git", ["add", "-A"], repo, token: cancel)).Succeeded);
        var commit = await Processes.RunAsync("git", ["-c", "user.name=Dev", "-c", "user.email=dev@example.com", "commit", "-q", "-m", message], repo, token: cancel);
        Assert.True(commit.Succeeded, commit.Text);
        output.GetStringBuilder().Clear();
        Assert.True(await cli.PushAsync(repo, confirm: false, [], null, compile: false, cancel) == 0, output.ToString());
    }
}
