using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Ternary.Gears.Licensing;
using static Ternary.Gears.Server.Tests.GearsApp;

namespace Ternary.Gears.Server.Tests;

/// <summary>
/// Automation A4, step 2a, in a real Worker: the standard nodes are in the palette, and the Data
/// Source node reads a CSV External Data Source's file from Development's File Storage, with its
/// model's Converters, into the model's Project Database copy (Add to the Project Database), and
/// sends each row on from the model's output. Real builds and processes; needs a package feed with
/// this Ternary.Gears.Core (build/pack-local.ps1, or GEARS_PACKAGE_FEED). A few minutes.
/// </summary>
[Trait("Category", "Integration")]
public class ExtractTests
{
    private const string Csv = "Customer;Account;Balance\nAda Lovelace;A-1;1.234,50\nAlan Turing;A-2;340\nGrace Hopper;A-3;lots\n";

    [Fact]
    public async Task The_data_source_node_stores_a_csv_files_rows_in_its_models_project_copy()
    {
        Assert.SkipUnless(Directory.Exists(PackageFeed) && Directory.EnumerateFiles(PackageFeed, "Ternary.Gears.Core.*.nupkg").Any(),
            "No Ternary.Gears.Core in the package feed: run build/pack-local.ps1 (or set GEARS_PACKAGE_FEED).");
        using var app = new GearsApp(Edition.Enterprise);
        var owner = await app.ActivateAsync();
        var id = (await Ok<JsonElement>(await owner.PostAsJsonAsync("/api/projects", new { name = "Ledger", provider = "SqlLite" }, Json))).GetProperty("id").GetString()!;

        // The data source, its model added to the Project Database as CustomerRecord, and its file in Development.
        await Ok<JsonElement>(await owner.PutAsync($"/api/projects/{id}/environments/development/data-source-files/{Uri.EscapeDataString("Customer List")}?fileName=customers.csv",
            new ByteArrayContent(Encoding.UTF8.GetBytes(Csv))));
        object[] Properties(bool columns) =>
        [
            columns ? new { name = "Customer", type = "String", maxLength = 100, required = true, column = 0 } : new { name = "Customer", type = "String", maxLength = 100, required = true, column = (int?)null },
            columns ? new { name = "Account", type = "String", maxLength = 20, required = false, column = 1 } : new { name = "Account", type = "String", maxLength = 20, required = false, column = (int?)null },
            new { name = "Balance", type = "Decimal", maxLength = (int?)null, required = false, column = columns ? 2 : (int?)null }
        ];
        await SaveModelAsync(owner, id, new
        {
            models = new object[]
            {
                new { name = "CustomerRecord", properties = Properties(false) },
                new { name = "Customer", source = "Customer List", projectModel = "CustomerRecord", properties = Properties(true) },
                // The target: a statement line as another system wants it.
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
        var document = System.Text.Json.Nodes.JsonNode.Parse((await Ok<JsonElement>(await owner.GetAsync($"/api/projects/{id}/model"))).GetProperty("document").GetRawText())!;
        var customer = document["models"]!.AsArray().Single(m => (string?)m!["name"] == "Customer")!;
        Assert.Equal("CustomerRecord", (string?)customer["projectModel"]);
        customer["properties"]!.AsArray().Single(p => (string?)p!["name"] == "Balance")!["conversions"] =
            new System.Text.Json.Nodes.JsonArray(new System.Text.Json.Nodes.JsonObject { ["converter"] = "German money", ["source"] = "Customer List" });
        await SaveModelAsync(owner, id, JsonDocument.Parse(document.ToJsonString()).RootElement);

        // The Worker: the standard nodes are in its palette.
        await Ok<JsonElement>(await owner.PostAsync($"/api/projects/{id}/worker", null));
        await Ok<JsonElement>(await owner.PostAsJsonAsync($"/api/projects/{id}/pipelines", new
        {
            pipeline = new
            {
                name = "customers",
                nodes = new[] { new { id = "read", type = "DataSource", settings = (object)new { source = "Customer List", models = new[] { "Customer" } } } },
                connections = Array.Empty<object>()
            }
        }, Json));
        await RunSucceedsAsync(owner, id, await Ok<JsonElement>(await owner.PostAsync($"/api/projects/{id}/nodes/refresh", null)));
        var catalog = await Ok<JsonElement>(await owner.GetAsync($"/api/projects/{id}/nodes"));
        var types = catalog.GetProperty("nodeTypes").EnumerateArray().ToDictionary(t => t.GetProperty("key").GetString()!);
        Assert.Equal(("Extract", "models"), (types["DataSource"].GetProperty("category").GetString(), types["DataSource"].GetProperty("outputsFrom").GetString()));
        Assert.Contains("ExternalApi", types.Keys);
        var models = types["DataSource"].GetProperty("settings").EnumerateArray().Single(s => s.GetProperty("name").GetString() == "models");
        Assert.Equal(("sourceModels", "source"), (models.GetProperty("picks").GetString(), models.GetProperty("of").GetString()));

        // A connection from the model's output is one the checks know.
        var saved = await Ok<JsonElement>(await owner.PutAsJsonAsync($"/api/projects/{id}/pipelines/customers", new
        {
            pipeline = new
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
                            mappings = new object[]
                            {
                                new { target = "Holder", sources = new[] { "Customer" } },
                                new { target = "Label", template = "{Account}: {Customer}" }
                            }
                        }
                    },
                    new { id = "validate", type = "Validate" },
                    new { id = "later", type = "ExternalApi" }
                },
                connections = new[]
                {
                    new { from = "read", output = "Customer", to = "map" }, new { from = "map", output = "Success", to = "validate" },
                    new { from = "validate", output = "Success", to = "later" }
                }
            }
        }, Json));
        Assert.Empty(saved.GetProperty("issues").EnumerateArray());

        // Run in Development.
        await RunSucceedsAsync(owner, id, await Ok<JsonElement>(await owner.PostAsync($"/api/projects/{id}/environments/development/worker/start", null)));
        await WaitForAsync(async () =>
        {
            var worker = await Ok<JsonElement>(await owner.GetAsync($"/api/projects/{id}/environments/development/worker"));
            return worker.GetProperty("status").GetString() == "Running" && worker.GetProperty("commit").GetString() == worker.GetProperty("environmentCommit").GetString();
        });
        var runId = (await Ok<JsonElement>(await owner.PostAsJsonAsync($"/api/projects/{id}/environments/development/runs", new { pipeline = "customers" }, Json))).GetProperty("runId").GetString();
        JsonElement status = default;
        await WaitForAsync(async () =>
        {
            status = await Ok<JsonElement>(await owner.GetAsync($"/api/projects/{id}/environments/development/runs/{runId}"));
            return status.GetProperty("status").GetString() == "Completed";
        });
        int Count(string node, string state) => status.GetProperty("nodes").EnumerateArray()
            .Where(c => c.GetProperty("nodeId").GetString() == node && c.GetProperty("status").GetString() == state).Sum(c => c.GetProperty("count").GetInt32());
        Assert.Equal(1, Count("read", "Done"));
        // Validate holds Grace, whose balance didn't read; Ada and Alan go on (and the API stub fails them).
        Assert.Equal((1, 2), (Count("validate", "Review"), Count("later", "Failed")));
        int Field(string node, string field, string state) => status.GetProperty("fields").EnumerateArray()
            .Where(f => f.GetProperty("nodeId").GetString() == node && f.GetProperty("field").GetString() == field && f.GetProperty("status").GetString() == state)
            .Sum(f => f.GetProperty("count").GetInt32());
        // Map trims the holders' names to StatementLine's 10 characters; labels map; Grace's balance won't read, so she's held at Validate.
        Assert.Equal((2, 2, 2, 1), (Field("later", "Holder", "Ok"), Field("later", "Label", "Ok"), Field("later", "Balance", "Ok"), Field("validate", "Balance", "NeedsReview")));

        // Two rows read, stored in CustomerRecord; Grace's balance didn't, so she isn't.
        var rows = await Ok<JsonElement>(await owner.PostAsJsonAsync($"/api/projects/{id}/query/run",
            new { source = "CustomerRecord", columns = new[] { "Customer", "Balance" }, sort = Array.Empty<object>(), skip = 0, take = 10 }, Json));
        var stored = rows.GetProperty("result").GetProperty("rows").EnumerateArray().Select(r => (r[0].GetString(), r[1].ValueKind == JsonValueKind.String ? decimal.Parse(r[1].GetString()!, System.Globalization.CultureInfo.InvariantCulture) : r[1].GetDecimal())).OrderBy(r => r.Item1).ToList();
        Assert.Equal([("Ada Lovelace", 1234.5m), ("Alan Turing", 340m)], stored);

        await Ok<JsonElement>(await owner.PostAsync($"/api/projects/{id}/environments/development/worker/stop", null));
    }
}
