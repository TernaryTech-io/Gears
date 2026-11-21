using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Ternary.Gears.Licensing;
using static Ternary.Gears.Server.Tests.GearsApp;

namespace Ternary.Gears.Server.Tests;

/// <summary>
/// A5 step 4 (decisions 38–40): rows pass an Analyze node with the Order shape as its target, and
/// are saved. A run's profile, read from the environment's database, counts the values that won't
/// fit; the saved rows' model is profiled on demand against the same shape. Real builds and
/// processes; needs a package feed with Ternary.Gears.Core.
/// </summary>
[Trait("Category", "Integration")]
public class ProfileTests
{
    private static JsonElement Property(JsonElement profile, string name)
        => profile.GetProperty("properties").EnumerateArray().Single(p => p.GetProperty("property").GetString() == name);

    private static string[] Misfits(JsonElement property)
        => [.. property.GetProperty("misfits").EnumerateArray().Select(m => $"{m.GetProperty("value").GetString()}: {m.GetProperty("count").GetInt32()}")];

    [Fact]
    public async Task A_runs_profile_and_a_models_count_what_wont_fit_the_target()
    {
        Assert.SkipUnless(Directory.Exists(PackageFeed) && Directory.EnumerateFiles(PackageFeed, "Ternary.Gears.Core.*.nupkg").Any(),
            "No Ternary.Gears.Core in the package feed: run build/pack-local.ps1 (or set GEARS_PACKAGE_FEED).");
        using var app = new GearsApp(Edition.Enterprise);
        var owner = await app.ActivateAsync();
        var id = (await Ok<JsonElement>(await owner.PostAsJsonAsync("/api/projects", new { name = "Profile Shop", provider = "SqlLite" }, Json))).GetProperty("id").GetString()!;
        await SaveModelAsync(owner, id, new
        {
            models = new object[]
            {
                new { name = "Row", properties = new object[]
                {
                    new { name = "Number", type = "String", maxLength = 50 }, new { name = "Total", type = "String", maxLength = 20, nullable = true },
                    new { name = "Due", type = "String", maxLength = 20, nullable = true }
                } },
                new { name = "Order", shape = true, properties = new object[]
                {
                    new { name = "Number", type = "String", maxLength = 5, required = true }, new { name = "Total", type = "Int", required = true },
                    new { name = "Due", type = "DateTime", nullable = true }
                } }
            }
        });
        await Ok<JsonElement>(await owner.PostAsJsonAsync($"/api/projects/{id}/pipelines", new
        {
            pipeline = new
            {
                name = "rows",
                nodes = new object[]
                {
                    new { id = "analyze", type = "Analyze", settings = (object)new { target = "Order" } },
                    new { id = "save", type = "Import", settings = (object)new { model = "Row" } }
                },
                connections = new[] { new { from = "analyze", output = "Success", to = "save" } }
            }
        }, Json));
        await RunSucceedsAsync(owner, id, await Ok<JsonElement>(await owner.PostAsync($"/api/projects/{id}/environments/development/worker/start", null)));
        await WaitForAsync(async () =>
        {
            var worker = await Ok<JsonElement>(await owner.GetAsync($"/api/projects/{id}/environments/development/worker"));
            return worker.GetProperty("status").GetString() == "Running" && worker.GetProperty("commit").GetString() == worker.GetProperty("environmentCommit").GetString();
        });
        var runsPath = $"/api/projects/{id}/environments/development/runs";
        List<string> runIds = [];
        foreach (var values in new object[]
        {
            new { number = "N-1", total = "5", due = "2026-01-31" }, new { number = "N-0002x", total = "abc", due = "31/01/2026" }, new { number = "N-3", total = "7" }
        })
        {
            var runId = (await Ok<JsonElement>(await owner.PostAsJsonAsync(runsPath, new { pipeline = "rows", values }, Json))).GetProperty("runId").GetString()!;
            runIds.Add(runId);
            await WaitForAsync(async () => (await Ok<JsonElement>(await owner.GetAsync($"{runsPath}/{runId}"))).GetProperty("status").GetString() == "Completed");
        }

        // The bad row's run: its Analyze node's profile, against Order.
        var profiles = await Ok<JsonElement>(await owner.GetAsync($"{runsPath}/{runIds[1]}/profile"));
        var analyze = Assert.Single(profiles.EnumerateArray());
        Assert.Equal(("analyze", "Order", 1), (analyze.GetProperty("nodeId").GetString(), analyze.GetProperty("target").GetString(), analyze.GetProperty("items").GetInt32()));
        Assert.Equal(["Longer than 5: 1"], Misfits(Property(analyze, "Number")));
        Assert.Equal(["Not a whole number: 1"], Misfits(Property(analyze, "Total")));
        Assert.Equal(["Not a date: 1"], Misfits(Property(analyze, "Due")));
        Assert.NotEmpty(Property(analyze, "Total").GetProperty("attention").EnumerateArray());
        Assert.Empty((await Ok<JsonElement>(await owner.GetAsync($"{runsPath}/{runIds[0]}/profile?node=save"))).EnumerateArray());

        // The saved rows, profiled on demand against Order.
        var profilePath = $"/api/projects/{id}/environments/development/profile";
        var rows = await Ok<JsonElement>(await owner.GetAsync($"{profilePath}?model=Row&target=Order"));
        Assert.Equal(("Row", "Order", 3, false), (rows.GetProperty("model").GetString(), rows.GetProperty("target").GetString(), rows.GetProperty("rows").GetInt32(),
            rows.GetProperty("partial").GetBoolean()));
        var number = Property(rows, "Number");
        Assert.Equal(3, number.GetProperty("seen").GetInt32());
        Assert.Equal(["Longer than 5: 1"], Misfits(number));
        Assert.Contains(number.GetProperty("formats").EnumerateArray(), f => f.GetProperty("value").GetString() == "A-9" && f.GetProperty("count").GetInt32() == 2);
        var total = Property(rows, "Total");
        Assert.Equal(("5", "7"), (total.GetProperty("min").GetString(), total.GetProperty("max").GetString()));
        Assert.Equal(1, Property(rows, "Due").GetProperty("null").GetInt32());
        // Without a target: the values only.
        Assert.Empty(Misfits(Property(await Ok<JsonElement>(await owner.GetAsync($"{profilePath}?model=Row")), "Total")));
        Assert.Equal(HttpStatusCode.NotFound, (await owner.GetAsync($"{profilePath}?model=Nothing")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await owner.GetAsync($"{profilePath}?model=Row&target=Nothing")).StatusCode);

        await Ok<JsonElement>(await owner.PostAsync($"/api/projects/{id}/environments/development/worker/stop", null));
    }
}
