using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Ternary.Gears.Licensing;
using static Ternary.Gears.Server.Tests.GearsApp;

namespace Ternary.Gears.Server.Tests;

/// <summary>
/// File-Storage-Plan S5 step 5: the catalog in the Query Builder. Files is a read-only source; a
/// file type joins its File (by id), Files joins each file type, and every model joins the Files
/// linked to its records (through FileLink): "Contracts with their files", "each project's files".
/// </summary>
public class FileQueryTests
{
    private const string Csv = "Number;Name\n1042;Bridge\n2001;Tunnel\n";

    [Fact]
    public async Task Files_join_their_file_types_and_the_records_they_belong_to()
    {
        using var app = new GearsApp(Edition.Enterprise);
        var owner = await app.ActivateAsync();
        var id = (await Ok<JsonElement>(await owner.PostAsJsonAsync("/api/projects", new { name = "Works", provider = "SqlLite" }, Json))).GetProperty("id").GetString()!;
        var env = $"/api/projects/{id}/environments/development";
        await Ok<JsonElement>(await owner.PutAsync($"{env}/data-source-files/{Uri.EscapeDataString("Project List")}?fileName=projects.csv", new ByteArrayContent(Encoding.UTF8.GetBytes(Csv))));
        object[] Columns(bool columns) =>
        [
            new { name = "Number", type = "String", maxLength = 20, column = columns ? 0 : (int?)null },
            new { name = "Name", type = "String", maxLength = 100, column = columns ? 1 : (int?)null }
        ];
        await SaveFileCategoriesAsync(owner, id, "Legal");
        await SaveModelAsync(owner, id, new
        {
            models = new object[]
            {
                new { name = "ProjectRecord", properties = Columns(false) },
                new { name = "Project", source = "Project List", projectModel = "ProjectRecord", properties = Columns(true) },
                new { name = "Contract", fileType = true, fileCategory = "Legal", properties = new object[] { new { name = "Counterparty", type = "String", maxLength = 100, nullable = true } } }
            },
            dataSources = new[] { new { name = "Project List", kind = "Csv", csv = new { separator = ";" }, fileName = "projects.csv" } }
        });
        var import = new
        {
            name = "import",
            nodes = new object[]
            {
                new { id = "start", type = "ManualTrigger" },
                new { id = "read", type = "DataSource", settings = (object)new { source = "Project List", models = new[] { "Project" } } }
            },
            connections = new[] { new { from = "start", output = "Success", to = "read" } }
        };
        await Ok<JsonElement>(await owner.PostAsJsonAsync($"/api/projects/{id}/workflows/run", new { workflow = import }, Json));
        async Task<List<string>> Rows(object query)
            => [.. (await Ok<JsonElement>(await owner.PostAsJsonAsync($"/api/projects/{id}/query/run", query, Json))).GetProperty("result").GetProperty("rows").EnumerateArray()
                .Select(r => string.Join("|", r.EnumerateArray().Select(v => v.ValueKind == JsonValueKind.Null ? "" : v.ToString())))];
        var projects = (await Rows(new { source = "ProjectRecord", columns = new[] { "Number", "Id" } })).ToDictionary(r => r.Split('|')[0], r => r.Split('|')[1]);

        // Files: two Contracts, one linked to project 1042 with a memo.
        var files = $"{env}/files";
        async Task<string> Upload(string name) => (await Ok<JsonElement>(await owner.PostAsync($"{files}?fileName={name}", new ByteArrayContent(Encoding.UTF8.GetBytes(name)))))
            .GetProperty("id").GetString()!;
        var lease = await Upload("lease.pdf");
        var deed = await Upload("deed.pdf");
        var memo = await Upload("memo.txt");
        await Ok<JsonElement>(await owner.PutAsJsonAsync($"{files}/{lease}/type", new { type = "Contract", values = new { counterparty = "Acme" } }, Json));
        await Ok<JsonElement>(await owner.PutAsJsonAsync($"{files}/{deed}/type", new { type = "Contract", values = new { counterparty = "Bold" } }, Json));
        foreach (var file in new[] { lease, memo })
            await Ok<JsonElement>(await owner.PostAsJsonAsync($"{files}/{file}/links", new { model = "ProjectRecord", record = projects["1042"] }, Json));

        // The schema offers Files, and the joins to and from it.
        var schema = await Ok<JsonElement>(await owner.GetAsync($"/api/projects/{id}/query/schema"));
        var filesSource = schema.GetProperty("sources").EnumerateArray().Single(s => s.GetProperty("name").GetString() == "Files");
        Assert.Contains("Contract", filesSource.GetProperty("relations").EnumerateArray().Select(r => r.GetProperty("name").GetString()));

        // A file type with its file.
        Assert.Equal(["Acme|lease.pdf|application/pdf", "Bold|deed.pdf|application/pdf"], await Rows(new
        {
            source = "Contract",
            joins = new[] { new { name = "File", relation = "File" } },
            columns = new[] { "Counterparty", "File.FileName", "File.MimeType" },
            sort = new[] { new { field = "Counterparty", descending = false } }
        }));
        // Each project's files, those without any kept.
        Assert.Equal(["1042|lease.pdf", "1042|memo.txt", "2001|"], await Rows(new
        {
            source = "ProjectRecord",
            joins = new[] { new { name = "Files", relation = "Files", kind = "Left" } },
            columns = new[] { "Number", "Files.FileName" },
            sort = new[] { new { field = "Number", descending = false }, new { field = "Files.FileName", descending = false } }
        }));
        // Files as the main source, with their file type's fields where they have one.
        // (Every file is there: the data source's CSV too, a Data source file since S6b.)
        Assert.Equal(["deed.pdf|Contract|Bold", "lease.pdf|Contract|Acme", "memo.txt||", "projects.csv|DataSourceFile|"], await Rows(new
        {
            source = "Files",
            joins = new[] { new { name = "Contract", relation = "Contract", kind = "Left" } },
            columns = new[] { "FileName", "FileType", "Contract.Counterparty" },
            sort = new[] { new { field = "FileName", descending = false } }
        }));
    }
}
