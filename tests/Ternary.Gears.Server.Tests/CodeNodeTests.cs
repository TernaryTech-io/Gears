using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Ternary.Gears.Licensing;
using static Ternary.Gears.Server.Tests.GearsApp;

namespace Ternary.Gears.Server.Tests;

/// <summary>
/// Node projects step 5 (decision 23): a pipeline's Code node. A mistake in its C# shows on the
/// node with its line as the pipeline is saved; Execute step and workflows don't take it; Gears
/// generates its class into the Worker, whose build compiles it, and a run uses it with the
/// project's models. Real builds and processes; needs a package feed with Ternary.Gears.Core
/// (build/pack-local.ps1, or GEARS_PACKAGE_FEED). A few minutes.
/// </summary>
[Trait("Category", "Integration")]
public class CodeNodeTests
{
    private const string Broken = """
        (NodeContext context) =>
        {
            context.State.Set("size", sizeOf(context));
            return Success();
        }
        """;

    // The models are Models.{Name}: the project's own classes.
    private const string Sizing = """
        (NodeContext context) =>
        {
            var total = context.State.Get<int?>("total") ?? 0;
            context.State.Set(nameof(Models.Order.Size).ToLowerInvariant(), total > 100 ? "big" : "small");
            return Success();
        }
        """;

    private static object Pipeline(string code) => new
    {
        pipeline = new
        {
            name = "orders",
            nodes = new object[]
            {
                new { id = "size", type = "Code", settings = (object)new { code } },
                new { id = "save", type = "Import", settings = (object)new { model = "Order" } }
            },
            connections = new[] { new { from = "size", output = "Success", to = "save" } }
        }
    };

    [Fact]
    public async Task A_code_nodes_mistake_shows_on_it_and_once_fixed_the_worker_runs_it_with_the_models()
    {
        Assert.SkipUnless(Directory.Exists(PackageFeed) && Directory.EnumerateFiles(PackageFeed, "Ternary.Gears.Core.*.nupkg").Any(),
            "No Ternary.Gears.Core in the package feed: run build/pack-local.ps1 (or set GEARS_PACKAGE_FEED).");
        using var app = new GearsApp(Edition.Enterprise);
        var owner = await app.ActivateAsync();
        var id = (await Ok<JsonElement>(await owner.PostAsJsonAsync("/api/projects", new { name = "Code Shop", provider = "SqlLite" }, Json))).GetProperty("id").GetString()!;
        await SaveModelAsync(owner, id, new
        {
            models = new[]
            {
                new { name = "Order", properties = new object[]
                {
                    new { name = "Number", type = "String", maxLength = 20 }, new { name = "Total", type = "Int", nullable = true },
                    new { name = "Size", type = "String", maxLength = 10, nullable = true }
                } }
            }
        });

        // A mistake: saved, with the error on the node and its line in the code.
        var saved = await Ok<JsonElement>(await owner.PostAsJsonAsync($"/api/projects/{id}/pipelines", Pipeline(Broken), Json));
        var issue = saved.GetProperty("issues").EnumerateArray().Single();
        Assert.Equal("nodes[size].settings.code", issue.GetProperty("path").GetString());
        Assert.StartsWith("Line 3: ", issue.GetProperty("message").GetString());
        Assert.Contains("sizeOf", issue.GetProperty("message").GetString());

        // Execute step doesn't run it: it's built into the Worker.
        var step = await owner.PostAsJsonAsync($"/api/projects/{id}/pipelines/step",
            new { pipeline = ((JsonElement)JsonSerializer.SerializeToElement(Pipeline(Sizing), Json)).GetProperty("pipeline"), node = "size", inputs = Array.Empty<object>() }, Json);
        Assert.Equal(HttpStatusCode.BadRequest, step.StatusCode);
        Assert.Contains("runs only in the Worker", await step.Content.ReadAsStringAsync());

        // Nor does a workflow, which the server runs.
        var workflow = await Ok<JsonElement>(await owner.PostAsJsonAsync($"/api/projects/{id}/workflows", new
        {
            workflow = new
            {
                name = "hooks",
                nodes = new object[] { new { id = "hook", type = "ManualTrigger" }, new { id = "size", type = "Code", settings = (object)new { code = Sizing } } },
                connections = new[] { new { from = "hook", output = "Success", to = "size" } }
            }
        }, Json));
        Assert.Contains(workflow.GetProperty("issues").EnumerateArray(), i => i.GetProperty("path").GetString() == "nodes[size]"
            && i.GetProperty("message").GetString()!.Contains("use Script"));

        // Fixed, it checks clean; the Worker's build compiles it, and a run sizes and saves the orders.
        saved = await Ok<JsonElement>(await owner.PutAsJsonAsync($"/api/projects/{id}/pipelines/orders", Pipeline(Sizing), Json));
        Assert.Empty(saved.GetProperty("issues").EnumerateArray());
        await RunSucceedsAsync(owner, id, await Ok<JsonElement>(await owner.PostAsync($"/api/projects/{id}/environments/development/worker/start", null)));
        await WaitForAsync(async () =>
        {
            var worker = await Ok<JsonElement>(await owner.GetAsync($"/api/projects/{id}/environments/development/worker"));
            return worker.GetProperty("status").GetString() == "Running" && worker.GetProperty("commit").GetString() == worker.GetProperty("environmentCommit").GetString();
        });
        foreach (var (number, total) in new[] { ("N-1", 20), ("N-2", 500) })
        {
            var runId = (await Ok<JsonElement>(await owner.PostAsJsonAsync($"/api/projects/{id}/environments/development/runs",
                new { pipeline = "orders", values = new { number, total } }, Json))).GetProperty("runId").GetString();
            await WaitForAsync(async () => (await Ok<JsonElement>(await owner.GetAsync($"/api/projects/{id}/environments/development/runs/{runId}")))
                .GetProperty("status").GetString() == "Completed");
        }
        var rows = await Ok<JsonElement>(await owner.PostAsJsonAsync($"/api/projects/{id}/query/run",
            new { source = "Order", columns = new[] { "Number", "Size" }, sort = new[] { new { field = "Number" } }, skip = 0, take = 10 }, Json));
        Assert.Equal([("N-1", "small"), ("N-2", "big")], rows.GetProperty("result").GetProperty("rows").EnumerateArray().Select(r => (r[0].GetString(), r[1].GetString())));

        await Ok<JsonElement>(await owner.PostAsync($"/api/projects/{id}/environments/development/worker/stop", null));
    }
}
