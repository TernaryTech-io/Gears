using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Ternary.Gears.Licensing;
using static Ternary.Gears.Server.Tests.GearsApp;

namespace Ternary.Gears.Server.Tests;

/// <summary>
/// A5 step 3 (decision 37): a mistake in a Map saves an order with the wrong total. The Map is
/// fixed and rerun: the order is updated, not made twice. Rolled back from the Map, the order it
/// created is deleted; rerun, it's made again. Another pipeline's update is rolled back, and the
/// order gets its earlier total back. The runs' history and the environment's say who did what.
/// Real builds and processes; needs a package feed with Ternary.Gears.Core.
/// </summary>
[Trait("Category", "Integration")]
public class RerunTests
{
    private static object Orders(string total) => new
    {
        pipeline = new
        {
            name = "orders",
            nodes = new object[]
            {
                new { id = "map", type = "Map", settings = (object)new { target = "Order", mappings = new object[]
                {
                    new { target = "Number", expression = "{{ number }}" }, new { target = "Total", expression = total }
                } } },
                new { id = "save", type = "Import", settings = (object)new { model = "Order" } }
            },
            connections = new[] { new { from = "map", output = "Success", to = "save" } }
        }
    };

    [Fact]
    public async Task A_fixed_map_is_rerun_without_duplicates_and_rollbacks_delete_or_restore_what_imports_wrote()
    {
        Assert.SkipUnless(Directory.Exists(PackageFeed) && Directory.EnumerateFiles(PackageFeed, "Ternary.Gears.Core.*.nupkg").Any(),
            "No Ternary.Gears.Core in the package feed: run build/pack-local.ps1 (or set GEARS_PACKAGE_FEED).");
        using var app = new GearsApp(Edition.Enterprise);
        var owner = await app.ActivateAsync();
        var id = (await Ok<JsonElement>(await owner.PostAsJsonAsync("/api/projects", new { name = "Rerun Shop", provider = "SqlLite" }, Json))).GetProperty("id").GetString()!;
        await SaveModelAsync(owner, id, new
        {
            models = new[]
            {
                new { name = "Order", properties = new object[] { new { name = "Number", type = "String", maxLength = 20 }, new { name = "Total", type = "Int", nullable = true } } }
            }
        });
        // The mistake: the total times ten. And a pipeline that changes an order's total by its number.
        await Ok<JsonElement>(await owner.PostAsJsonAsync($"/api/projects/{id}/pipelines", Orders("{{ total * 10 }}"), Json));
        await Ok<JsonElement>(await owner.PostAsJsonAsync($"/api/projects/{id}/pipelines", new
        {
            pipeline = new
            {
                name = "totals",
                nodes = new object[] { new { id = "change", type = "Import", settings = (object)new { model = "Order", mode = "Update", key = "Number" } } },
                connections = Array.Empty<object>()
            }
        }, Json));
        async Task StartWorkerAsync()
        {
            await RunSucceedsAsync(owner, id, await Ok<JsonElement>(await owner.PostAsync($"/api/projects/{id}/environments/development/worker/start", null)));
            await WaitForAsync(async () =>
            {
                var worker = await Ok<JsonElement>(await owner.GetAsync($"/api/projects/{id}/environments/development/worker"));
                return worker.GetProperty("status").GetString() == "Running" && worker.GetProperty("commit").GetString() == worker.GetProperty("environmentCommit").GetString();
            });
        }
        async Task<(string? Number, int? Total)[]> OrdersAsync()
        {
            var rows = await Ok<JsonElement>(await owner.PostAsJsonAsync($"/api/projects/{id}/query/run",
                new { source = "Order", columns = new[] { "Number", "Total" }, sort = new[] { new { field = "Number" } }, skip = 0, take = 10 }, Json));
            return [.. rows.GetProperty("result").GetProperty("rows").EnumerateArray()
                .Select(r => (r[0].GetString(), r[1].ValueKind == JsonValueKind.Number ? r[1].GetInt32() : (int?)null))];
        }
        async Task UntilAsync(params (string?, int?)[] expected) => await WaitForAsync(async () => (await OrdersAsync()).SequenceEqual(expected));
        await StartWorkerAsync();

        var runsPath = $"/api/projects/{id}/environments/development/runs";
        var runId = (await Ok<JsonElement>(await owner.PostAsJsonAsync(runsPath,
            new { pipeline = "orders", values = new { number = "N-1", total = 5 }, sourceType = "Row", sourceId = "1" }, Json))).GetProperty("runId").GetString()!;
        await UntilAsync(("N-1", 50));

        // Fixed, and the Map rerun: the order is updated (Create on a rerun updates what the run made).
        Assert.Empty((await Ok<JsonElement>(await owner.PutAsJsonAsync($"/api/projects/{id}/pipelines/orders", Orders("{{ total }}"), Json)))
            .GetProperty("issues").EnumerateArray());
        await StartWorkerAsync();
        var rerun = await Ok<JsonElement>(await owner.PostAsJsonAsync($"{runsPath}/{runId}/rerun", new { node = "map" }, Json));
        Assert.Equal((1, 1, 0), (rerun.GetProperty("items").GetInt32(), rerun.GetProperty("after").GetInt32(), rerun.GetProperty("skipped").GetInt32()));
        await UntilAsync(("N-1", 5));
        await WaitForAsync(async () => (await Ok<JsonElement>(await owner.GetAsync($"{runsPath}/{runId}"))).GetProperty("status").GetString() == "Completed");
        var detail = await Ok<JsonElement>(await owner.GetAsync($"{runsPath}/{runId}"));
        Assert.Contains(detail.GetProperty("nodes").EnumerateArray(), n => n.GetProperty("nodeId").GetString() == "save"
            && n.GetProperty("status").GetString() == "Replaced" && n.GetProperty("count").GetInt32() == 1);
        Assert.Single(detail.GetProperty("outputs").EnumerateArray(), o => o.GetProperty("nodeId").GetString() == "save");

        // Rolled back from the Map: the run made the order, so it's deleted. Rerun, it's made again.
        var back = await Ok<JsonElement>(await owner.PostAsJsonAsync($"{runsPath}/{runId}/rollback", new { node = "map" }, Json));
        Assert.Equal((1, 1, 1, 0), (back.GetProperty("items").GetInt32(), back.GetProperty("after").GetInt32(), back.GetProperty("deleted").GetInt32(),
            back.GetProperty("restored").GetInt32()));
        Assert.Empty(await OrdersAsync());
        Assert.Equal(0, (await Ok<JsonElement>(await owner.PostAsJsonAsync($"{runsPath}/{runId}/rollback", new { node = "map" }, Json))).GetProperty("items").GetInt32());
        Assert.Equal(1, (await Ok<JsonElement>(await owner.PostAsJsonAsync($"{runsPath}/{runId}/rerun", new { node = "map" }, Json))).GetProperty("items").GetInt32());
        await UntilAsync(("N-1", 5));

        // Another run changes its total; rolled back, the order has its total back.
        var change = (await Ok<JsonElement>(await owner.PostAsJsonAsync(runsPath, new { pipeline = "totals", values = new { number = "N-1", total = 7 } }, Json)))
            .GetProperty("runId").GetString()!;
        await UntilAsync(("N-1", 7));
        await WaitForAsync(async () => (await Ok<JsonElement>(await owner.GetAsync($"{runsPath}/{change}"))).GetProperty("status").GetString() == "Completed");
        // The orders run's import can't go back now without losing that change.
        Assert.Equal(HttpStatusCode.Conflict, (await owner.PostAsJsonAsync($"{runsPath}/{runId}/rollback", new { node = "save" }, Json)).StatusCode);
        var restored = await Ok<JsonElement>(await owner.PostAsJsonAsync($"{runsPath}/{change}/rollback", new { node = "change" }, Json));
        Assert.Equal((1, 0, 1), (restored.GetProperty("items").GetInt32(), restored.GetProperty("deleted").GetInt32(), restored.GetProperty("restored").GetInt32()));
        Assert.Equal([("N-1", 5)], await OrdersAsync());

        // Refused: a node the pipeline doesn't have.
        Assert.Equal(HttpStatusCode.Conflict, (await owner.PostAsJsonAsync($"{runsPath}/{runId}/rerun", new { node = "nowhere" }, Json)).StatusCode);

        // The history: each run's, and the environment's, newest first.
        Assert.Equal(["Started", "Reran", "Rolled back", "Reran"], (await Ok<JsonElement>(await owner.GetAsync($"{runsPath}/{runId}/history"))).EnumerateArray()
            .Select(e => e.GetProperty("action").GetString()));
        var environment = await Ok<JsonElement>(await owner.GetAsync($"/api/projects/{id}/environments/development/run-history"));
        Assert.Equal(["Rolled back", "Started", "Reran", "Rolled back", "Reran", "Started"], environment.EnumerateArray().Select(e => e.GetProperty("action").GetString()));
        Assert.Equal("totals", environment[0].GetProperty("pipeline").GetString());
        Assert.Contains("1 restored", environment[0].GetProperty("details").GetString());

        await Ok<JsonElement>(await owner.PostAsync($"/api/projects/{id}/environments/development/worker/stop", null));
    }
}
