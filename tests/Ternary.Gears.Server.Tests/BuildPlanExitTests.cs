using System.Net.Http.Json;
using System.Text.Json;
using Spectre.Console;
using Ternary.Gears.Cli;
using Ternary.Gears.Licensing;
using static Ternary.Gears.Server.Tests.GearsApp;

namespace Ternary.Gears.Server.Tests;

/// <summary>
/// Project-Build-Plan step 6, the exit test, on one project with its app and Worker running:
/// <list type="bullet">
/// <item>a model saved twice, then built once (what runs is stopped, and starts again on it);</item>
/// <item>a pipeline change: only the Worker waits for the build, and only it restarts;</item>
/// <item>two Workers in the environment split the pipeline's pools, and a run goes through both;</item>
/// <item>the project built by <c>gears build --publish</c> from a clone, with a node project.</item>
/// </list>
/// Real builds and processes; needs a package feed with Ternary.Gears.Core (build/pack-local.ps1,
/// or GEARS_PACKAGE_FEED). Several minutes.
/// </summary>
[Trait("Category", "Integration")]
public class BuildPlanExitTests
{
    private static object Model(params string[] customerProperties) => new
    {
        models = new object[]
        {
            new { name = "Order", originalName = "Order", properties = new object[] { new { name = "Number", originalName = "Number", type = "String", maxLength = 20 } } }
        }.Concat(customerProperties.Length == 0 ? [] : [new
        {
            name = "Customer", originalName = "Customer",
            properties = customerProperties.Select(p => (object)new { name = p, originalName = p, type = "String", maxLength = 50 }).ToArray()
        }]).ToArray()
    };

    private static object Pipeline => new
    {
        pipeline = new
        {
            name = "split",
            nodes = new object[]
            {
                new { id = "light", type = "Code", settings = (object)new { code = "(NodeContext context) => { context.State.Set(\"light\", true); return Success(); }" } },
                new { id = "heavy", type = "Code", worker = "heavy", settings = (object)new { code = "(NodeContext context) => { context.State.Set(\"heavy\", true); return Success(); }" } }
            },
            connections = new[] { new { from = "light", output = "Success", to = "heavy" } }
        }
    };

    [Fact]
    public async Task Saves_build_once_a_pipeline_rebuilds_the_worker_two_workers_split_it_and_a_clone_builds_on_its_own()
    {
        Assert.SkipUnless(Directory.Exists(PackageFeed) && Directory.EnumerateFiles(PackageFeed, "Ternary.Gears.Core.*.nupkg").Any(),
            "No Ternary.Gears.Core in the package feed: run build/pack-local.ps1 (or set GEARS_PACKAGE_FEED).");
        using var app = new GearsApp(Edition.Enterprise);
        var owner = await app.ActivateAsync();
        var id = (await Ok<JsonElement>(await owner.PostAsJsonAsync("/api/projects", new { name = "Exit Mill", provider = "SqlLite" }, Json))).GetProperty("id").GetString()!;
        await SaveModelAsync(owner, id, Model());
        var env = $"/api/projects/{id}/environments/development";
        async Task<string?> HeadAsync() => (await Ok<JsonElement>(await owner.GetAsync($"/api/projects/{id}/model"))).GetProperty("document").GetProperty("baseCommit").GetString();
        async Task<JsonElement> PartAsync(string path) => await Ok<JsonElement>(await owner.GetAsync($"{env}/{path}"));
        async Task RunningOnAsync(string path, string? commit) => await WaitForAsync(async () =>
        {
            var part = await PartAsync(path);
            return part.GetProperty("status").GetString() == "Running" && part.GetProperty("commit").GetString() == commit;
        });
        await RunSucceedsAsync(owner, id, await Ok<JsonElement>(await owner.PostAsync($"{env}/app/start", null)));
        await RunSucceedsAsync(owner, id, await Ok<JsonElement>(await owner.PostAsync($"{env}/worker/start", null)));
        await RunningOnAsync("app", await HeadAsync());

        // A model saved twice, then built once: what runs stops for the build and starts on it.
        async Task SaveAsync(object model)
        {
            var document = JsonSerializer.SerializeToNode(model, Json)!.AsObject();
            document["baseCommit"] = await HeadAsync();
            await RunSucceedsAsync(owner, id, await Ok<JsonElement>(await owner.PutAsJsonAsync($"/api/projects/{id}/model", new { document, confirmed = false, build = false }, Json)));
        }
        var built = await HeadAsync();
        await SaveAsync(Model("Name"));
        await SaveAsync(Model("Name", "City"));
        var preview = await Ok<JsonElement>(await owner.GetAsync($"/api/projects/{id}/build"));
        Assert.Equal((built, 2), (preview.GetProperty("builtCommit").GetString(), preview.GetProperty("saves").GetInt32()));
        // Confirmed, as the Studio asks: a new required property gives existing rows an empty value.
        var build = await RunSucceedsAsync(owner, id, await Ok<JsonElement>(await owner.PostAsJsonAsync($"/api/projects/{id}/build", new { confirmed = true }, Json)));
        var log = build.GetProperty("log").GetString()!;
        Assert.Contains("Building 2 model saves", log);
        Assert.Contains("Stopped the Development app", log);
        Assert.Contains("Stopped the Development Worker", log);
        var head = await HeadAsync();
        Assert.Equal(head, (await Ok<JsonElement>(await owner.GetAsync($"/api/projects/{id}/build"))).GetProperty("builtCommit").GetString());
        await RunningOnAsync("app", head);
        await RunningOnAsync("worker", head);

        // A pipeline change: only the Worker waits for the build, and only it restarts.
        await Ok<JsonElement>(await owner.PostAsJsonAsync($"/api/projects/{id}/pipelines", Pipeline, Json));
        preview = await Ok<JsonElement>(await owner.GetAsync($"/api/projects/{id}/build"));
        Assert.Equal(["Worker"], preview.GetProperty("parts").EnumerateArray().Select(p => p.GetProperty("part").GetString()));
        var appStarted = (await PartAsync("app")).GetProperty("started").GetString();
        await RunSucceedsAsync(owner, id, await Ok<JsonElement>(await owner.PostAsJsonAsync($"/api/projects/{id}/build", new { confirmed = false }, Json)));
        var pipelineHead = await HeadAsync();
        await RunningOnAsync("worker", pipelineHead);
        // Not restarted: it reads none of the files that changed, so it only moves on to the commit.
        var appNow = await PartAsync("app");
        Assert.Equal(("Running", appStarted, pipelineHead), (appNow.GetProperty("status").GetString(), appNow.GetProperty("started").GetString(), appNow.GetProperty("commit").GetString()));

        // Two Workers split the pipeline's pools; a run goes through both.
        await Ok<JsonElement>(await owner.PutAsJsonAsync($"{env}/workers/heavy", new { runBy = "Gears", enabled = true, pools = new[] { "heavy" } }, Json));
        await Ok<JsonElement>(await owner.PutAsJsonAsync($"{env}/workers/main", new { runBy = "Gears", enabled = true, pools = new[] { "default" } }, Json));
        await RunSucceedsAsync(owner, id, await Ok<JsonElement>(await owner.PostAsync($"{env}/workers/main/start", null)));
        await RunSucceedsAsync(owner, id, await Ok<JsonElement>(await owner.PostAsync($"{env}/workers/heavy/start", null)));
        var runId = (await Ok<JsonElement>(await owner.PostAsJsonAsync($"{env}/runs", new { pipeline = "split" }, Json))).GetProperty("runId").GetString();
        await WaitForAsync(async () => (await Ok<JsonElement>(await owner.GetAsync($"{env}/runs/{runId}"))).GetProperty("status").GetString() == "Completed");
        await WaitForAsync(async () =>
        {
            var workers = (await PartAsync("worker")).GetProperty("instances").EnumerateArray().ToList();
            bool Ran(string worker, string pool) => workers.Single(w => w.GetProperty("id").GetString() == worker).GetProperty("reports").EnumerateArray()
                .Any(r => r.GetProperty("pools").EnumerateArray().Select(p => p.GetString()).SequenceEqual([pool]));
            return Ran("main", "default") && Ran("heavy", "heavy");
        });

        // From a clone: a node project, pushed; then the project builds and publishes on its own.
        var token = (await Ok<JsonElement>(await owner.PostAsJsonAsync("/api/tokens", new { name = "cli" }, Json))).GetProperty("token").GetString()!;
        var output = new StringWriter();
        var console = AnsiConsole.Create(new AnsiConsoleSettings { Out = new AnsiConsoleOutput(output), Ansi = AnsiSupport.No, ColorSystem = ColorSystemSupport.NoColors });
        var config = new CliConfig { DefaultServer = "http://localhost", Servers = { ["http://localhost"] = new ServerCredential(token, "dev@ternary.local") } };
        var cli = new GearsCli(console, (uri, t) => new GearsClient(uri, t, app.CreateClient()), config);
        var cancel = TestContext.Current.CancellationToken;
        var root = Path.Combine(Path.GetTempPath(), "ternary-gears-exit", Guid.NewGuid().ToString("N"), "mill");
        try
        {
            Assert.Equal(0, await cli.CloneAsync("exit-mill", root, null, cancel));
            Assert.True(File.Exists(Path.Combine(root, "build", "build-script.ps1")));
            Assert.True(await cli.NodesNewAsync(root, "ExitMill.Nodes", cancel: cancel) == 0, output.ToString());
            File.WriteAllText(Path.Combine(root, "nodes", "ExitMill.Nodes", "Nodes", "Stamp.cs"), """
                using Ternary.Gears.Pipelines;

                namespace ExitMill.Nodes.Nodes;

                [NodeType("Stamp")]
                public sealed class Stamp : Node<NoSettings>
                {
                    public override Task<NodeResult> RunAsync(NodeContext context)
                    {
                        context.State.Set("stamped", true);
                        return Task.FromResult(Success());
                    }
                }
                """);
            Assert.True((await Processes.RunAsync("git", ["add", "-A"], root, token: cancel)).Succeeded);
            Assert.True((await Processes.RunAsync("git", ["-c", "user.name=Dev", "-c", "user.email=dev@example.com", "commit", "-q", "-m", "A node project"], root, token: cancel)).Succeeded);
            output.GetStringBuilder().Clear();
            Assert.True(await cli.PushAsync(root, confirm: false, [], null, compile: false, cancel) == 0, output.ToString());
            Assert.Equal(0, await cli.PullAsync(root, cancel));
            Assert.Contains(@"nodes\ExitMill.Nodes\ExitMill.Nodes.csproj", File.ReadAllText(Path.Combine(root, "src", "ExitMill.Worker", "Directory.Build.targets")));

            output.GetStringBuilder().Clear();
            Assert.True(await cli.BuildAsync(root, [], cancel: cancel, publish: true) == 0, output.ToString());
            Assert.True(File.Exists(Path.Combine(root, "artifacts", "api", "ExitMill.Api.dll")), output.ToString());
            Assert.True(File.Exists(Path.Combine(root, "artifacts", "worker", "ExitMill.Worker.dll")));
            Assert.True(File.Exists(Path.Combine(root, "artifacts", "worker", "ExitMill.Nodes.dll")));
        }
        finally
        {
            try { foreach (var file in Directory.EnumerateFiles(Path.GetDirectoryName(root)!, "*", SearchOption.AllDirectories)) File.SetAttributes(file, FileAttributes.Normal); Directory.Delete(Path.GetDirectoryName(root)!, recursive: true); }
            catch (IOException) { /* a file still in use; the temp folder is cleaned up later */ }
            catch (UnauthorizedAccessException) { }
        }

        // The push's build restarts what runs (a run that holds the project): stopped once those are done.
        foreach (var path in new[] { "workers/heavy/stop", "workers/main/stop", "app/stop" })
            await WaitForAsync(async () => (await owner.PostAsync($"{env}/{path}", null)).IsSuccessStatusCode);
    }
}
