using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Ternary.Gears.Licensing;
using static Ternary.Gears.Server.Tests.GearsApp;

namespace Ternary.Gears.Server.Tests;

/// <summary>
/// Automation A4's exit, in a real Worker: a CSV file is extracted by the Data Source node into a
/// source model, its values converted (German money), mapped to a target model, validated and
/// checked by a rule, with the failures held for correction; a Code node adds a value, and the
/// rest is imported. Real builds and processes; needs a package feed with Ternary.Gears.Core
/// (build/pack-local.ps1, or GEARS_PACKAGE_FEED). A few minutes.
/// </summary>
[Trait("Category", "Integration")]
public class A4ExitTests
{
    // Grace's balance doesn't read (Validate holds her); Joan's is negative (the rule holds her).
    private const string Csv = "Customer;Account;Balance\nAda Lovelace;A-1;1.234,50\nAlan Turing;A-2;340\nGrace Hopper;A-3;lots\nJoan Clarke;A-4;-5\n";

    [Fact]
    public async Task A_csv_is_extracted_converted_mapped_checked_and_the_rest_imported_with_a_code_nodes_value()
    {
        Assert.SkipUnless(Directory.Exists(PackageFeed) && Directory.EnumerateFiles(PackageFeed, "Ternary.Gears.Core.*.nupkg").Any(),
            "No Ternary.Gears.Core in the package feed: run build/pack-local.ps1 (or set GEARS_PACKAGE_FEED).");
        using var app = new GearsApp(Edition.Enterprise);
        var owner = await app.ActivateAsync();
        var id = (await Ok<JsonElement>(await owner.PostAsJsonAsync("/api/projects", new { name = "Statements", provider = "SqlLite" }, Json))).GetProperty("id").GetString()!;

        // The source: the file's model, added to the Project Database as CustomerRecord. The target: StatementLine.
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
                    name = "StatementLine", properties = new object[]
                    {
                        new { name = "Holder", type = "String", maxLength = 10, required = true },
                        new { name = "Label", type = "String", maxLength = 100, required = true },
                        new { name = "Balance", type = "Decimal", required = false },
                        new { name = "Reference", type = "String", maxLength = 20, required = false }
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
        document["models"]!.AsArray().Single(m => (string?)m!["name"] == "Customer")!["properties"]!.AsArray()
            .Single(p => (string?)p!["name"] == "Balance")!["conversions"] = new JsonArray(new JsonObject { ["converter"] = "German money", ["source"] = "Customer List" });
        await SaveModelAsync(owner, id, JsonDocument.Parse(document.ToJsonString()).RootElement);

        var saved = await Ok<JsonElement>(await owner.PostAsJsonAsync($"/api/projects/{id}/pipelines", new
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
                            mappings = new object[]
                            {
                                new { target = "Holder", sources = new[] { "Customer" } },
                                new { target = "Label", template = "{Account}: {Customer}" }
                            }
                        }
                    },
                    new { id = "validate", type = "Validate" },
                    new { id = "rule", type = "Rule", settings = (object)new { condition = "{{ Balance >= 0 }}", field = "Balance", message = "{{ Holder }}'s balance is negative." } },
                    new
                    {
                        id = "stamp", type = "Code", settings = (object)new
                        {
                            code = """
                                (NodeContext context) =>
                                {
                                    context.State.Set(nameof(Models.StatementLine.Reference), "SL-" + context.State.Get<string>("Label")?.Split(':')[0]);
                                    return Success();
                                }
                                """
                        }
                    },
                    new { id = "save", type = "Import", settings = (object)new { model = "StatementLine" } }
                },
                connections = new[]
                {
                    new { from = "read", output = "Customer", to = "map" }, new { from = "map", output = "Success", to = "validate" },
                    new { from = "validate", output = "Success", to = "rule" }, new { from = "rule", output = "Success", to = "stamp" },
                    new { from = "stamp", output = "Success", to = "save" }
                }
            }
        }, Json));
        Assert.Empty(saved.GetProperty("issues").EnumerateArray());

        await RunSucceedsAsync(owner, id, await Ok<JsonElement>(await owner.PostAsync($"/api/projects/{id}/environments/development/worker/start", null)));
        await WaitForAsync(async () =>
        {
            var worker = await Ok<JsonElement>(await owner.GetAsync($"/api/projects/{id}/environments/development/worker"));
            return worker.GetProperty("status").GetString() == "Running" && worker.GetProperty("commit").GetString() == worker.GetProperty("environmentCommit").GetString();
        });
        var runId = (await Ok<JsonElement>(await owner.PostAsJsonAsync($"/api/projects/{id}/environments/development/runs", new { pipeline = "statements" }, Json)))
            .GetProperty("runId").GetString();
        JsonElement status = default;
        await WaitForAsync(async () =>
        {
            status = await Ok<JsonElement>(await owner.GetAsync($"/api/projects/{id}/environments/development/runs/{runId}"));
            return status.GetProperty("status").GetString() == "Completed";
        });
        int Count(string node, string state) => status.GetProperty("nodes").EnumerateArray()
            .Where(c => c.GetProperty("nodeId").GetString() == node && c.GetProperty("status").GetString() == state).Sum(c => c.GetProperty("count").GetInt32());
        // Grace is held at Validate, Joan at the rule; Ada and Alan are stamped and saved.
        Assert.Equal((1, 1, 2, 2), (Count("validate", "Review"), Count("rule", "Review"), Count("stamp", "Done"), Count("save", "Done")));

        var rows = await Ok<JsonElement>(await owner.PostAsJsonAsync($"/api/projects/{id}/query/run",
            new { source = "StatementLine", columns = new[] { "Holder", "Balance", "Reference" }, sort = new[] { new { field = "Holder" } }, skip = 0, take = 10 }, Json));
        var lines = rows.GetProperty("result").GetProperty("rows").EnumerateArray().Select(r => (r[0].GetString(),
            r[1].ValueKind == JsonValueKind.String ? decimal.Parse(r[1].GetString()!, System.Globalization.CultureInfo.InvariantCulture) : r[1].GetDecimal(),
            r[2].GetString())).ToList();
        // Holders trimmed to 10 characters by Map, balances converted from German money, references from the Code node.
        Assert.Equal([("Ada Lovela", 1234.5m, "SL-A-1"), ("Alan Turin", 340m, "SL-A-2")], lines);

        await Ok<JsonElement>(await owner.PostAsync($"/api/projects/{id}/environments/development/worker/stop", null));
    }
}
