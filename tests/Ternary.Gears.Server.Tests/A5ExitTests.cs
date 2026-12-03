using System.Diagnostics;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Ternary.Gears.Licensing;
using static Ternary.Gears.Server.Tests.GearsApp;

namespace Ternary.Gears.Server.Tests;

/// <summary>
/// Automation A5's exit, in a real Worker: 100,000 rows are extracted, mapped, put through a Gate
/// and saved. The Map has a mistake (its labels lack the account): a builder fixes it and reruns
/// the Map, and the saved lines are updated, not made twice. The Gate holds 2% for a person: a
/// reviewer corrects them and approves them all. The run's history shows each person's part.
/// Real builds and processes; needs a package feed with Ternary.Gears.Core. Long (a Scale test,
/// run on its own); GEARS_EXIT_ROWS sets fewer rows to try it.
/// </summary>
[Trait("Category", "Scale")]
public class A5ExitTests(ITestOutputHelper output)
{
    private static int Rows => int.TryParse(Environment.GetEnvironmentVariable("GEARS_EXIT_ROWS"), out var rows) && rows > 0 ? rows : 100_000;

    /// <summary>Every 50th row is flagged for the Gate: 2%.</summary>
    private static string Csv()
    {
        var csv = new StringBuilder("Customer;Account;Balance;Flag\n");
        for (var i = 1; i <= Rows; i++)
            csv.Append($"Customer {i};A-{i};{i % 1000};{(i % 50 == 0 ? "Y" : "N")}\n");
        return csv.ToString();
    }

    private static object Pipeline(string label) => new
    {
        pipeline = new
        {
            name = "statements",
            nodes = new object[]
            {
                new { id = "read", type = "DataSource", settings = (object)new { source = "Customer List", models = new[] { "Customer" } } },
                new
                {
                    id = "map", type = "Map", settings = (object)new
                    {
                        from = "Customer", target = "StatementLine", trimToMaxLength = true,
                        mappings = new object[] { new { target = "Holder", sources = new[] { "Customer" } }, new { target = "Label", template = label } }
                    }
                },
                new { id = "gate", type = "Gate", settings = (object)new { condition = "{{ Flag == 'Y' }}", message = "{{ Holder }} is flagged." } },
                new { id = "save", type = "Import", settings = (object)new { model = "StatementLine" } }
            },
            connections = new[]
            {
                new { from = "read", output = "Customer", to = "map" }, new { from = "map", output = "Success", to = "gate" },
                new { from = "gate", output = "Success", to = "save" }
            }
        }
    };

    [Fact]
    public async Task A_hundred_thousand_rows_with_a_map_fixed_and_rerun_and_two_percent_corrected_at_a_gate()
    {
        Assert.SkipUnless(Directory.Exists(PackageFeed) && Directory.EnumerateFiles(PackageFeed, "Ternary.Gears.Core.*.nupkg").Any(),
            "No Ternary.Gears.Core in the package feed: run build/pack-local.ps1 (or set GEARS_PACKAGE_FEED).");
        var clock = Stopwatch.StartNew();
        void Say(string what) => output.WriteLine($"{clock.Elapsed:mm\\:ss} {what}");
        using var app = new GearsApp(Edition.Enterprise);
        var owner = await app.ActivateAsync();
        var id = (await Ok<JsonElement>(await owner.PostAsJsonAsync("/api/projects", new { name = "Statements", provider = "SqlLite" }, Json))).GetProperty("id").GetString()!;
        var fixer = await MemberAsync(app, owner, id, "fixer@example.com", "Builder");
        var reviewer = await MemberAsync(app, owner, id, "reviewer@example.com", "Builder");

        await Ok<JsonElement>(await owner.PutAsync($"/api/projects/{id}/environments/development/data-source-files/{Uri.EscapeDataString("Customer List")}?fileName=customers.csv",
            new ByteArrayContent(Encoding.UTF8.GetBytes(Csv()))));
        object[] Properties(bool columns) =>
        [
            new { name = "Customer", type = "String", maxLength = (int?)100, required = true, column = columns ? 0 : (int?)null },
            new { name = "Account", type = "String", maxLength = (int?)20, required = false, column = columns ? 1 : (int?)null },
            new { name = "Balance", type = "Decimal", maxLength = (int?)null, required = false, column = columns ? 2 : (int?)null },
            new { name = "Flag", type = "String", maxLength = (int?)1, required = false, column = columns ? 3 : (int?)null }
        ];
        await SaveModelAsync(owner, id, new
        {
            models = new object[]
            {
                new { name = "CustomerRecord", properties = Properties(false) },
                new { name = "Customer", source = "Customer List", projectModel = "CustomerRecord", properties = Properties(true) },
                new
                {
                    name = "StatementLine", properties = new object[]
                    {
                        new { name = "Holder", type = "String", maxLength = 20, required = true },
                        new { name = "Label", type = "String", maxLength = 100, required = true },
                        new { name = "Balance", type = "Decimal", required = false },
                        new { name = "Flag", type = "String", maxLength = 1, required = false },
                        new { name = "Reference", type = "String", maxLength = 20, required = false }
                    }
                }
            },
            dataSources = new[] { new { name = "Customer List", kind = "Csv", csv = new { separator = ";" }, fileName = "customers.csv" } }
        });
        // The mistake: the label lacks the account.
        Assert.Empty((await Ok<JsonElement>(await owner.PostAsJsonAsync($"/api/projects/{id}/pipelines", Pipeline("{Customer}"), Json))).GetProperty("issues").EnumerateArray());
        var env = $"/api/projects/{id}/environments/development";
        async Task StartWorkerAsync()
        {
            await RunSucceedsAsync(owner, id, await Ok<JsonElement>(await owner.PostAsync($"{env}/worker/start", null)));
            await WaitForAsync(async () =>
            {
                var worker = await Ok<JsonElement>(await owner.GetAsync($"{env}/worker"));
                return worker.GetProperty("status").GetString() == "Running" && worker.GetProperty("commit").GetString() == worker.GetProperty("environmentCommit").GetString();
            });
        }
        // A long wait: the run has 100,000 rows to take through four nodes.
        async Task<JsonElement> UntilQuietAsync(string runId, Func<JsonElement, bool> done)
        {
            for (var i = 0; i < 5400; i++)
            {
                var status = await Ok<JsonElement>(await owner.GetAsync($"{env}/runs/{runId}"));
                if (status.GetProperty("status").GetString() == "Completed" && done(status))
                    return status;
                await Task.Delay(1000);
            }
            Assert.Fail("The run didn't finish in 90 minutes.");
            return default;
        }
        static int Count(JsonElement status, string node, string state) => status.GetProperty("nodes").EnumerateArray()
            .Where(c => c.GetProperty("nodeId").GetString() == node && c.GetProperty("status").GetString() == state).Sum(c => c.GetProperty("count").GetInt32());
        async Task<JsonElement> QueryAsync(object query) => (await Ok<JsonElement>(await owner.PostAsJsonAsync($"/api/projects/{id}/query/run", query, Json))).GetProperty("result");
        async Task<int> LinesAsync(object? condition = null)
            => (await QueryAsync(new
            {
                source = "StatementLine", aggregates = new[] { new { function = "Count" } }, skip = 0, take = 1,
                filter = condition is null ? null : new { kind = "group", logic = "And", children = new[] { condition } }
            })).GetProperty("rows")[0][0].GetInt32();

        await StartWorkerAsync();
        Say("Worker running");
        var runId = (await Ok<JsonElement>(await owner.PostAsJsonAsync($"{env}/runs", new { pipeline = "statements" }, Json))).GetProperty("runId").GetString()!;
        var held = Rows / 50;
        var status = await UntilQuietAsync(runId, s => Count(s, "gate", "Review") == held);
        Say($"First pass: {Count(status, "save", "Done")} saved, {held} held");
        Assert.Equal((Rows, Rows - held, held), (Count(status, "map", "Done"), Count(status, "save", "Done"), Count(status, "gate", "Review")));
        Assert.Equal(Rows - held, await LinesAsync());
        var sample = await QueryAsync(new { source = "StatementLine", columns = new[] { "Label" }, sort = new[] { new { field = "Holder" } }, skip = 0, take = 1 });
        Assert.DoesNotContain(":", sample.GetProperty("rows")[0][0].GetString());

        // The fixer corrects the Map's label and reruns the Map on every row; the Worker is built with the fix.
        Assert.Empty((await Ok<JsonElement>(await fixer.PutAsJsonAsync($"/api/projects/{id}/pipelines/statements", Pipeline("{Account}: {Customer}"), Json)))
            .GetProperty("issues").EnumerateArray());
        await StartWorkerAsync();
        var rerunAt = clock.Elapsed;
        var rerun = await Ok<JsonElement>(await fixer.PostAsJsonAsync($"{env}/runs/{runId}/rerun", new { node = "map" }, Json));
        Assert.Equal(Rows, rerun.GetProperty("items").GetInt32());
        Say($"Rerun took {(clock.Elapsed - rerunAt).TotalSeconds:N0} s");
        Say($"Rerun: {rerun.GetProperty("items").GetInt32()} sent, {rerun.GetProperty("after").GetInt32()} after them replaced");
        status = await UntilQuietAsync(runId, s => Count(s, "gate", "Review") == held && Count(s, "map", "Queued") == 0 && Count(s, "map", "Running") == 0);
        Say($"Second pass: {Count(status, "save", "Done")} saved, {held} held");
        foreach (var failed in (await Ok<JsonElement>(await owner.GetAsync($"{env}/runs/{runId}/items?node=save&status=Failed&take=3"))).GetProperty("items").EnumerateArray())
            Say($"Failed: {failed.GetProperty("message").GetString()}");
        Say(string.Join(", ", status.GetProperty("nodes").EnumerateArray().Select(n => $"{n.GetProperty("nodeId").GetString()} {n.GetProperty("status").GetString()} {n.GetProperty("count").GetInt32()}")));
        Assert.Equal((Rows, Rows - held, held), (Count(status, "map", "Done"), Count(status, "save", "Done"), Count(status, "gate", "Review")));
        // Updated, not made twice; the labels now have the account.
        Assert.Equal(Rows - held, await LinesAsync());
        Assert.Equal(0, await LinesAsync(new { kind = "condition", field = "Label", @operator = "NotContains", value = ":" }));

        // The reviewer corrects the flagged lines' reference and approves every one held at the gate.
        var approved = await Ok<JsonElement>(await reviewer.PostAsJsonAsync($"{env}/runs/{runId}/held",
            new { decision = "approve", node = "gate", corrections = new { reference = "REVIEWED" }, reason = "Checked the flagged accounts." }, Json));
        Assert.Equal((held, 0), (approved.GetProperty("decided").GetInt32(), approved.GetProperty("skipped").GetInt32()));
        status = await UntilQuietAsync(runId, s => Count(s, "save", "Done") == Rows);
        Say($"Approved: {Count(status, "save", "Done")} saved");
        Assert.Equal(Rows, await LinesAsync());
        Assert.Equal(held, await LinesAsync(new { kind = "condition", field = "Reference", @operator = "Equals", value = "REVIEWED" }));
        Assert.Empty((await Ok<JsonElement>(await owner.GetAsync($"{env}/held?pipeline=statements"))).EnumerateArray());

        // Each person's part, in the run's history.
        var history = (await Ok<JsonElement>(await owner.GetAsync($"{env}/runs/{runId}/history"))).EnumerateArray()
            .Select(e => (Action: e.GetProperty("action").GetString(), e.GetProperty("by").GetString(), e.GetProperty("count").GetInt32(),
                Details: e.GetProperty("details").ValueKind == JsonValueKind.String ? e.GetProperty("details").GetString() : null)).ToList();
        foreach (var e in history)
            Say($"History: {e}");
        Assert.Equal(["Started", "Reran", "Approved"], history.Select(e => e.Action));
        Assert.Equal(Rows, history[1].Item3);
        Assert.NotEqual(history[0].Item2, history[1].Item2);
        Assert.NotEqual(history[1].Item2, history[2].Item2);
        Assert.Equal(held, history[2].Item3);
        Assert.Contains("REVIEWED", history[2].Details);

        await Ok<JsonElement>(await owner.PostAsync($"{env}/worker/stop", null));
    }
}
