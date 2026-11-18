using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Data.Sqlite;
using Ternary.Gears.Licensing;
using static Ternary.Gears.Server.Tests.GearsApp;

namespace Ternary.Gears.Server.Tests;

/// <summary>
/// Automation A4, step 2b, in a real Worker: the External Database node reads a Database Data
/// Source's table (a SQLite file of another application's, its connection string in the Vault),
/// filtered as the Query Builder filters, into the model's Project Database copy (Add to the
/// Project Database). The Worker registers the database itself (GearsWorkDatabases.cs). Real
/// builds and processes; needs a package feed with this Ternary.Gears.Runtime
/// (build/pack-local.ps1, or GEARS_PACKAGE_FEED). A few minutes.
/// </summary>
[Trait("Category", "Integration")]
public class ExternalDatabaseTests
{
    [Fact]
    public async Task The_external_database_node_reads_a_filtered_table_into_its_project_copy()
    {
        Assert.SkipUnless(Directory.Exists(PackageFeed) && Directory.EnumerateFiles(PackageFeed, "Ternary.Gears.Runtime.*.nupkg").Any(),
            "No Ternary.Gears.Runtime in the package feed: run build/pack-local.ps1 (or set GEARS_PACKAGE_FEED).");
        using var app = new GearsApp(Edition.Enterprise);
        var owner = await app.ActivateAsync();
        var id = (await Ok<JsonElement>(await owner.PostAsJsonAsync("/api/projects", new { name = "Crm Mill", provider = "SqlLite" }, Json))).GetProperty("id").GetString()!;
        await SaveModelAsync(owner, id, new { models = new[] { new { name = "Note", properties = new[] { new { name = "Text", type = "String", maxLength = 100 } } } } });

        // The other application's database, and its connection string in Development's Vault.
        var crm = Path.Combine(app.DataPath, "crm.db");
        var connection = $"Data Source={crm}";
        using (var create = new SqliteConnection(connection))
        {
            create.Open();
            using var command = create.CreateCommand();
            command.CommandText = "CREATE TABLE crm_accounts (account_id INTEGER PRIMARY KEY, full_name TEXT NOT NULL, region VARCHAR(10) NOT NULL); "
                + string.Concat(Enumerable.Range(1, 30).Select(i => $"INSERT INTO crm_accounts VALUES ({i}, 'Account {i:00}', '{(i % 3 == 0 ? "west" : "east")}'); "));
            command.ExecuteNonQuery();
        }
        SqliteConnection.ClearAllPools();
        await Ok<JsonElement>(await owner.PutAsJsonAsync($"/api/projects/{id}/environments/development/vault/CrmDatabase.ConnectionString",
            new { description = "The CRM", value = connection }, Json));
        var parsed = await Ok<JsonElement>(await owner.PostAsJsonAsync($"/api/projects/{id}/environments/development/data-sources/schema/models", new
        {
            provider = "SqlLite", secret = "CrmDatabase.ConnectionString", tables = new[] { new { name = "crm_accounts" } }, taken = new[] { "Note" }
        }, Json));
        var account = JsonNode.Parse(parsed.GetProperty("models")[0].GetRawText())!;
        Assert.Equal("CrmAccount", (string?)account["name"]);
        account["source"] = "CRM Database";
        account["projectModel"] = "CrmAccountRecord";
        // Its Project Database copy: the same values, with its own table.
        var copy = new JsonObject
        {
            ["name"] = "CrmAccountRecord",
            ["properties"] = new JsonArray(
                new JsonObject { ["name"] = "AccountId", ["type"] = "Long", ["nullable"] = true },
                new JsonObject { ["name"] = "FullName", ["type"] = "String", ["maxLength"] = 200, ["nullable"] = true },
                new JsonObject { ["name"] = "Region", ["type"] = "String", ["maxLength"] = 10, ["nullable"] = true })
        };
        var document = JsonNode.Parse((await Ok<JsonElement>(await owner.GetAsync($"/api/projects/{id}/model"))).GetProperty("document").GetRawText())!;
        document["models"]!.AsArray().Add(account);
        document["models"]!.AsArray().Add(copy);
        document["dataSources"] = new JsonArray(new JsonObject
        {
            ["name"] = "CRM Database", ["kind"] = "Database",
            ["database"] = new JsonObject { ["provider"] = "SqlLite", ["readOnly"] = true, ["secret"] = "CrmDatabase.ConnectionString" }
        });
        await SaveModelAsync(owner, id, JsonDocument.Parse(document.ToJsonString()).RootElement);

        // The Worker, which registers the database itself; a pipeline reading the west accounts.
        await Ok<JsonElement>(await owner.PostAsync($"/api/projects/{id}/worker", null));
        var root = Directory.EnumerateDirectories(Path.Combine(app.DataPath, "repos")).Single(d => !d.Contains(".deleted"));
        Assert.Contains("services.UseSqlLiteDataSource(typeof(ICRMDatabase), crmDatabase);",
            await File.ReadAllTextAsync(Path.Combine(root, "src", "CrmMill.Worker", "GearsWorkDatabases.cs")));
        var saved = await Ok<JsonElement>(await owner.PostAsJsonAsync($"/api/projects/{id}/pipelines", new
        {
            pipeline = new
            {
                name = "accounts",
                nodes = new object[]
                {
                    new
                    {
                        id = "read", type = "ExternalDatabase", settings = (object)new
                        {
                            source = "CRM Database", models = new[] { "CrmAccount" },
                            filters = new Dictionary<string, object>
                            {
                                ["CrmAccount"] = new { kind = "group", logic = "And", children = new[] { new { kind = "condition", field = "Region", @operator = "Equals", value = "west" } } }
                            }
                        }
                    },
                    new { id = "later", type = "ExternalApi", settings = (object)new { } }
                },
                connections = new[] { new { from = "read", output = "CrmAccount", to = "later" } }
            }
        }, Json));
        await RunSucceedsAsync(owner, id, await Ok<JsonElement>(await owner.PostAsync($"/api/projects/{id}/nodes/refresh", null)));
        var catalog = await Ok<JsonElement>(await owner.GetAsync($"/api/projects/{id}/nodes"));
        Assert.Contains(catalog.GetProperty("nodeTypes").EnumerateArray(), t => t.GetProperty("key").GetString() == "ExternalDatabase");
        Assert.Empty((await Ok<JsonElement>(await owner.PostAsJsonAsync($"/api/projects/{id}/pipelines/check", new
        {
            pipeline = JsonNode.Parse((await Ok<JsonElement>(await owner.GetAsync($"/api/projects/{id}/pipelines/accounts"))).GetProperty("pipeline").GetRawText())
        }, Json))).EnumerateArray());

        await RunSucceedsAsync(owner, id, await Ok<JsonElement>(await owner.PostAsync($"/api/projects/{id}/environments/development/worker/start", null)));
        await WaitForAsync(async () =>
        {
            var worker = await Ok<JsonElement>(await owner.GetAsync($"/api/projects/{id}/environments/development/worker"));
            return worker.GetProperty("status").GetString() == "Running" && worker.GetProperty("commit").GetString() == worker.GetProperty("environmentCommit").GetString();
        });
        var runId = (await Ok<JsonElement>(await owner.PostAsJsonAsync($"/api/projects/{id}/environments/development/runs", new { pipeline = "accounts" }, Json))).GetProperty("runId").GetString();
        JsonElement status = default;
        await WaitForAsync(async () =>
        {
            status = await Ok<JsonElement>(await owner.GetAsync($"/api/projects/{id}/environments/development/runs/{runId}"));
            return status.GetProperty("status").GetString() == "Completed";
        });
        int Count(string node, string state) => status.GetProperty("nodes").EnumerateArray()
            .Where(c => c.GetProperty("nodeId").GetString() == node && c.GetProperty("status").GetString() == state).Sum(c => c.GetProperty("count").GetInt32());
        Assert.Equal((1, 10), (Count("read", "Done"), Count("later", "Failed"))); // the ten west accounts reached the next node

        var rows = await Ok<JsonElement>(await owner.PostAsJsonAsync($"/api/projects/{id}/query/run",
            new { source = "CrmAccountRecord", columns = new[] { "FullName", "Region" }, sort = new[] { new { field = "FullName" } }, skip = 0, take = 50 }, Json));
        var stored = rows.GetProperty("result").GetProperty("rows").EnumerateArray().Select(r => (r[0].GetString(), r[1].GetString())).ToList();
        Assert.Equal(10, stored.Count);
        Assert.All(stored, r => Assert.Equal("west", r.Item2));
        Assert.Equal("Account 03", stored[0].Item1);

        await Ok<JsonElement>(await owner.PostAsync($"/api/projects/{id}/environments/development/worker/stop", null));
    }
}
