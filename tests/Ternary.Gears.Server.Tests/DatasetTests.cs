using System.Net.Http.Json;
using System.Text.Json;
using Ternary.Gears.Licensing;
using static Ternary.Gears.Server.Tests.GearsApp;

namespace Ternary.Gears.Server.Tests;

/// <summary>
/// Datasets end to end: a select-one and a multi-select dataset saved with the model build, add a
/// migration and create their tables (the one-sided many-to-many's join table included), and read
/// back as datasets, not models. Real builds; needs the local package feed. A few minutes.
/// </summary>
[Trait("Category", "Integration")]
public class DatasetTests
{
    [Fact]
    public async Task Datasets_save_build_and_migrate()
    {
        Assert.SkipUnless(Directory.Exists(Path.Combine(GearsRoot, "artifacts", "packages")), "Run build/pack-local.ps1 first.");
        using var app = new GearsApp(Edition.Enterprise);
        var owner = await app.ActivateAsync();
        var id = (await Ok<JsonElement>(await owner.PostAsJsonAsync("/api/projects", new { name = "Shop", provider = "SqlLite" }, Json))).GetProperty("id").GetString()!;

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
                new { name = "Priority", valueType = "String", multiple = false, allowNew = false, promoteValues = true },
                new { name = "Tag", valueType = "String", multiple = true, allowNew = true, promoteValues = false }
            }
        });

        var model = await Ok<JsonElement>(await owner.GetAsync($"/api/projects/{id}/model"));
        var document = model.GetProperty("document");
        Assert.Equal(["Product"], document.GetProperty("models").EnumerateArray().Select(m => m.GetProperty("name").GetString()));
        var datasets = document.GetProperty("datasets").EnumerateArray().ToList();
        Assert.Equal(["Priority", "Tag"], datasets.Select(d => d.GetProperty("name").GetString()));
        Assert.True(datasets[1].GetProperty("multiple").GetBoolean() && datasets[1].GetProperty("allowNew").GetBoolean());

        // The tables exist in the Development database: the datasets', and the join table.
        var development = await Ok<JsonElement>(await owner.GetAsync($"/api/projects/{id}/environments/development"));
        var file = development.GetProperty("connectionString").GetString()!.Split(';')[0]["Data Source=".Length..];
        await using var connection = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={file};Mode=ReadOnly");
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT name FROM sqlite_master WHERE type = 'table'";
        var tables = new List<string>();
        await using (var reader = await command.ExecuteReaderAsync())
            while (await reader.ReadAsync())
                tables.Add(reader.GetString(0));
        Assert.Contains("Priority", tables);
        Assert.Contains("Tag", tables);
        Assert.Contains(tables, t => t.Contains("Product") && t.Contains("Tag") && t != "Tag");

        // In the app: the runtime knows the datasets; values are records; a product picks one
        // priority (its key) and several tags (through the relation's own route).
        await RunSucceedsAsync(owner, id, await Ok<JsonElement>(await owner.PostAsync($"/api/projects/{id}/environments/development/app/start", null)));
        var runtime = await Ok<JsonElement>(await owner.GetAsync($"/api/projects/{id}/environments/development/runtime"));
        JsonElement Model(string name) => runtime.GetProperty("models").EnumerateArray().Single(m => m.GetProperty("name").GetString() == name);
        Assert.Equal(("Value", true, true), (Model("Tag").GetProperty("display").GetString(),
            Model("Tag").GetProperty("dataset").GetProperty("multiple").GetBoolean(), Model("Tag").GetProperty("dataset").GetProperty("allowNew").GetBoolean()));
        Assert.Equal(JsonValueKind.Null, Model("Product").GetProperty("dataset").ValueKind);
        string Route(string name) => $"/apps/{id}/development/{Model(name).GetProperty("route").GetString()}";

        var high = await Ok<JsonElement>(await owner.PostAsJsonAsync(Route("Priority"), new { order = 1, value = "High" }, Json));
        var sale = await Ok<JsonElement>(await owner.PostAsJsonAsync(Route("Tag"), new { order = 1, value = "Sale" }, Json));
        var fresh = await Ok<JsonElement>(await owner.PostAsJsonAsync(Route("Tag"), new { order = 2, value = "New" }, Json));
        string Key(JsonElement record) => record.GetProperty("id").GetString()!;
        var lamp = await Ok<JsonElement>(await owner.PostAsJsonAsync(Route("Product"), new { name = "Lamp", priorityId = Key(high) }, Json));

        var tags = await Ok<JsonElement>(await owner.PutAsJsonAsync($"{Route("Product")}/{Key(lamp)}/Tags", new[] { Key(sale), Key(fresh) }, Json));
        Assert.Equal(2, tags.GetArrayLength());
        tags = await Ok<JsonElement>(await owner.PutAsJsonAsync($"{Route("Product")}/{Key(lamp)}/Tags", new[] { Key(fresh) }, Json));
        Assert.Equal(["New"], tags.EnumerateArray().Select(t => t.GetProperty("value").GetString()));
        var read = await Ok<JsonElement>(await owner.GetAsync($"{Route("Product")}/{Key(lamp)}/Tags"));
        Assert.Equal(["New"], read.EnumerateArray().Select(t => t.GetProperty("value").GetString()));
        var many = await Ok<JsonElement>(await owner.PostAsJsonAsync($"{Route("Product")}/related/Tags", new[] { Key(lamp) }, Json));
        Assert.Equal(1, many.GetProperty(Key(lamp)).GetArrayLength());
        Assert.Equal("High", (await Ok<JsonElement>(await owner.GetAsync($"{Route("Priority")}/{(await Ok<JsonElement>(await owner.GetAsync($"{Route("Product")}/{Key(lamp)}"))).GetProperty("priorityId").GetString()}"))).GetProperty("value").GetString());
    }
}
