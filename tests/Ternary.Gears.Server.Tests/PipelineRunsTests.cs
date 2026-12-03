using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Ternary.Gears.Licensing;
using static Ternary.Gears.Server.Tests.GearsApp;

namespace Ternary.Gears.Server.Tests;

/// <summary>
/// A5 step 1 (decision 34): the server reads an environment's runs in its database, whether the
/// Worker is running or not: the runs, a run's counts by node, status and output, a node's items,
/// and an item's path with its states and its source record's lineage. Real builds and processes;
/// needs a package feed with Ternary.Gears.Core (build/pack-local.ps1, or GEARS_PACKAGE_FEED).
/// </summary>
[Trait("Category", "Integration")]
public class PipelineRunsTests
{
    [Fact]
    public async Task A_runs_counts_items_and_paths_are_read_from_the_environments_database()
    {
        Assert.SkipUnless(Directory.Exists(PackageFeed) && Directory.EnumerateFiles(PackageFeed, "Ternary.Gears.Core.*.nupkg").Any(),
            "No Ternary.Gears.Core in the package feed: run build/pack-local.ps1 (or set GEARS_PACKAGE_FEED).");
        using var app = new GearsApp(Edition.Enterprise);
        var owner = await app.ActivateAsync();
        var id = (await Ok<JsonElement>(await owner.PostAsJsonAsync("/api/projects", new { name = "Run Shop", provider = "SqlLite" }, Json))).GetProperty("id").GetString()!;
        await SaveModelAsync(owner, id, new
        {
            models = new[]
            {
                new { name = "Order", properties = new object[] { new { name = "Number", type = "String", maxLength = 20 }, new { name = "Total", type = "Int", nullable = true } } }
            }
        });
        var runsPath = $"/api/projects/{id}/environments/development/runs";

        // Nothing has run: no runs (the work tables aren't there yet), and no such run.
        Assert.Empty((await Ok<JsonElement>(await owner.GetAsync(runsPath))).EnumerateArray());
        Assert.Equal(HttpStatusCode.NotFound, (await owner.GetAsync($"{runsPath}/{Guid.NewGuid()}")).StatusCode);

        // Orders over 100 are held by a rule; the rest are saved.
        await Ok<JsonElement>(await owner.PostAsJsonAsync($"/api/projects/{id}/pipelines", new
        {
            pipeline = new
            {
                name = "orders",
                nodes = new object[]
                {
                    new { id = "check", type = "Rule", settings = (object)new { condition = "{{ total <= 100 }}", message = "{{ number }} is too big." } },
                    new { id = "save", type = "Import", settings = (object)new { model = "Order" } }
                },
                connections = new[] { new { from = "check", output = "Success", to = "save" } }
            }
        }, Json));
        await RunSucceedsAsync(owner, id, await Ok<JsonElement>(await owner.PostAsync($"/api/projects/{id}/environments/development/worker/start", null)));
        await WaitForAsync(async () =>
        {
            var worker = await Ok<JsonElement>(await owner.GetAsync($"/api/projects/{id}/environments/development/worker"));
            return worker.GetProperty("status").GetString() == "Running" && worker.GetProperty("commit").GetString() == worker.GetProperty("environmentCommit").GetString();
        });
        List<string> started = [];
        foreach (var (number, total) in new[] { ("N-1", 20), ("N-2", 500) })
        {
            // Each from a source record (a row of another system, say).
            var runId = (await Ok<JsonElement>(await owner.PostAsJsonAsync(runsPath,
                    new { pipeline = "orders", values = new { number, total }, sourceType = "Row", sourceId = number }, Json)))
                .GetProperty("runId").GetString()!;
            started.Add(runId);
            await WaitForAsync(async () => (await Ok<JsonElement>(await owner.GetAsync($"{runsPath}/{runId}"))).GetProperty("nodes").EnumerateArray()
                .All(n => n.GetProperty("status").GetString() is not ("Queued" or "Running")));
        }
        // Read with the Worker stopped.
        await Ok<JsonElement>(await owner.PostAsync($"/api/projects/{id}/environments/development/worker/stop", null));

        var list = await Ok<JsonElement>(await owner.GetAsync($"{runsPath}?pipeline=orders"));
        Assert.Equal(started.AsEnumerable().Reverse(), list.EnumerateArray().Select(r => r.GetProperty("runId").GetString()));
        Assert.Empty((await Ok<JsonElement>(await owner.GetAsync($"{runsPath}?pipeline=other"))).EnumerateArray());

        // The first run: through the rule and saved. Its counts by output are the canvas's.
        var first = await Ok<JsonElement>(await owner.GetAsync($"{runsPath}/{started[0]}"));
        Assert.Equal(("orders", "Completed"), (first.GetProperty("pipeline").GetString(), first.GetProperty("status").GetString()));
        Assert.Equal(["check:Success:1", "save:Success:1"], first.GetProperty("outputs").EnumerateArray()
            .Select(o => $"{o.GetProperty("nodeId").GetString()}:{o.GetProperty("output").GetString()}:{o.GetProperty("count").GetInt32()}").Order());

        // The second: held at the rule, with its message, and the values it arrived with.
        var held = await Ok<JsonElement>(await owner.GetAsync($"{runsPath}/{started[1]}/items?node=check&status=review"));
        Assert.Equal(1, held.GetProperty("total").GetInt32());
        var item = held.GetProperty("items")[0];
        Assert.Equal(("Review", "N-2 is too big."), (item.GetProperty("status").GetString(), item.GetProperty("message").GetString()));
        Assert.Equal("N-2", item.GetProperty("input").GetProperty("values").GetProperty("number").GetString());
        Assert.Equal(0, (await Ok<JsonElement>(await owner.GetAsync($"{runsPath}/{started[1]}/items?node=save"))).GetProperty("total").GetInt32());
        Assert.Equal(HttpStatusCode.BadRequest, (await owner.GetAsync($"{runsPath}/{started[1]}/items?node=check&status=lost")).StatusCode);

        // The saved item's path: the rule, then Import, which carried it on as the Order it saved.
        var saved = (await Ok<JsonElement>(await owner.GetAsync($"{runsPath}/{started[0]}/items?node=save"))).GetProperty("items")[0];
        var path = await Ok<JsonElement>(await owner.GetAsync($"{runsPath}/items/{saved.GetProperty("id").GetString()}"));
        Assert.Equal(["check", "save"], path.GetProperty("path").EnumerateArray().Select(s => s.GetProperty("nodeId").GetString()));
        var save = path.GetProperty("path")[1];
        Assert.Equal("Done", save.GetProperty("status").GetString());
        Assert.Equal("N-1", save.GetProperty("result").GetProperty("values").GetProperty("record").GetProperty("Number").GetString());
        Assert.Equal(("Row", "N-1"), (path.GetProperty("source").GetProperty("type").GetString(), path.GetProperty("source").GetProperty("id").GetString()));
        // Its source record's lineage: imported as that Order.
        var import = path.GetProperty("lineage").EnumerateArray().Single(l => l.GetProperty("kind").GetString() == "Import");
        Assert.Equal(("Order", save.GetProperty("result").GetProperty("values").GetProperty("record").GetProperty("Id").GetString()),
            (import.GetProperty("targetType").GetString(), import.GetProperty("targetId").GetString()));

        // Cancelling a finished run cancels nothing.
        Assert.Equal(0, (await Ok<JsonElement>(await owner.PostAsync($"{runsPath}/{started[0]}/cancel", null))).GetProperty("cancelled").GetInt32());
    }
}
