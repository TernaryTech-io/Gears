using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using ClosedXML.Excel;
using Microsoft.Data.Sqlite;
using Ternary.Gears.Licensing;
using static Ternary.Gears.Server.Tests.GearsApp;

namespace Ternary.Gears.Server.Tests;

/// <summary>
/// External data sources end to end on SQLite: a CSV previewed by the server; its file uploaded
/// straight into the Development Project Database's file store, before the data source is saved; a
/// new upload replacing it (the old one deleted, kept until it's purged); and Testing's own file,
/// kept through the promotion. Real builds; needs the local package feed.
/// A few minutes. And a builder's load of a file into memory, typed by a draft model: a CSV file's
/// one model, or a workbook's model per sheet.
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

        // Uploaded before the data source is saved: straight into the file store, no run needed.
        var first = await UploadAsync(owner, id, "development", "customers.csv", Csv);
        Assert.Equal(JsonValueKind.Null, first.GetProperty("run").ValueKind);
        Assert.Equal("customers.csv", first.GetProperty("file").GetProperty("fileName").GetString());
        var development = await DatabaseFileAsync(owner, id, "development");
        Assert.Equal(["customers.csv"], await StoredFiles(development));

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

        // The save kept the file; the data source lists it.
        Assert.Equal(["customers.csv"], (await FilesAsync(owner, id, "development")).Select(f => f.GetProperty("fileName").GetString()));

        // A new upload replaces it: the earlier file is deleted, kept until it's purged.
        var replaced = await UploadAsync(owner, id, "development", "customers-2026.csv", Csv + "Grace Hopper;grace@example.com;88\n");
        Assert.Equal(JsonValueKind.Null, replaced.GetProperty("run").ValueKind);
        Assert.Equal(["customers-2026.csv"], (await FilesAsync(owner, id, "development")).Select(f => f.GetProperty("fileName").GetString()));
        Assert.Equal(["customers-2026.csv", "customers.csv"], await StoredFiles(development));
        var deleted = (await Ok<JsonElement>(await owner.GetAsync($"/api/projects/{id}/environments/development/files?deleted=true"))).EnumerateArray().Single();
        Assert.Equal("customers.csv", deleted.GetProperty("fileName").GetString());
        Assert.Equal("Customer List", deleted.GetProperty("dataSource").GetString());

        // Testing's own file goes into its file store straight away, and stays through the promotion.
        await UploadAsync(owner, id, "testing", "testing.csv", Csv);
        var head = (await Ok<JsonElement>(await owner.GetAsync($"/api/projects/{id}/environments/development"))).GetProperty("appliedCommit").GetString();
        await RunSucceedsAsync(owner, id, await Ok<JsonElement>(await owner.PostAsync($"/api/projects/{id}/environments/testing/promotion/preview", null)));
        await RunSucceedsAsync(owner, id, await Ok<JsonElement>(await owner.PostAsJsonAsync($"/api/projects/{id}/environments/testing/promotion", new { commit = head, confirmed = true }, Json)));
        Assert.Equal(["testing.csv"], await StoredFiles(await DatabaseFileAsync(owner, id, "testing")));
        Assert.Equal(["testing.csv"], (await FilesAsync(owner, id, "testing")).Select(f => f.GetProperty("fileName").GetString()));
        Assert.Equal(["customers-2026.csv"], (await FilesAsync(owner, id, "development")).Select(f => f.GetProperty("fileName").GetString()));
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
            models = new[]
            {
                new
                {
                    name = "Customer", source = "Customer List",
                    properties = new object[]
                    {
                        new { name = "Name", type = "String", column = 0 },
                        new { name = "Email", type = "String", column = 1, required = true },
                        new { name = "TotalSpent", type = "Decimal", column = 2 }
                    }
                }
            },
            take
        };
        var load = (await Ok<JsonElement>(await owner.PostAsJsonAsync(loads, Request(null), Json))).EnumerateArray().Single();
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
        load = (await Ok<JsonElement>(await owner.PostAsJsonAsync(loads, Request(2), Json))).EnumerateArray().Single();
        Assert.Equal(2, load.GetProperty("rows").GetInt32());
        Assert.False(load.GetProperty("complete").GetBoolean());

        // A new upload makes the load stale; unloading drops it.
        await UploadAsync(owner, id, "development", "customers-2.csv", Csv);
        var listed = (await Ok<JsonElement>(await owner.GetAsync(loads))).EnumerateArray().Single();
        Assert.True(listed.GetProperty("fileChanged").GetBoolean());
        Assert.True((await owner.DeleteAsync($"{loads}/{Uri.EscapeDataString("Customer List")}")).IsSuccessStatusCode);
        Assert.Empty((await Ok<JsonElement>(await owner.GetAsync(loads))).EnumerateArray());
    }

    [Fact]
    public async Task A_workbook_is_previewed_and_loaded_a_model_per_sheet()
    {
        Assert.SkipUnless(Directory.Exists(Path.Combine(GearsRoot, "artifacts", "packages")), "Run build/pack-local.ps1 first.");
        using var app = new GearsApp(Edition.Enterprise);
        var owner = await app.ActivateAsync();
        var id = (await Ok<JsonElement>(await owner.PostAsJsonAsync("/api/projects", new { name = "Staff", provider = "SqlLite" }, Json))).GetProperty("id").GetString()!;
        var workbook = Workbook();

        // The wizard's preview: each sheet's columns and first rows.
        var preview = await Ok<JsonElement>(await owner.PostAsync($"/api/projects/{id}/data-sources/preview-xlsx?headerRow=2", new ByteArrayContent(workbook)));
        var sheets = preview.GetProperty("sheets").EnumerateArray().ToList();
        Assert.Equal(["Employees", "Teams"], sheets.Select(s => s.GetProperty("name").GetString()));
        Assert.Equal(["Name", "Salary", "Started"], sheets[0].GetProperty("columns").EnumerateArray().Select(c => c.GetString()));
        Assert.Equal(3, sheets[0].GetProperty("rowCount").GetInt32());

        await UploadAsync(owner, id, "development", "staff.xlsx", workbook, "Staff Book");
        var loads = $"/api/projects/{id}/environments/development/data-source-loads";
        var source = Uri.EscapeDataString("Staff Book");
        var loaded = (await Ok<JsonElement>(await owner.PostAsJsonAsync(loads, new
        {
            source = new { name = "Staff Book", kind = "Xlsx", xlsx = new { headerRow = 2 } },
            models = new object[]
            {
                new
                {
                    name = "Employee", source = "Staff Book", sheet = "Employees",
                    properties = new object[]
                    {
                        new { name = "Name", type = "String", column = 0, required = true },
                        new { name = "Salary", type = "Decimal", column = 1 },
                        new { name = "Started", type = "Date", column = 2 }
                    }
                },
                new { name = "Team", source = "Staff Book", sheet = "Teams", properties = new object[] { new { name = "Title", type = "String", column = 0 } } }
            },
            take = (int?)null
        }, Json))).EnumerateArray().ToList();

        Assert.Equal([("Employee", "Employees", 3), ("Team", "Teams", 2)],
            loaded.Select(l => (l.GetProperty("model").GetString(), l.GetProperty("sheet").GetString(), l.GetProperty("rows").GetInt32())));
        // Grace's salary is text that isn't a number, and the third row has no name.
        var problems = loaded[0].GetProperty("problems").EnumerateArray().ToList();
        Assert.Equal([("Salary", 4, "lots"), ("Name", 6, "")],
            problems.Select(p => (p.GetProperty("property").GetString(), p.GetProperty("line").GetInt32(), p.GetProperty("value").GetString())));

        // Typed values: numbers and dates from their cells; a model at a time.
        var rows = await Ok<JsonElement>(await owner.GetAsync($"{loads}/{source}/rows?model=Employee"));
        var first = rows.GetProperty("rows")[0];
        Assert.Equal(("Ada", 1200.5m, "2026-01-05"), (first[0].GetString(), first[1].GetDecimal(), first[2].GetString()));
        var teams = await Ok<JsonElement>(await owner.GetAsync($"{loads}/{source}/rows?model=Team"));
        Assert.Equal(["Support", "Sales"], teams.GetProperty("rows").EnumerateArray().Select(r => r[0].GetString()));
        Assert.Equal(HttpStatusCode.NotFound, (await owner.GetAsync($"{loads}/{source}/rows")).StatusCode);

        var schema = await Ok<JsonElement>(await owner.GetAsync($"{loads}/{source}/schema?model=Employee"));
        Assert.Equal(["Text", "Decimal", "Date"], schema.GetProperty("fields").EnumerateArray().Select(f => f.GetProperty("type").GetString()));
        var summed = await Ok<JsonElement>(await owner.PostAsJsonAsync($"{loads}/{source}/query?model=Employee", new
        {
            source = "Employee", aggregates = new[] { new { function = "Sum", field = "Salary", name = "Total" } }
        }, Json));
        Assert.Equal(2100.5m, summed.GetProperty("rows")[0][0].GetDecimal());

        Assert.Equal(2, (await Ok<JsonElement>(await owner.GetAsync(loads))).GetArrayLength());
        Assert.True((await owner.DeleteAsync($"{loads}/{source}")).IsSuccessStatusCode);
        Assert.Empty((await Ok<JsonElement>(await owner.GetAsync(loads))).EnumerateArray());
    }

    /// <summary>Employees (a title row, then the header on row 2) and Teams (an Excel Table).</summary>
    private static byte[] Workbook()
    {
        using var workbook = new XLWorkbook();
        var employees = workbook.AddWorksheet("Employees");
        employees.Cell(1, 1).Value = "Staff, November";
        employees.Cell(2, 1).Value = "Name";
        employees.Cell(2, 2).Value = "Salary";
        employees.Cell(2, 3).Value = "Started";
        employees.Cell(3, 1).Value = "Ada";
        employees.Cell(3, 2).Value = 1200.5;
        employees.Cell(3, 3).Value = new DateTime(2026, 1, 5);
        employees.Cell(4, 1).Value = "Grace";
        employees.Cell(4, 2).Value = "lots";
        employees.Cell(6, 2).Value = 900;
        var teams = workbook.AddWorksheet("Teams");
        teams.Cell(1, 1).Value = "Title";
        teams.Cell(2, 1).Value = "Support";
        teams.Cell(3, 1).Value = "Sales";
        teams.Range(1, 1, 3, 1).CreateTable("tbl_Teams");
        using var stream = new MemoryStream();
        workbook.SaveAs(stream);
        return stream.ToArray();
    }

    private static Task<JsonElement> UploadAsync(HttpClient client, string id, string environment, string fileName, string text)
        => UploadAsync(client, id, environment, fileName, Encoding.UTF8.GetBytes(text), "Customer List");

    private static async Task<JsonElement> UploadAsync(HttpClient client, string id, string environment, string fileName, byte[] content, string source)
        => await Ok<JsonElement>(await client.PutAsync($"/api/projects/{id}/environments/{environment}/data-source-files/{Uri.EscapeDataString(source)}?fileName={fileName}",
            new ByteArrayContent(content)));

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
