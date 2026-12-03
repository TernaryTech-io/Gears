using System.Diagnostics;
using System.Net;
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
/// Project-Build-Plan step 5: an environment runs several Workers of the one Worker project, each
/// with an id, the pools it runs and its settings for them, kept in the environment's database.
/// Gears runs two (main and heavy), each running its own pool of one pipeline; a third (west) runs
/// elsewhere, started from the build with its id, and shows once it reports in. Real builds and
/// processes; needs a package feed with Ternary.Gears.Core. A few minutes.
/// </summary>
[Trait("Category", "Integration")]
public class SeveralWorkersTests
{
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
    public async Task Workers_by_id_split_the_pools_and_one_elsewhere_reports_in()
    {
        Assert.SkipUnless(Directory.Exists(PackageFeed) && Directory.EnumerateFiles(PackageFeed, "Ternary.Gears.Core.*.nupkg").Any(),
            "No Ternary.Gears.Core in the package feed: run build/pack-local.ps1 (or set GEARS_PACKAGE_FEED).");
        using var app = new GearsApp(Edition.Enterprise);
        var owner = await app.ActivateAsync();
        var id = (await Ok<JsonElement>(await owner.PostAsJsonAsync("/api/projects", new { name = "Split Mill", provider = "SqlLite" }, Json))).GetProperty("id").GetString()!;
        await SaveModelAsync(owner, id, new { models = new[] { new { name = "Order", properties = new object[] { new { name = "Number", type = "String", maxLength = 20 } } } } });
        await Ok<JsonElement>(await owner.PostAsJsonAsync($"/api/projects/{id}/pipelines", Pipeline, Json));
        var viewer = await MemberAsync(app, owner, id, "viewer@example.com", "Viewer");
        var env = $"/api/projects/{id}/environments/development";
        async Task<JsonElement> StateAsync() => await Ok<JsonElement>(await owner.GetAsync($"{env}/worker"));
        JsonElement Instance(JsonElement state, string worker) => state.GetProperty("instances").EnumerateArray().Single(w => w.GetProperty("id").GetString() == worker);

        // Before any is saved: the main Worker it starts with, run by Gears, every pool.
        var state = await StateAsync();
        Assert.False(state.GetProperty("saved").GetBoolean());
        var main = Assert.Single(state.GetProperty("instances").EnumerateArray());
        Assert.Equal(("main", "Gears", 0), (main.GetProperty("id").GetString(), main.GetProperty("runBy").GetString(), main.GetProperty("pools").GetArrayLength()));
        Assert.Equal(["default", "heavy"], state.GetProperty("workers").EnumerateArray().Select(p => p.GetProperty("name").GetString()));

        // heavy runs the heavy pool, two at once; main keeps the rest. Both are kept in the environment's database.
        await Problem(await viewer.PutAsJsonAsync($"{env}/workers/heavy", new { runBy = "Gears", enabled = true, pools = new[] { "heavy" } }, Json), 403, "forbidden");
        await Problem(await owner.PutAsJsonAsync($"{env}/workers/Not%20An%20Id", new { runBy = "Gears", enabled = true }, Json), 400, "validation");
        await Problem(await owner.PutAsJsonAsync($"{env}/workers/heavy", new { runBy = "Gears", enabled = true, pools = new[] { "heavy" },
            settings = new Dictionary<string, object> { ["heavy"] = new { enabled = true, concurrency = 0, batchSize = 10 } } }, Json), 400, "validation");
        await Ok<JsonElement>(await owner.PutAsJsonAsync($"{env}/workers/heavy", new { runBy = "Gears", enabled = true, pools = new[] { "heavy" },
            settings = new Dictionary<string, object> { ["heavy"] = new { enabled = true, concurrency = 2, batchSize = 50 } } }, Json));
        state = await Ok<JsonElement>(await owner.PutAsJsonAsync($"{env}/workers/main", new { runBy = "Gears", enabled = true, pools = new[] { "default" } }, Json));
        Assert.True(state.GetProperty("saved").GetBoolean());
        Assert.Equal(["heavy", "main"], state.GetProperty("instances").EnumerateArray().Select(w => w.GetProperty("id").GetString()).Order());
        Assert.Equal(2, Instance(state, "heavy").GetProperty("settings").GetProperty("heavy").GetProperty("concurrency").GetInt32());

        // Gears runs both, each its own pool.
        var mainStart = await RunSucceedsAsync(owner, id, await Ok<JsonElement>(await owner.PostAsync($"{env}/workers/main/start", null)));
        Assert.Contains("Pools: default (4 at once).", mainStart.GetProperty("log").GetString());
        var heavyStart = await RunSucceedsAsync(owner, id, await Ok<JsonElement>(await owner.PostAsync($"{env}/workers/heavy/start", null)));
        Assert.Contains("Pools: heavy (2 at once).", heavyStart.GetProperty("log").GetString());
        state = await StateAsync();
        Assert.Equal(("Running", "Running"), (Instance(state, "main").GetProperty("status").GetString(), Instance(state, "heavy").GetProperty("status").GetString()));

        // A run goes through both: main runs the light node, heavy the heavy one.
        var runId = (await Ok<JsonElement>(await owner.PostAsJsonAsync($"{env}/runs", new { pipeline = "split" }, Json))).GetProperty("runId").GetString();
        await WaitForAsync(async () => (await Ok<JsonElement>(await owner.GetAsync($"{env}/runs/{runId}"))).GetProperty("status").GetString() == "Completed");
        await WaitForAsync(async () =>
        {
            var now = await StateAsync();
            return Instance(now, "main").GetProperty("reports").EnumerateArray().Any(r => r.GetProperty("pools").EnumerateArray().Select(p => p.GetString()).SequenceEqual(["default"]))
                && Instance(now, "heavy").GetProperty("reports").EnumerateArray().Any(r => r.GetProperty("pools").EnumerateArray().Select(p => p.GetString()).SequenceEqual(["heavy"]));
        });

        // west runs elsewhere: Gears doesn't start it; started from the build with its id, it reports in.
        await Ok<JsonElement>(await owner.PutAsJsonAsync($"{env}/workers/west", new { runBy = "Elsewhere", enabled = true }, Json));
        await Problem(await owner.PostAsync($"{env}/workers/west/start", null), 409, "conflict");
        var project = app.Services.GetRequiredService<IDataSourceProvider<IGearsRecord, Key>>().Find<GearsProject>(q => q.ToList()).Single(p => p.Id.ToString() == id);
        var copy = Directory.EnumerateFiles(Path.Combine(app.DataPath, "hosts", project.Slug), "SplitMill.Worker.dll", SearchOption.AllDirectories).First();
        var start = new ProcessStartInfo("dotnet") { WorkingDirectory = Path.GetDirectoryName(copy)!, UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var arg in new[] { copy, "--worker-id", "west" })
            start.ArgumentList.Add(arg);
        foreach (var name in start.Environment.Keys.Where(k => k.StartsWith("Gears__", StringComparison.Ordinal) || k.StartsWith("TernaryData__", StringComparison.Ordinal)).ToList())
            start.Environment.Remove(name);
        start.Environment["TernaryData__DataSources__Database__Provider"] = "SqlLite";
        start.Environment["TernaryData__DataSources__Database__ConnectionString"] = app.Services.GetRequiredService<EnvironmentService>().ConnectionString(project, EnvironmentSlug.Development)!;
        using (var west = Process.Start(start)!)
        {
            west.BeginOutputReadLine();
            west.BeginErrorReadLine();
            try
            {
                await WaitForAsync(async () => Instance(await StateAsync(), "west").GetProperty("reports").GetArrayLength() > 0);
                var reported = Instance(await StateAsync(), "west");
                Assert.Equal(("Elsewhere", "Stopped"), (reported.GetProperty("runBy").GetString(), reported.GetProperty("status").GetString()));
                Assert.Equal(["default", "heavy"], reported.GetProperty("reports")[0].GetProperty("pools").EnumerateArray().Select(p => p.GetString()));
            }
            finally
            {
                west.Kill(entireProcessTree: true);
            }
        }

        // A running Worker isn't removed; stopped, it is. The main one stays.
        await Problem(await owner.DeleteAsync($"{env}/workers/heavy"), 409, "conflict");
        await Ok<JsonElement>(await owner.PostAsync($"{env}/workers/heavy/stop", null));
        state = await Ok<JsonElement>(await owner.DeleteAsync($"{env}/workers/heavy"));
        Assert.DoesNotContain(state.GetProperty("instances").EnumerateArray(), w => w.GetProperty("id").GetString() == "heavy");
        await Problem(await owner.DeleteAsync($"{env}/workers/main"), 400, "validation");
        Assert.Equal(HttpStatusCode.OK, (await owner.PostAsync($"{env}/workers/main/stop", null)).StatusCode);
    }
}
