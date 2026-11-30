using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Ternary.Gears.Automation;
using Ternary.Gears.Licensing;
using static Ternary.Gears.Server.Tests.GearsApp;

namespace Ternary.Gears.Server.Tests;

/// <summary>
/// A5 step 5 (decisions 36, 41–43): a workflow's Schedule fires when it's due, and a time missed
/// while the server was stopped is kept as missed; an environment's switch stops them. A
/// pipeline's schedule run by hand misses while the Worker is stopped, then starts it. A page
/// action starts the pipeline with an item per row, for an Editor and not a Viewer, and runs a
/// workflow that gives its result back. Real builds and processes; needs a package feed with
/// Ternary.Gears.Core.
/// </summary>
[Trait("Category", "Integration")]
public class TriggerTests
{
    private static object Save(string trigger, object settings, string kind) => new Dictionary<string, object>
    {
        [kind] = new
        {
            name = kind == "workflow" ? "stamp" : "orders",
            nodes = new object[]
            {
                new { id = "when", type = trigger, settings },
                new { id = "shape", type = "Map", settings = (object)new { target = "Order", mappings = new object[]
                    { new { target = "Number", expression = kind == "workflow" ? "{{ scheduledFor }}" : "{{ number }}" } } } },
                new { id = "save", type = "Import", settings = (object)new { model = "Order" } }
            },
            connections = new[] { new { from = "when", output = "Success", to = "shape" }, new { from = "shape", output = "Success", to = "save" } }
        }
    };

    [Fact]
    public async Task Schedules_fire_when_due_and_page_actions_run_for_the_roles_they_name()
    {
        Assert.SkipUnless(Directory.Exists(PackageFeed) && Directory.EnumerateFiles(PackageFeed, "Ternary.Gears.Core.*.nupkg").Any(),
            "No Ternary.Gears.Core in the package feed: run build/pack-local.ps1 (or set GEARS_PACKAGE_FEED).");
        using var app = new GearsApp(Edition.Enterprise);
        var owner = await app.ActivateAsync();
        var id = (await Ok<JsonElement>(await owner.PostAsJsonAsync("/api/projects", new { name = "Trigger Shop", provider = "SqlLite" }, Json))).GetProperty("id").GetString()!;
        await SaveModelAsync(owner, id, new { models = new[] { new { name = "Order", properties = new object[] { new { name = "Number", type = "String", maxLength = 60 } } } } });
        var env = $"/api/projects/{id}/environments/development";
        async Task<string[]> NumbersAsync()
        {
            var rows = await Ok<JsonElement>(await owner.PostAsJsonAsync($"/api/projects/{id}/query/run",
                new { source = "Order", columns = new[] { "Number" }, sort = new[] { new { field = "Number" } }, skip = 0, take = 20 }, Json));
            return [.. rows.GetProperty("result").GetProperty("rows").EnumerateArray().Select(r => r[0].GetString()!)];
        }

        // A workflow on a schedule: every minute.
        await Ok<JsonElement>(await owner.PostAsJsonAsync($"/api/projects/{id}/workflows", Save("ScheduleTrigger", new { every = "Minutes", interval = 1 }, "workflow"), Json));
        var schedules = await Ok<JsonElement>(await owner.GetAsync($"{env}/schedules"));
        Assert.True(schedules.GetProperty("on").GetBoolean());
        var stamp = Assert.Single(schedules.GetProperty("schedules").EnumerateArray());
        Assert.Equal(("workflow", "stamp", "when", "Every minute"), (stamp.GetProperty("kind").GetString(), stamp.GetProperty("automation").GetString(),
            stamp.GetProperty("nodeId").GetString(), stamp.GetProperty("description").GetString()));
        Assert.Equal(3, stamp.GetProperty("next").GetArrayLength());

        // The scheduler, as the server ticks it: first seen, it counts from then; due, it fires.
        var triggers = app.Services.GetRequiredService<AutomationTriggers>();
        var start = new DateTime(2030, 1, 1, 9, 0, 30, DateTimeKind.Utc);
        await triggers.TickAsync(start);
        await triggers.TickAsync(start.AddSeconds(20));
        Assert.Empty(await NumbersAsync());
        await triggers.TickAsync(start.AddSeconds(40));
        await WaitForAsync(async () => (await NumbersAsync()).Length == 1);
        Assert.StartsWith("2030-01-01T09:01:00", (await NumbersAsync())[0]);
        await WaitForAsync(async () => (await Ok<JsonElement>(await owner.GetAsync($"{env}/schedules"))).GetProperty("schedules")[0].GetProperty("lastResult").ValueKind == JsonValueKind.String);
        stamp = (await Ok<JsonElement>(await owner.GetAsync($"{env}/schedules"))).GetProperty("schedules")[0];
        Assert.False(stamp.GetProperty("missed").GetBoolean());
        Assert.Contains("completed", stamp.GetProperty("lastResult").GetString());
        // The server stopped for a while: the time passed is missed, not made up.
        await triggers.TickAsync(start.AddMinutes(30));
        stamp = (await Ok<JsonElement>(await owner.GetAsync($"{env}/schedules"))).GetProperty("schedules")[0];
        Assert.True(stamp.GetProperty("missed").GetBoolean());
        Assert.Contains("wasn't running", stamp.GetProperty("lastResult").GetString());
        // Switched off in Development: due times pass without a run.
        Assert.False((await Ok<JsonElement>(await owner.PutAsJsonAsync($"{env}/schedules", new { on = false }, Json))).GetProperty("on").GetBoolean());
        await triggers.TickAsync(start.AddMinutes(31));
        await triggers.TickAsync(start.AddMinutes(33));
        await Task.Delay(2000);
        Assert.Single(await NumbersAsync());

        // A pipeline with a Schedule and a Page action for Editors; run by hand while the Worker is stopped, it misses.
        await Ok<JsonElement>(await owner.PostAsJsonAsync($"/api/projects/{id}/pipelines", new
        {
            pipeline = new
            {
                name = "orders",
                nodes = new object[]
                {
                    new { id = "nightly", type = "ScheduleTrigger", settings = (object)new { every = "Day", at = "02:00", timeZone = "Europe/London" } },
                    new { id = "page", type = "PageActionTrigger", settings = (object)new { role = "Editor" } },
                    new { id = "save", type = "Import", settings = (object)new { model = "Order" } }
                },
                connections = new[] { new { from = "nightly", output = "Success", to = "save" }, new { from = "page", output = "Success", to = "save" } }
            }
        }, Json));
        var run = new { kind = "pipeline", automation = "orders", node = "nightly" };
        Assert.Equal(HttpStatusCode.Conflict, (await owner.PostAsJsonAsync($"{env}/schedules/run", run, Json)).StatusCode);
        await RunSucceedsAsync(owner, id, await Ok<JsonElement>(await owner.PostAsync($"{env}/worker/start", null)));
        await WaitForAsync(async () =>
        {
            var worker = await Ok<JsonElement>(await owner.GetAsync($"{env}/worker"));
            return worker.GetProperty("status").GetString() == "Running" && worker.GetProperty("commit").GetString() == worker.GetProperty("environmentCommit").GetString();
        });

        // The page action: an Editor starts it with two rows, an item each; a Viewer may not.
        var actions = await Ok<JsonElement>(await owner.GetAsync($"{env}/page-actions"));
        Assert.Equal([("pipeline", "orders", "Editor")], actions.EnumerateArray().Select(a => (a.GetProperty("kind").GetString(), a.GetProperty("automation").GetString(),
            a.GetProperty("role").GetString())));
        var editor = await MemberAsync(app, owner, id, "editor@example.com", "Editor");
        var viewer = await MemberAsync(app, owner, id, "viewer@example.com", "Viewer");
        var rows = new { kind = "pipeline", name = "orders", rows = new[] { new { number = "P-1" }, new { number = "P-2" } } };
        Assert.Equal(HttpStatusCode.Forbidden, (await viewer.PostAsJsonAsync($"{env}/page-actions/run", rows, Json)).StatusCode);
        var started = await Ok<JsonElement>(await editor.PostAsJsonAsync($"{env}/page-actions/run", rows, Json));
        Assert.Equal(("pipeline", 2), (started.GetProperty("kind").GetString(), started.GetProperty("items").GetInt32()));
        await WaitForAsync(async () => (await NumbersAsync()).Contains("P-2"));
        Assert.Equal(["P-1", "P-2"], (await NumbersAsync()).Where(n => n.StartsWith("P-")));
        var history = await Ok<JsonElement>(await owner.GetAsync($"{env}/runs/{started.GetProperty("runId").GetString()}/history"));
        Assert.Contains("From a page, with 2 items", history[0].GetProperty("details").GetString());

        // A workflow from a page gives its result back.
        await Ok<JsonElement>(await owner.PostAsJsonAsync($"/api/projects/{id}/workflows", new
        {
            workflow = new
            {
                name = "count",
                nodes = new object[] { new { id = "page", type = "PageActionTrigger", settings = new { runs = "onceForAllRows" } } },
                connections = Array.Empty<object>()
            }
        }, Json));
        var counted = await Ok<JsonElement>(await viewer.PostAsJsonAsync($"{env}/page-actions/run", new { kind = "workflow", name = "count", rows = new[] { new { number = "A" }, new { number = "B" } } }, Json));
        Assert.Equal("Completed", counted.GetProperty("status").GetString());
        // Once for all rows: its last step's first item holds the rows it was given.
        Assert.Equal(2, counted.GetProperty("result").GetProperty("rows").GetArrayLength());

        // Once per row (the default, Trigger-Models-Plan step 7): a run each, its item the row's values and the
        // action's; the page gets each run's result.
        await Ok<JsonElement>(await owner.PostAsJsonAsync($"/api/projects/{id}/workflows", new
        {
            workflow = new { name = "each", nodes = new object[] { new { id = "page", type = "PageActionTrigger" } }, connections = Array.Empty<object>() }
        }, Json));
        var each = await Ok<JsonElement>(await viewer.PostAsJsonAsync($"{env}/page-actions/run",
            new { kind = "workflow", name = "each", rows = new[] { new { number = "A" }, new { number = "B" } }, values = new { batch = "Q4" } }, Json));
        Assert.Equal(("Completed", 2), (each.GetProperty("status").GetString(), each.GetProperty("items").GetInt32()));
        Assert.Equal([("A", "Q4"), ("B", "Q4")], each.GetProperty("result").EnumerateArray()
            .Select(r => (r.GetProperty("number").GetString(), r.GetProperty("batch").GetString())));
        Assert.False(each.GetProperty("result")[0].TryGetProperty("rows", out _));
        Assert.Equal(HttpStatusCode.NotFound, (await owner.PostAsJsonAsync($"{env}/page-actions/run", new { kind = "workflow", name = "stamp" }, Json)).StatusCode);

        await Ok<JsonElement>(await owner.PostAsync($"{env}/worker/stop", null));
    }
}
