using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Ternary.Gears.Licensing;
using static Ternary.Gears.Server.Tests.GearsApp;

namespace Ternary.Gears.Server.Tests;

/// <summary>
/// A5 step 2 (decision 35): a Gate holds big orders for a person. In the environment's held
/// items they're listed by run and node; one is approved with its number corrected, and the
/// Worker saves it; one is rejected. An item already decided is skipped, and the run's history
/// says who did what. Real builds and processes; needs a package feed with Ternary.Gears.Core.
/// </summary>
[Trait("Category", "Integration")]
public class ReviewTests
{
    [Fact]
    public async Task Held_items_are_approved_with_a_correction_or_rejected_and_the_run_keeps_who_did_it()
    {
        Assert.SkipUnless(Directory.Exists(PackageFeed) && Directory.EnumerateFiles(PackageFeed, "Ternary.Gears.Core.*.nupkg").Any(),
            "No Ternary.Gears.Core in the package feed: run build/pack-local.ps1 (or set GEARS_PACKAGE_FEED).");
        using var app = new GearsApp(Edition.Enterprise);
        var owner = await app.ActivateAsync();
        var id = (await Ok<JsonElement>(await owner.PostAsJsonAsync("/api/projects", new { name = "Gate Shop", provider = "SqlLite" }, Json))).GetProperty("id").GetString()!;
        await SaveModelAsync(owner, id, new
        {
            models = new[]
            {
                new { name = "Order", properties = new object[] { new { name = "Number", type = "String", maxLength = 20 }, new { name = "Total", type = "Int", nullable = true } } }
            }
        });
        await Ok<JsonElement>(await owner.PostAsJsonAsync($"/api/projects/{id}/pipelines", new
        {
            pipeline = new
            {
                name = "orders",
                nodes = new object[]
                {
                    new { id = "gate", type = "Gate", settings = (object)new { condition = "{{ total > 100 }}", message = "{{ number }} is big." } },
                    new { id = "save", type = "Import", settings = (object)new { model = "Order" } }
                },
                connections = new[] { new { from = "gate", output = "Success", to = "save" } }
            }
        }, Json));
        await RunSucceedsAsync(owner, id, await Ok<JsonElement>(await owner.PostAsync($"/api/projects/{id}/environments/development/worker/start", null)));
        await WaitForAsync(async () =>
        {
            var worker = await Ok<JsonElement>(await owner.GetAsync($"/api/projects/{id}/environments/development/worker"));
            return worker.GetProperty("status").GetString() == "Running" && worker.GetProperty("commit").GetString() == worker.GetProperty("environmentCommit").GetString();
        });
        var runsPath = $"/api/projects/{id}/environments/development/runs";
        var runId = (await Ok<JsonElement>(await owner.PostAsJsonAsync(runsPath, new { pipeline = "orders", values = new { number = "N-1", total = 20 } }, Json)))
            .GetProperty("runId").GetString()!;
        foreach (var (number, total) in new[] { ("N-2", 500), ("N-3", 900) })
            await Ok<JsonElement>(await owner.PostAsJsonAsync(runsPath, new { pipeline = "orders", values = new { number, total } }, Json));

        // Both big ones held, each at its run's gate.
        JsonElement held = default;
        await WaitForAsync(async () =>
        {
            held = await Ok<JsonElement>(await owner.GetAsync($"/api/projects/{id}/environments/development/held?pipeline=orders"));
            return held.GetArrayLength() == 2;
        });
        Assert.All(held.EnumerateArray(), h => Assert.Equal(("gate", 1), (h.GetProperty("nodeId").GetString(), h.GetProperty("count").GetInt32())));
        async Task<(string Run, string Item)> HeldOf(string number)
        {
            foreach (var h in held.EnumerateArray())
            {
                var run = h.GetProperty("runId").GetString()!;
                var item = (await Ok<JsonElement>(await owner.GetAsync($"{runsPath}/{run}/items?node=gate&status=review"))).GetProperty("items")[0];
                if (item.GetProperty("input").GetProperty("values").GetProperty("number").GetString() == number)
                    return (run, item.GetProperty("id").GetString()!);
            }
            throw new InvalidOperationException($"{number} isn't held.");
        }
        var (bigRun, big) = await HeldOf("N-2");
        var (otherRun, other) = await HeldOf("N-3");

        // N-2 approved, with its number corrected; N-3 rejected (all held at its gate).
        var approved = await Ok<JsonElement>(await owner.PostAsJsonAsync($"{runsPath}/{bigRun}/held",
            new { decision = "approve", items = new[] { big }, corrections = new { number = "N-2b" } }, Json));
        Assert.Equal((1, 0), (approved.GetProperty("decided").GetInt32(), approved.GetProperty("skipped").GetInt32()));
        var rejected = await Ok<JsonElement>(await owner.PostAsJsonAsync($"{runsPath}/{otherRun}/held",
            new { decision = "reject", node = "gate", reason = "A test order." }, Json));
        Assert.Equal(1, rejected.GetProperty("decided").GetInt32());
        // Decided already: skipped.
        var again = await Ok<JsonElement>(await owner.PostAsJsonAsync($"{runsPath}/{bigRun}/held", new { decision = "reject", items = new[] { big } }, Json));
        Assert.Equal((0, 1), (again.GetProperty("decided").GetInt32(), again.GetProperty("skipped").GetInt32()));
        Assert.Equal(HttpStatusCode.BadRequest, (await owner.PostAsJsonAsync($"{runsPath}/{bigRun}/held", new { decision = "approve" }, Json)).StatusCode);

        // The Worker saves N-1 and the corrected N-2.
        JsonElement rows = default;
        await WaitForAsync(async () =>
        {
            rows = await Ok<JsonElement>(await owner.PostAsJsonAsync($"/api/projects/{id}/query/run",
                new { source = "Order", columns = new[] { "Number" }, sort = new[] { new { field = "Number" } }, skip = 0, take = 10 }, Json));
            return rows.GetProperty("result").GetProperty("rows").GetArrayLength() == 2;
        });
        Assert.Equal(["N-1", "N-2b"], rows.GetProperty("result").GetProperty("rows").EnumerateArray().Select(r => r[0].GetString()));
        Assert.Empty((await Ok<JsonElement>(await owner.GetAsync($"/api/projects/{id}/environments/development/held"))).EnumerateArray());

        // Each run's history: who started it, and who decided what.
        var history = await Ok<JsonElement>(await owner.GetAsync($"{runsPath}/{bigRun}/history"));
        Assert.Equal(["Started", "Approved"], history.EnumerateArray().Select(e => e.GetProperty("action").GetString()));
        var approval = history[1];
        Assert.Equal(("gate", 1), (approval.GetProperty("nodeId").GetString(), approval.GetProperty("count").GetInt32()));
        Assert.Contains("number to \"N-2b\"", approval.GetProperty("details").GetString());
        Assert.False(string.IsNullOrEmpty(approval.GetProperty("by").GetString()));
        // When, in UTC (it's stored so, and must be sent so).
        Assert.EndsWith("Z", approval.GetProperty("at").GetString());
        Assert.InRange((DateTime.UtcNow - approval.GetProperty("at").GetDateTime().ToUniversalTime()).TotalMinutes, -1, 30);
        Assert.Equal(["Started", "Rejected"], (await Ok<JsonElement>(await owner.GetAsync($"{runsPath}/{otherRun}/history"))).EnumerateArray()
            .Select(e => e.GetProperty("action").GetString()));
        var gate = (await Ok<JsonElement>(await owner.GetAsync($"{runsPath}/{otherRun}/items?node=gate"))).GetProperty("items")[0];
        Assert.Equal("Failed", gate.GetProperty("status").GetString());
        Assert.EndsWith(": A test order.", gate.GetProperty("message").GetString());
        Assert.Single((await Ok<JsonElement>(await owner.GetAsync($"{runsPath}/{runId}/history"))).EnumerateArray());

        await Ok<JsonElement>(await owner.PostAsync($"/api/projects/{id}/environments/development/worker/stop", null));
    }
}
