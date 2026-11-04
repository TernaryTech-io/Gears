using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Data.Sqlite;
using Ternary.Gears.Licensing;
using static Ternary.Gears.Server.Tests.GearsApp;

namespace Ternary.Gears.Server.Tests;

/// <summary>
/// Datasets end to end on SQLite: a select-one and a multi-select dataset saved with their values
/// (data and display values) build, migrate (the join table included) and write the values to
/// Development; a later save's renames, removals and new order are applied (a value records use is
/// retired, and one added in the app stays); a sort reorders the values and indexes its field in
/// its direction; a retired value goes once nothing uses it; promoting copies the values of
/// datasets with Promote values; and the app reads and sets a multi-select's values through the
/// relation's route. Real builds; needs the local package feed. A few minutes.
/// </summary>
[Trait("Category", "Integration")]
public class DatasetTests
{
    [Fact]
    public async Task Datasets_and_their_values_save_change_and_promote()
    {
        Assert.SkipUnless(Directory.Exists(Path.Combine(GearsRoot, "artifacts", "packages")), "Run build/pack-local.ps1 first.");
        using var app = new GearsApp(Edition.Enterprise);
        var owner = await app.ActivateAsync();
        var id = (await Ok<JsonElement>(await owner.PostAsJsonAsync("/api/projects", new { name = "Shop", provider = "SqlLite" }, Json))).GetProperty("id").GetString()!;
        await AddEnvironmentsAsync(owner, id, "Testing");

        await SaveModelAsync(owner, id, new
        {
            models = new object[]
            {
                new
                {
                    name = "Product",
                    properties = new[] { new { name = "Name", type = "String", nullable = false, required = true, maxLength = 100 } },
                    relations = new object[]
                    {
                        new { name = "Priority", kind = "HasOne", target = "Priority" },
                        new { name = "Tags", kind = "HasMany", target = "Tag" }
                    }
                }
            },
            datasets = new object[]
            {
                new { name = "Priority", valueType = "String", multiple = false, allowNew = false, promoteValues = true,
                    values = new[] { new { value = "Low", display = "" }, new { value = "Medium", display = "" }, new { value = "High", display = "Top" } } },
                new { name = "Tag", valueType = "String", multiple = true, allowNew = true, promoteValues = false,
                    values = new[] { new { value = "Sale" } } }
            }
        });

        var model = await Ok<JsonElement>(await owner.GetAsync($"/api/projects/{id}/model"));
        Assert.Equal(["Product"], model.GetProperty("document").GetProperty("models").EnumerateArray().Select(m => m.GetProperty("name").GetString()));
        var development = await DatabaseFileAsync(owner, id, "development");
        Assert.Contains(await Tables(development), t => t.Contains("Product") && t.Contains("Tag") && t != "Tag");
        // The values are written with the save: no app needs to run.
        Assert.Equal(["1 Low Low", "2 Medium Medium", "3 High Top"], await Values(development, "Priority"));
        Assert.Equal(["1 Sale Sale"], await Values(development, "Tag"));

        // In the app: a product uses Low; tags are set through the relation's route; a tag is added there.
        await RunSucceedsAsync(owner, id, await Ok<JsonElement>(await owner.PostAsync($"/api/projects/{id}/environments/development/app/start", null)));
        var runtime = await Ok<JsonElement>(await owner.GetAsync($"/api/projects/{id}/environments/development/runtime"));
        JsonElement Model(string name) => runtime.GetProperty("models").EnumerateArray().Single(m => m.GetProperty("name").GetString() == name);
        Assert.Equal(("DisplayValue", true, true), (Model("Tag").GetProperty("display").GetString(),
            Model("Tag").GetProperty("dataset").GetProperty("multiple").GetBoolean(), Model("Tag").GetProperty("dataset").GetProperty("allowNew").GetBoolean()));
        string Route(string name) => $"/apps/{id}/development/{Model(name).GetProperty("route").GetString()}";
        string Key(JsonElement record) => record.GetProperty("id").GetString()!;
        var priorities = await Ok<JsonElement>(await owner.PostAsJsonAsync($"{Route("Priority")}/query", new { take = 10 }, Json));
        string PriorityKey(string value) => Key(priorities.GetProperty("items").EnumerateArray().Single(p => p.GetProperty("value").GetString() == value));
        var lamp = await Ok<JsonElement>(await owner.PostAsJsonAsync(Route("Product"), new { name = "Lamp", priorityId = PriorityKey("Low") }, Json));
        var clearance = await Ok<JsonElement>(await owner.PostAsJsonAsync(Route("Tag"), new { order = 9, value = "Clearance", displayValue = "Clearance" }, Json));
        var sale = (await Ok<JsonElement>(await owner.PostAsJsonAsync($"{Route("Tag")}/query", new { take = 10 }, Json))).GetProperty("items")
            .EnumerateArray().Single(t => t.GetProperty("value").GetString() == "Sale");
        var tags = await Ok<JsonElement>(await owner.PutAsJsonAsync($"{Route("Product")}/{Key(lamp)}/Tags", new[] { Key(sale), Key(clearance) }, Json));
        Assert.Equal(2, tags.GetArrayLength());
        tags = await Ok<JsonElement>(await owner.PutAsJsonAsync($"{Route("Product")}/{Key(lamp)}/Tags", new[] { Key(clearance) }, Json));
        Assert.Equal(["Clearance"], tags.EnumerateArray().Select(t => t.GetProperty("value").GetString()));
        Assert.Equal(["Clearance"], (await Ok<JsonElement>(await owner.GetAsync($"{Route("Product")}/{Key(lamp)}/Tags"))).EnumerateArray().Select(t => t.GetProperty("value").GetString()));
        var many = await Ok<JsonElement>(await owner.PostAsJsonAsync($"{Route("Product")}/related/Tags", new[] { Key(lamp) }, Json));
        Assert.Equal(1, many.GetProperty(Key(lamp)).GetArrayLength());

        // A second save: Medium renamed Normal, Low removed (Lamp uses it, so it's retired), High first (shown "Highest"), Urgent added.
        var document = await DocumentAsync(owner, id);
        var priority = Dataset(document, "Priority");
        Assert.Equal(["Low", "Medium", "High"], priority["values"]!.AsArray().Select(v => v!["originalValue"]!.GetValue<string>()));
        Assert.Equal("Top", priority["values"]![2]!["display"]!.GetValue<string>());
        priority["values"] = new JsonArray(
            new JsonObject { ["value"] = "High", ["display"] = "Highest", ["originalValue"] = "High" },
            new JsonObject { ["value"] = "Normal", ["display"] = null, ["originalValue"] = "Medium" },
            new JsonObject { ["value"] = "Urgent", ["display"] = null, ["originalValue"] = null });
        var run = await SaveAsync(owner, id, document);
        Assert.Contains("Retired Low: records still use it", run.GetProperty("log").GetString());
        // Low keeps its old place, retired; the app no longer offers it.
        Assert.Equal(["1 High Highest", "1 Low Low (retired)", "2 Normal Normal", "3 Urgent Urgent"], await Values(development, "Priority"));
        Assert.Contains("9 Clearance Clearance", await Values(development, "Tag"));

        // A sort: by display value, descending. The values are reordered and the index follows.
        document = await DocumentAsync(owner, id);
        Dataset(document, "Priority")["sort"] = "DisplayDescending";
        await SaveAsync(owner, id, document);
        Assert.Equal(["1 Low Low (retired)", "1 Urgent Urgent", "2 Normal Normal", "3 High Highest"], await Values(development, "Priority"));
        Assert.Contains(await Rows(development, "SELECT sql FROM sqlite_master WHERE type = 'index' AND tbl_name = 'Priority' AND sql IS NOT NULL"),
            index => index.Contains("\"DisplayValue\" DESC"));

        // Once Lamp moves to Urgent, a save deletes the retired Low.
        await RunSucceedsAsync(owner, id, await Ok<JsonElement>(await owner.PostAsync($"/api/projects/{id}/environments/development/app/start", null)));
        var urgent = Key((await Ok<JsonElement>(await owner.PostAsJsonAsync($"{Route("Priority")}/query", new { take = 10 }, Json))).GetProperty("items")
            .EnumerateArray().Single(p => p.GetProperty("value").GetString() == "Urgent"));
        var current = await Ok<JsonElement>(await owner.GetAsync($"{Route("Product")}/{Key(lamp)}"));
        var moved = JsonNode.Parse(current.GetRawText())!.AsObject();
        moved["priorityId"] = urgent;
        moved.Remove("priority");
        moved.Remove("tags");
        await Ok<JsonElement>(await owner.PutAsJsonAsync($"{Route("Product")}/{Key(lamp)}", moved, Json));
        document = await DocumentAsync(owner, id);
        Dataset(document, "Priority")["values"]!.AsArray().Add(new JsonObject { ["value"] = "Someday", ["display"] = null, ["originalValue"] = null });
        run = await SaveAsync(owner, id, document);
        Assert.Contains("1 retired value deleted", run.GetProperty("log").GetString());
        Assert.DoesNotContain(await Values(development, "Priority"), v => v.Contains("Low"));

        // Promoting copies Priority's values (Promote values on), not Tag's.
        var head = (await Ok<JsonElement>(await owner.GetAsync($"/api/projects/{id}/environments/development"))).GetProperty("appliedCommit").GetString();
        // The save restarts the running app; promoting waits for that run.
        await WaitForAsync(async () =>
        {
            var info = await Ok<JsonElement>(await owner.GetAsync($"/api/projects/{id}/environments/development/app"));
            return info.GetProperty("commit").GetString() == head && info.GetProperty("status").GetString() == "Running";
        });
        await RunSucceedsAsync(owner, id, await Ok<JsonElement>(await owner.PostAsync($"/api/projects/{id}/environments/testing/promotion/preview", null)));
        await RunSucceedsAsync(owner, id, await Ok<JsonElement>(await owner.PostAsJsonAsync($"/api/projects/{id}/environments/testing/promotion", new { commit = head, confirmed = true }, Json)));
        var testing = await DatabaseFileAsync(owner, id, "testing");
        Assert.Equal(["1 Urgent Urgent", "2 Someday Someday", "3 Normal Normal", "4 High Highest"], await Values(testing, "Priority"));
        Assert.Empty(await Values(testing, "Tag"));
    }

    private static async Task<JsonObject> DocumentAsync(HttpClient client, string id)
        => JsonNode.Parse((await Ok<JsonElement>(await client.GetAsync($"/api/projects/{id}/model"))).GetProperty("document").GetRawText())!.AsObject();

    private static JsonNode Dataset(JsonObject document, string name)
        => document["datasets"]!.AsArray().Single(d => d!["name"]!.GetValue<string>() == name)!;

    /// <summary>Saves the document (confirmed) and waits for the run; then for the running app to restart on it.</summary>
    private static async Task<JsonElement> SaveAsync(HttpClient client, string id, JsonObject document)
    {
        var run = await RunSucceedsAsync(client, id, await Ok<JsonElement>(await client.PutAsJsonAsync($"/api/projects/{id}/model", new { document, confirmed = true }, Json)));
        var head = (await Ok<JsonElement>(await client.GetAsync($"/api/projects/{id}/environments/development"))).GetProperty("appliedCommit").GetString();
        await WaitForAsync(async () =>
        {
            var info = await Ok<JsonElement>(await client.GetAsync($"/api/projects/{id}/environments/development/app"));
            return info.GetProperty("status").GetString() != "Running" && info.GetProperty("status").GetString() != "Starting" || info.GetProperty("commit").GetString() == head && info.GetProperty("status").GetString() == "Running";
        });
        return run;
    }

    private static async Task<string> DatabaseFileAsync(HttpClient client, string id, string environment)
    {
        var info = await Ok<JsonElement>(await client.GetAsync($"/api/projects/{id}/environments/{environment}"));
        return info.GetProperty("connectionString").GetString()!.Split(';')[0]["Data Source=".Length..];
    }

    private static async Task<List<string>> Tables(string file)
        => await Rows(file, "SELECT name FROM sqlite_master WHERE type = 'table'");

    /// <summary>A dataset's rows as "order value display", retired ones marked, by order (rows with the same order by value).</summary>
    private static async Task<List<string>> Values(string file, string table)
        => await Rows(file, $"SELECT \"Order\" || ' ' || \"Value\" || ' ' || \"DisplayValue\" || CASE WHEN \"Retired\" THEN ' (retired)' ELSE '' END FROM \"{table}\" ORDER BY \"Order\", \"Value\"");

    private static async Task<List<string>> Rows(string file, string sql)
    {
        await using var connection = new SqliteConnection($"Data Source={file};Mode=ReadOnly;Pooling=False");
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        List<string> rows = [];
        await using var reader = await command.ExecuteReaderAsync();
        while (await reader.ReadAsync())
            rows.Add(reader.GetString(0));
        return rows;
    }
}
