using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Ternary.Gears.Licensing;
using static Ternary.Gears.Server.Tests.GearsApp;

namespace Ternary.Gears.Server.Tests;

/// <summary>
/// Automation A7, step 3a: workflows are saved as pipelines are (.gears/workflows), and the Gears
/// server runs them, with no Worker: from the Manual trigger, node by node, writing for real, and
/// keeping each run with its trace.
/// </summary>
public class WorkflowTests
{
    private const string Csv = "Customer;Account;Balance\nAda Lovelace;A-1;1.234,50\nAlan Turing;A-2;340\nGrace Hopper;A-3;lots\n";

    [Fact]
    public async Task The_server_runs_a_workflow_from_its_trigger_and_keeps_its_trace()
    {
        using var app = new GearsApp(Edition.Enterprise);
        var owner = await app.ActivateAsync();
        var id = (await Ok<JsonElement>(await owner.PostAsJsonAsync("/api/projects", new { name = "Ledger", provider = "SqlLite" }, Json))).GetProperty("id").GetString()!;
        await Ok<JsonElement>(await owner.PutAsync($"/api/projects/{id}/environments/development/data-source-files/{Uri.EscapeDataString("Customer List")}?fileName=customers.csv",
            new ByteArrayContent(Encoding.UTF8.GetBytes(Csv))));
        object[] Properties(bool columns) =>
        [
            new { name = "Customer", type = "String", maxLength = (int?)100, required = true, column = columns ? 0 : (int?)null },
            new { name = "Account", type = "String", maxLength = (int?)20, required = false, column = columns ? 1 : (int?)null },
            new { name = "Balance", type = "Decimal", maxLength = (int?)null, required = false, column = columns ? 2 : (int?)null }
        ];
        await SaveModelAsync(owner, id, new
        {
            models = new object[]
            {
                new { name = "CustomerRecord", properties = Properties(false) },
                new { name = "Customer", source = "Customer List", projectModel = "CustomerRecord", properties = Properties(true) },
                new
                {
                    name = "StatementLine", shape = true, properties = new object[]
                    {
                        new { name = "Holder", type = "String", maxLength = (int?)10, required = true },
                        new { name = "Label", type = "String", maxLength = (int?)100, required = true },
                        new { name = "Balance", type = "Decimal", maxLength = (int?)null, required = false }
                    }
                }
            },
            dataSources = new[] { new { name = "Customer List", kind = "Csv", csv = new { separator = ";" }, fileName = "customers.csv" } }
        });
        await Ok<JsonElement>(await owner.PutAsJsonAsync($"/api/projects/{id}/converters", new
        {
            converters = new[] { new { name = "German money", output = "Decimal", culture = "de-DE", trim = true } }
        }, Json));
        var document = JsonNode.Parse((await Ok<JsonElement>(await owner.GetAsync($"/api/projects/{id}/model"))).GetProperty("document").GetRawText())!;
        document["models"]!.AsArray().Single(m => (string?)m!["name"] == "Customer")!["properties"]!.AsArray().Single(p => (string?)p!["name"] == "Balance")!["conversions"] =
            new JsonArray(new JsonObject { ["converter"] = "German money", ["source"] = "Customer List" });
        await SaveModelAsync(owner, id, JsonDocument.Parse(document.ToJsonString()).RootElement);

        var workflow = new
        {
            name = "import-customers",
            nodes = new object[]
            {
                new { id = "start", type = "ManualTrigger" },
                new { id = "read", type = "DataSource", settings = (object)new { source = "Customer List", models = new[] { "Customer" } } },
                new
                {
                    id = "map", type = "Map", settings = (object)new
                    {
                        from = "Customer", target = "StatementLine", trimToMaxLength = true,
                        mappings = new object[] { new { target = "Holder", sources = new[] { "Customer" } }, new { target = "Label", template = "{Account}: {Customer}" } }
                    }
                },
                new { id = "validate", type = "Validate" }
            },
            connections = new[]
            {
                new { from = "start", output = "Success", to = "read" }, new { from = "read", output = "Customer", to = "map" },
                new { from = "map", output = "Success", to = "validate" }
            }
        };

        // Saved as a pipeline is, in its own folder.
        await Ok<JsonElement>(await owner.PostAsJsonAsync($"/api/projects/{id}/workflows", new { workflow }, Json));
        var listed = await Ok<JsonElement>(await owner.GetAsync($"/api/projects/{id}/workflows"));
        Assert.Equal(["import-customers"], listed.GetProperty("pipelines").EnumerateArray().Select(w => w.GetProperty("name").GetString()));
        Assert.Empty((await Ok<JsonElement>(await owner.GetAsync($"/api/projects/{id}/pipelines"))).GetProperty("pipelines").EnumerateArray());

        // Run by hand: it writes for real, and the trace has each step.
        var run = await Ok<JsonElement>(await owner.PostAsJsonAsync($"/api/projects/{id}/workflows/run", new { workflow }, Json));
        Assert.Equal(("Completed", "Manual"), (run.GetProperty("status").GetString(), run.GetProperty("trigger").GetString()));
        var trace = run.GetProperty("trace").EnumerateArray().ToList();
        Assert.Equal(["start", "read", "map", "validate"], trace.Select(t => t.GetProperty("node").GetString()));
        // The read sends three rows out of Customer, and the trigger's item on by Success (unconnected here), as a run does.
        Assert.Equal((1, 4, 3, 3), (trace[0].GetProperty("inputTotal").GetInt32(), trace[1].GetProperty("total").GetInt32(),
            trace[2].GetProperty("inputTotal").GetInt32(), trace[3].GetProperty("inputTotal").GetInt32()));
        Assert.Equal(["Review", "Success", "Success"], trace[3].GetProperty("outcomes").EnumerateArray().Select(o => o.GetProperty("outcome").GetString()).Order());
        var stored = await Ok<JsonElement>(await owner.PostAsJsonAsync($"/api/projects/{id}/query/run",
            new { source = "CustomerRecord", columns = new[] { "Customer" }, sort = new[] { new { field = "Customer" } }, skip = 0, take = 10 }, Json));
        Assert.Equal(["Ada Lovelace", "Alan Turing"], stored.GetProperty("result").GetProperty("rows").EnumerateArray().Select(r => r[0].GetString()));

        // Kept: listed without the trace, read with it.
        var runs = await Ok<JsonElement>(await owner.GetAsync($"/api/projects/{id}/workflows/runs?workflow=import-customers"));
        var kept = Assert.Single(runs.EnumerateArray());
        Assert.Equal(JsonValueKind.Null, kept.GetProperty("trace").ValueKind);
        // Times are UTC, and say so: the Studio shows them in the reader's time zone.
        Assert.EndsWith("Z", kept.GetProperty("started").GetString());
        var again = await Ok<JsonElement>(await owner.GetAsync($"/api/projects/{id}/workflows/runs/{kept.GetProperty("id").GetString()}"));
        Assert.Equal(4, again.GetProperty("trace").GetArrayLength());

        // A rule over the values it's started with.
        var checks = new
        {
            name = "checks",
            nodes = new object[]
            {
                new { id = "start", type = "ManualTrigger" },
                new { id = "positive", type = "Rule", settings = (object)new { condition = "{{ Amount > 0 }}", otherwise = "fail" } }
            },
            connections = new[] { new { from = "start", output = "Success", to = "positive" } }
        };
        var failed = await Ok<JsonElement>(await owner.PostAsJsonAsync($"/api/projects/{id}/workflows/run", new { workflow = checks, values = new JsonObject { ["Amount"] = -5 } }, Json));
        var outcome = Assert.Single(failed.GetProperty("trace")[1].GetProperty("outcomes").EnumerateArray());
        Assert.Equal(("Failure", "Failure"), (outcome.GetProperty("outcome").GetString(), outcome.GetProperty("output").GetString()));
        Assert.Equal("Completed", failed.GetProperty("status").GetString());

        // A loop, or a developer's own node type, doesn't run here.
        var loop = new
        {
            name = "loop",
            nodes = new object[] { new { id = "start", type = "ManualTrigger" }, new { id = "a", type = "Rule", settings = (object)new { condition = "{{ true }}" } }, new { id = "b", type = "Rule", settings = (object)new { condition = "{{ true }}" } } },
            connections = new[] { new { from = "start", output = "Success", to = "a" }, new { from = "a", output = "Success", to = "b" }, new { from = "b", output = "Success", to = "a" } }
        };
        await Problem(await owner.PostAsJsonAsync($"/api/projects/{id}/workflows/run", new { workflow = loop }, Json), 400, "validation");
        var mine = new { name = "mine", nodes = new object[] { new { id = "start", type = "CheckDefinitions" } }, connections = Array.Empty<object>() };
        await Problem(await owner.PostAsJsonAsync($"/api/projects/{id}/workflows/run", new { workflow = mine }, Json), 400, "validation");
    }
}
