using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Ternary.Gears.Licensing;
using static Ternary.Gears.Server.Tests.GearsApp;

namespace Ternary.Gears.Server.Tests;

/// <summary>
/// The exit of File-Storage-Plan S5 (metadata and links), end to end on SQLite, LiteDB, and
/// PostgreSQL with <c>GEARS_TEST_PGSQL</c> (a connection string with a <c>{db}</c> placeholder):
/// <list type="bullet">
/// <item>a File property's file is Attached when a record names it (written by a workflow's
/// Import) and Orphaned when it no longer does;</item>
/// <item>Contract is a file type, set on files with its fields;</item>
/// <item>Match files links files to the Projects their names name;</item>
/// <item>a Project's files are what the Record files component reads;</item>
/// <item>a query finds the Contracts expiring this year with their Projects.</item>
/// </list>
/// Real builds; needs the package feed.
/// </summary>
[Trait("Category", "Integration")]
public class MetadataExitTests
{
    private const string Csv = "Number;Name\n1042;Bridge\n2001;Tunnel\n";

    [Fact]
    public Task Sqlite() => ExitAsync("SqlLite", null);

    [Fact]
    public Task LiteDb() => ExitAsync("LiteDb", null);

    [Fact]
    public Task PostgreSql() => ExitAsync("PgSql", Server("GEARS_TEST_PGSQL"));

    private static string Server(string variable)
    {
        var template = Environment.GetEnvironmentVariable(variable);
        Assert.SkipWhen(template is null, $"Set {variable} to run this.");
        return template!.Replace("{db}", $"gears_meta_{Guid.NewGuid():N}"[..28]);
    }

    private static async Task ExitAsync(string provider, string? connectionString)
    {
        Assert.SkipUnless(Directory.Exists(PackageFeed) && Directory.EnumerateFiles(PackageFeed, "Ternary.Gears.Core.*.nupkg").Any(),
            "No Ternary.Gears.Core in the package feed: run build/pack-local.ps1 (or set GEARS_PACKAGE_FEED).");
        using var app = new GearsApp(Edition.Enterprise);
        var owner = await app.ActivateAsync();
        var id = (await Ok<JsonElement>(await owner.PostAsJsonAsync("/api/projects", new { name = "Works Exit", provider, connectionString }, Json))).GetProperty("id").GetString()!;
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
                new { name = "ProjectRecord", properties = Columns(false).Append(new { name = "Plan", type = "String", nullable = true, file = true }).ToArray() },
                new { name = "Project", source = "Project List", projectModel = "ProjectRecord", properties = Columns(true) },
                new
                {
                    name = "Contract", fileType = true, fileCategory = "Legal", properties = new object[]
                    {
                        new { name = "Counterparty", type = "String", maxLength = 100, nullable = true },
                        new { name = "Expires", type = "Date", nullable = true }
                    }
                }
            },
            dataSources = new[] { new { name = "Project List", kind = "Csv", csv = new { separator = ";" }, fileName = "projects.csv" } }
        });
        async Task<JsonElement> RunAsync(string name, IEnumerable<(string Id, string Type, object Settings)> nodes, object? values = null)
        {
            var list = nodes.ToList();
            var workflow = new
            {
                name,
                nodes = new object[] { new { id = "start", type = "ManualTrigger", settings = (object)new { } } }
                    .Concat(list.Select(n => (object)new { id = n.Id, type = n.Type, settings = n.Settings })).ToArray(),
                connections = list.Select((n, i) => new { from = i == 0 ? "start" : list[i - 1].Id, output = "Success", to = n.Id }).ToArray()
            };
            var run = await Ok<JsonElement>(await owner.PostAsJsonAsync($"/api/projects/{id}/workflows/run", new { workflow, values }, Json));
            Assert.Equal("Completed", run.GetProperty("status").GetString());
            return run;
        }
        async Task<List<string>> Rows(object query)
            => [.. (await Ok<JsonElement>(await owner.PostAsJsonAsync($"/api/projects/{id}/query/run", query, Json))).GetProperty("result").GetProperty("rows").EnumerateArray()
                .Select(r => string.Join("|", r.EnumerateArray().Select(v => v.ValueKind == JsonValueKind.Null ? "" : v.ToString())))];
        var files = $"{env}/files";
        async Task<string> Upload(string name) => (await Ok<JsonElement>(await owner.PostAsync($"{files}?fileName={name}", new ByteArrayContent(Encoding.UTF8.GetBytes(name)))))
            .GetProperty("id").GetString()!;
        async Task<string> StatusOf(string file) => (await Ok<JsonElement>(await owner.GetAsync(files))).EnumerateArray()
            .Single(f => f.GetProperty("id").GetString() == file).GetProperty("status").GetString()!;

        await RunAsync("import", [("read", "DataSource", new { source = "Project List", models = new[] { "Project" } })]);
        var projects = (await Rows(new { source = "ProjectRecord", columns = new[] { "Number", "Id" } })).ToDictionary(r => r.Split('|')[0], r => r.Split('|')[1]);
        async Task<List<(string Name, string? As)>> FilesOf(string number)
            => [.. (await Ok<JsonElement>(await owner.GetAsync($"{files}/linked?model=ProjectRecord&record={projects[number]}"))).EnumerateArray()
                .Select(l => (l.GetProperty("file").GetProperty("fileName").GetString()!, l.GetProperty("property").GetString())).OrderBy(l => l.Item1)];

        // A File property: Attached while the record names the file, Orphaned once it doesn't.
        var plan = await Upload("plan.pdf");
        var save = new[] { ("save", "Import", (object)new { model = "ProjectRecord", mode = "Update", match = "Key", key = "Number" }) };
        await RunAsync("plan", save, new { Number = "1042", Plan = $"{{\"id\":\"{plan}\",\"name\":\"plan.pdf\"}}" });
        Assert.Contains("Attached", await StatusOf(plan));
        Assert.Equal([("plan.pdf", (string?)"Plan")], await FilesOf("1042"));
        await RunAsync("no-plan", save, new { Number = "1042", Plan = (string?)null });
        Assert.Contains("Orphaned", await StatusOf(plan));
        Assert.Empty(await FilesOf("1042"));

        // Contracts, with their fields, matched to the projects their names name.
        var lease = await Upload("PRJ-1042_lease.pdf");
        var deed = await Upload("PRJ-2001_deed.pdf");
        var memo = await Upload("PRJ-1042_memo.txt");
        await Ok<JsonElement>(await owner.PutAsJsonAsync($"{files}/{lease}/type", new { type = "Contract", values = new { counterparty = "Acme", expires = "2026-12-01" } }, Json));
        await Ok<JsonElement>(await owner.PutAsJsonAsync($"{files}/{deed}/type", new { type = "Contract", values = new { counterparty = "Bold", expires = "2027-06-01" } }, Json));
        foreach (var file in new[] { lease, deed, memo })
            await RunAsync("match", [("match", "MatchFiles", new { pattern = "PRJ-{Number}_*", model = "ProjectRecord" })], new { file = new { id = file } });

        // A Project's files, as its Record files component shows them.
        Assert.Equal([("PRJ-1042_lease.pdf", (string?)null), ("PRJ-1042_memo.txt", null)], await FilesOf("1042"));
        Assert.Equal([("PRJ-2001_deed.pdf", (string?)null)], await FilesOf("2001"));

        // The Contracts expiring this year, with their Projects.
        Assert.Equal(["1042|Acme|PRJ-1042_lease.pdf"], await Rows(new
        {
            source = "ProjectRecord",
            joins = new object[]
            {
                new { name = "Files", relation = "Files" },
                new { name = "Contract", relation = "Contract", from = "Files" }
            },
            filter = new { kind = "group", logic = "And", children = new[] { new { kind = "condition", field = "Contract.Expires", @operator = "LessThan", value = "2027-01-01" } } },
            columns = new[] { "Number", "Contract.Counterparty", "Files.FileName" }
        }));
    }
}
