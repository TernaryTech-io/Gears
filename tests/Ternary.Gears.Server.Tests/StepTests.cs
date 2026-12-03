using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Ternary.Gears.Licensing;
using static Ternary.Gears.Server.Tests.GearsApp;

namespace Ternary.Gears.Server.Tests;

/// <summary>
/// Automation A7, step 2a: Execute step runs a standard node on the server, with no Worker, over
/// the input the Studio shows: the Data Source node reads Development's CSV with its Converters,
/// Map shapes what it read, and Validate holds the row that doesn't meet the shape's rules, each
/// step's output the next one's input. It's a dry run: nothing is stored.
/// </summary>
public class StepTests
{
    private const string Csv = "Customer;Account;Balance\nAda Lovelace;A-1;1.234,50\nAlan Turing;A-2;340\nGrace Hopper;A-3;lots\n";

    [Fact]
    public async Task Execute_step_runs_standard_nodes_on_the_server_as_a_dry_run()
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
                        new { name = "Holder", type = "String", maxLength = 10, required = true },
                        new { name = "Label", type = "String", maxLength = 100, required = true },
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

        // The pipeline as drawn (unsaved): no Worker, no build.
        var pipeline = new
        {
            name = "customers",
            nodes = new object[]
            {
                new { id = "read", type = "DataSource", settings = (object)new { source = "Customer List", models = new[] { "Customer" } } },
                new
                {
                    id = "map", type = "Map", settings = (object)new
                    {
                        from = "Customer", target = "StatementLine", trimToMaxLength = true,
                        mappings = new object[] { new { target = "Holder", sources = new[] { "Customer" } }, new { target = "Label", template = "{Account}: {Customer}" } }
                    }
                },
                new { id = "validate", type = "Validate" },
                new { id = "mine", type = "CheckDefinitions" }
            },
            connections = new[] { new { from = "read", output = "Customer", to = "map" }, new { from = "map", output = "Success", to = "validate" } }
        };
        async Task<JsonElement> Step(string node, IEnumerable<JsonElement>? inputs = null)
            => await Ok<JsonElement>(await owner.PostAsJsonAsync($"/api/projects/{id}/pipelines/step", new { pipeline, node, inputs }, Json));

        // The first step: the file's rows, out of the model's output, with Converters applied.
        var read = await Step("read");
        Assert.Equal("Success", Assert.Single(read.GetProperty("outcomes").EnumerateArray()).GetProperty("outcome").GetString());
        var rows = read.GetProperty("items").EnumerateArray().ToList();
        Assert.Equal(3, rows.Count);
        Assert.All(rows, r => Assert.Equal(("Customer", true), (r.GetProperty("output").GetString(), r.GetProperty("emitted").GetBoolean())));
        JsonElement Values(JsonElement item) => item.GetProperty("state").GetProperty("values");
        var ada = rows.Single(r => Values(r).GetProperty("Customer").GetString() == "Ada Lovelace");
        Assert.Equal(1234.5m, Values(ada).GetProperty("Balance").GetDecimal());
        // The states have no shape until Map gives them one.
        Assert.All(rows, r => Assert.Equal(JsonValueKind.Null, r.GetProperty("state").GetProperty("shape").ValueKind));
        // A dry run: what would have been stored is said, and nothing was.
        var write = Assert.Single(read.GetProperty("writes").EnumerateArray());
        Assert.Equal(("CustomerRecord", 2), (write.GetProperty("model").GetString(), write.GetProperty("inserted").GetInt32()));
        var stored = await Ok<JsonElement>(await owner.PostAsJsonAsync($"/api/projects/{id}/query/run",
            new { source = "CustomerRecord", columns = new[] { "Customer" }, sort = Array.Empty<object>(), skip = 0, take = 10 }, Json));
        Assert.Empty(stored.GetProperty("result").GetProperty("rows").EnumerateArray());

        // Map, over what the step before sent out: trimmed to the shape's lengths.
        var mapped = await Step("map", rows.Select(r => r.GetProperty("state")));
        var lines = mapped.GetProperty("items").EnumerateArray().ToList();
        Assert.Equal(3, lines.Count);
        var adaLine = lines.Single(l => Values(l).GetProperty("Label").GetString() == "A-1: Ada Lovelace");
        Assert.Equal(("StatementLine", "Ada Lovela"), (adaLine.GetProperty("state").GetProperty("shape").GetString(), Values(adaLine).GetProperty("Holder").GetString()));

        // Validate holds Grace, whose balance didn't read; Ada and Alan go on.
        var validated = await Step("validate", lines.Select(l => l.GetProperty("state")));
        Assert.Equal(["Review", "Success", "Success"], validated.GetProperty("outcomes").EnumerateArray().Select(o => o.GetProperty("outcome").GetString()).Order());
        Assert.Equal(2, validated.GetProperty("total").GetInt32());

        // A developer's own node type runs only in the Worker.
        await Problem(await owner.PostAsJsonAsync($"/api/projects/{id}/pipelines/step", new { pipeline, node = "mine" }, Json), 400, "validation");
        await Problem(await owner.PostAsJsonAsync($"/api/projects/{id}/pipelines/step", new { pipeline, node = "nowhere" }, Json), 404, "not_found");
    }
}
