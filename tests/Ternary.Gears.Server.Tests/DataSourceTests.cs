using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using Ternary.Gears.Licensing;
using static Ternary.Gears.Server.Tests.GearsApp;

namespace Ternary.Gears.Server.Tests;

/// <summary>
/// External data sources end to end on SQLite: a CSV previewed by the server; its file uploaded
/// before the data source is saved, waiting, then written into the Development Project Database's
/// file store by the save; a new upload replacing it straight away; and a file uploaded to Testing
/// waiting until promotion brings the data source there. Real builds; needs the local package feed.
/// A few minutes. And a builder's load of a file into memory, typed by a draft model.
/// </summary>
[Trait("Category", "Integration")]
public class DataSourceTests
{
    private const string Csv = "Customer Name;Email;Total Spent\nAda Lovelace;ada@example.com;1200.50\nAlan Turing;alan@example.com;340\n";

    [Fact]
    public async Task A_csv_data_source_is_saved_and_its_files_are_written_per_environment()
    {
        Assert.SkipUnless(Directory.Exists(Path.Combine(GearsRoot, "artifacts", "packages")), "Run build/pack-local.ps1 first.");
        using var app = new GearsApp(Edition.Enterprise);
        var owner = await app.ActivateAsync();
        var id = (await Ok<JsonElement>(await owner.PostAsJsonAsync("/api/projects", new { name = "Shop", provider = "SqlLite" }, Json))).GetProperty("id").GetString()!;
        await AddEnvironmentsAsync(owner, id, "Testing");

        // The wizard's preview: the Csv library with the data source's settings.
        var preview = await Ok<JsonElement>(await owner.PostAsJsonAsync($"/api/projects/{id}/data-sources/preview",
            new { text = Csv, truncated = false, csv = new { separator = ";" } }, Json));
        Assert.Equal(["Customer Name", "Email", "Total Spent"], preview.GetProperty("columns").EnumerateArray().Select(c => c.GetString()));
        Assert.Equal(2, preview.GetProperty("rows").GetArrayLength());

        // Uploaded before the data source is saved: it waits.
        var waiting = await UploadAsync(owner, id, "development", "customers.csv", Csv);
        Assert.Equal(JsonValueKind.Null, waiting.GetProperty("run").ValueKind);
        Assert.Equal(JsonValueKind.Null, waiting.GetProperty("file").GetProperty("written").ValueKind);

        await SaveModelAsync(owner, id, new
        {
            models = new object[]
            {
                new { name = "Product", properties = new[] { new { name = "Name", type = "String", maxLength = 100 } } },
                new
                {
                    name = "Customer", source = "Customer List",
                    properties = new object[]
                    {
                        new { name = "CustomerName", type = "String", maxLength = 255, column = 0 },
                        new { name = "Email", type = "String", maxLength = 255, column = 1 },
                        new { name = "TotalSpent", type = "Decimal", column = 2 }
                    }
                }
            },
            dataSources = new[] { new { name = "Customer List", kind = "Csv", csv = new { separator = ";" }, fileName = "customers.csv" } }
        });

        // Read back: the data source, and its model among the models; the spec has the Project Database's only.
        var document = (await Ok<JsonElement>(await owner.GetAsync($"/api/projects/{id}/model"))).GetProperty("document");
        Assert.Equal(["Customer List"], document.GetProperty("dataSources").EnumerateArray().Select(s => s.GetProperty("name").GetString()));
        var customer = document.GetProperty("models").EnumerateArray().Single(m => m.GetProperty("name").GetString() == "Customer");
        Assert.Equal("Customer List", customer.GetProperty("source").GetString());
        Assert.Equal([0, 1, 2], customer.GetProperty("properties").EnumerateArray().Select(p => p.GetProperty("column").GetInt32()));
        var code = await Ok<JsonElement>(await owner.GetAsync($"/api/projects/{id}/code"));
        Assert.DoesNotContain("class Customer", code.GetRawText());

        // The save wrote the waiting file into the Development database's file store.
        var development = await DatabaseFileAsync(owner, id, "development");
        Assert.Equal(["customers.csv"], await StoredFiles(development));
        Assert.NotEqual(JsonValueKind.Null, (await FilesAsync(owner, id, "development")).Single().GetProperty("written").ValueKind);

        // Once saved, an upload is written straight away, replacing the earlier file.
        var replaced = await UploadAsync(owner, id, "development", "customers-2026.csv", Csv + "Grace Hopper;grace@example.com;88\n");
        var run = await RunSucceedsAsync(owner, id, replaced);
        Assert.Contains("replacing the earlier file", run.GetProperty("log").GetString());
        Assert.Equal(["customers-2026.csv"], await StoredFiles(development));

        // Testing's own file waits for the promotion that brings the data source there.
        var testingFile = await UploadAsync(owner, id, "testing", "testing.csv", Csv);
        Assert.Equal(JsonValueKind.Null, testingFile.GetProperty("run").ValueKind);
        var head = (await Ok<JsonElement>(await owner.GetAsync($"/api/projects/{id}/environments/development"))).GetProperty("appliedCommit").GetString();
        await RunSucceedsAsync(owner, id, await Ok<JsonElement>(await owner.PostAsync($"/api/projects/{id}/environments/testing/promotion/preview", null)));
        run = await RunSucceedsAsync(owner, id, await Ok<JsonElement>(await owner.PostAsJsonAsync($"/api/projects/{id}/environments/testing/promotion", new { commit = head, confirmed = true }, Json)));
        Assert.Contains("Wrote testing.csv", run.GetProperty("log").GetString());
        Assert.Equal(["testing.csv"], await StoredFiles(await DatabaseFileAsync(owner, id, "testing")));
        Assert.Equal(["customers-2026.csv"], await StoredFiles(development));
    }

    [Fact]
    public async Task A_builder_loads_a_file_into_memory_typed_by_the_draft_model()
    {
        Assert.SkipUnless(Directory.Exists(Path.Combine(GearsRoot, "artifacts", "packages")), "Run build/pack-local.ps1 first.");
        using var app = new GearsApp(Edition.Enterprise);
        var owner = await app.ActivateAsync();
        var id = (await Ok<JsonElement>(await owner.PostAsJsonAsync("/api/projects", new { name = "Shop", provider = "SqlLite" }, Json))).GetProperty("id").GetString()!;
        await UploadAsync(owner, id, "development", "customers.csv", Csv + "Grace Hopper;;lots\n");
        var loads = $"/api/projects/{id}/environments/development/data-source-loads";

        // Unsaved: the data source and its model come from the draft.
        object Request(int? take) => new
        {
            source = new { name = "Customer List", kind = "Csv", csv = new { separator = ";" } },
            model = new
            {
                name = "Customer", source = "Customer List",
                properties = new object[]
                {
                    new { name = "Name", type = "String", column = 0 },
                    new { name = "Email", type = "String", column = 1, required = true },
                    new { name = "TotalSpent", type = "Decimal", column = 2 }
                }
            },
            take
        };
        var load = await Ok<JsonElement>(await owner.PostAsJsonAsync(loads, Request(null), Json));
        Assert.Equal(3, load.GetProperty("rows").GetInt32());
        Assert.True(load.GetProperty("complete").GetBoolean());
        Assert.Equal(2, load.GetProperty("problemCount").GetInt32());
        var problems = load.GetProperty("problems").EnumerateArray().ToList();
        Assert.Equal(["Email", "TotalSpent"], problems.Select(p => p.GetProperty("property").GetString()));
        Assert.Equal(4, problems[1].GetProperty("line").GetInt32());
        Assert.Equal("lots", problems[1].GetProperty("value").GetString());

        // Typed values, a page at a time; the bad value is left empty.
        var rows = await Ok<JsonElement>(await owner.GetAsync($"{loads}/{Uri.EscapeDataString("Customer List")}/rows?skip=1&take=5"));
        Assert.Equal(3, rows.GetProperty("total").GetInt32());
        var page = rows.GetProperty("rows").EnumerateArray().ToList();
        Assert.Equal(340m, page[0][2].GetDecimal());
        Assert.Equal(JsonValueKind.Null, page[1][2].ValueKind);

        // The Query Builder's queries run on the load, in memory.
        var schema = await Ok<JsonElement>(await owner.GetAsync($"{loads}/{Uri.EscapeDataString("Customer List")}/schema"));
        Assert.Equal("Customer", schema.GetProperty("name").GetString());
        Assert.Equal(["Text", "Text", "Decimal"], schema.GetProperty("fields").EnumerateArray().Select(f => f.GetProperty("type").GetString()));
        var found = await Ok<JsonElement>(await owner.PostAsJsonAsync($"{loads}/{Uri.EscapeDataString("Customer List")}/query", new
        {
            source = "Customer", columns = new[] { "Name" },
            filter = new { kind = "group", logic = "And", children = new[] { new { kind = "condition", field = "TotalSpent", @operator = "GreaterThan", value = "500" } } }
        }, Json));
        Assert.Equal(1, found.GetProperty("total").GetInt64());
        Assert.Equal("Ada Lovelace", found.GetProperty("rows")[0][0].GetString());
        var summed = await Ok<JsonElement>(await owner.PostAsJsonAsync($"{loads}/{Uri.EscapeDataString("Customer List")}/query", new
        {
            source = "Customer", aggregates = new[] { new { function = "Sum", field = "TotalSpent", name = "Spent" } }
        }, Json));
        Assert.Equal(1540.50m, summed.GetProperty("rows")[0][0].GetDecimal());

        // Only the first rows.
        load = await Ok<JsonElement>(await owner.PostAsJsonAsync(loads, Request(2), Json));
        Assert.Equal(2, load.GetProperty("rows").GetInt32());
        Assert.False(load.GetProperty("complete").GetBoolean());

        // A new upload makes the load stale; unloading drops it.
        await UploadAsync(owner, id, "development", "customers-2.csv", Csv);
        var listed = (await Ok<JsonElement>(await owner.GetAsync(loads))).EnumerateArray().Single();
        Assert.True(listed.GetProperty("fileChanged").GetBoolean());
        Assert.True((await owner.DeleteAsync($"{loads}/{Uri.EscapeDataString("Customer List")}")).IsSuccessStatusCode);
        Assert.Empty((await Ok<JsonElement>(await owner.GetAsync(loads))).EnumerateArray());
    }

    private static async Task<JsonElement> UploadAsync(HttpClient client, string id, string environment, string fileName, string text)
        => await Ok<JsonElement>(await client.PutAsync($"/api/projects/{id}/environments/{environment}/data-source-files/{Uri.EscapeDataString("Customer List")}?fileName={fileName}",
            new ByteArrayContent(Encoding.UTF8.GetBytes(text))));

    private static async Task<List<JsonElement>> FilesAsync(HttpClient client, string id, string environment)
        => [.. (await Ok<JsonElement>(await client.GetAsync($"/api/projects/{id}/environments/{environment}/data-source-files"))).EnumerateArray()];

    private static async Task<string> DatabaseFileAsync(HttpClient client, string id, string environment)
    {
        var info = await Ok<JsonElement>(await client.GetAsync($"/api/projects/{id}/environments/{environment}"));
        return info.GetProperty("connectionString").GetString()!.Split(';')[0]["Data Source=".Length..];
    }

    /// <summary>The names of the files in the database's file store.</summary>
    private static async Task<List<string>> StoredFiles(string file)
    {
        var table = (await Rows(file, "SELECT name FROM sqlite_master WHERE type = 'table' AND name LIKE '%FileRecord%'")).Single();
        return await Rows(file, $"SELECT \"FileName\" FROM \"{table}\" ORDER BY \"FileName\"");
    }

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
