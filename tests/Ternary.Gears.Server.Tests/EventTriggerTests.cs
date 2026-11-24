using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Ternary.Gears.Automation;
using Ternary.Gears.Licensing;
using static Ternary.Gears.Server.Tests.GearsApp;

namespace Ternary.Gears.Server.Tests;

/// <summary>
/// Automation A7, step 4b: events start workflows. A file uploaded to File Storage starts the
/// workflows whose File arrived trigger it matches; records a workflow writes start those whose
/// Record changed trigger listens for their model. No Worker.
/// </summary>
public class EventTriggerTests
{
    private const string Csv = "Customer;Account\nAda Lovelace;A-1\nAlan Turing;A-2\n";

    [Fact]
    public async Task Files_arriving_and_records_changing_start_workflows()
    {
        using var app = new GearsApp(Edition.Enterprise);
        var owner = await app.ActivateAsync();
        var id = (await Ok<JsonElement>(await owner.PostAsJsonAsync("/api/projects", new { name = "Ledger", provider = "SqlLite" }, Json))).GetProperty("id").GetString()!;
        await Ok<JsonElement>(await owner.PutAsync($"/api/projects/{id}/environments/development/data-source-files/{Uri.EscapeDataString("Customer List")}?fileName=customers.csv",
            new ByteArrayContent(Encoding.UTF8.GetBytes(Csv))));
        object[] Properties(bool columns) =>
        [
            new { name = "Customer", type = "String", maxLength = 100, column = columns ? 0 : (int?)null },
            new { name = "Account", type = "String", maxLength = 20, column = columns ? 1 : (int?)null }
        ];
        await SaveModelAsync(owner, id, new
        {
            models = new object[]
            {
                new { name = "CustomerRecord", properties = Properties(false) },
                new { name = "Customer", source = "Customer List", projectModel = "CustomerRecord", properties = Properties(true) }
            },
            dataSources = new[] { new { name = "Customer List", kind = "Csv", csv = new { separator = ";" }, fileName = "customers.csv" } }
        });
        async Task Save(object workflow) => await Ok<JsonElement>(await owner.PostAsJsonAsync($"/api/projects/{id}/workflows", new { workflow }, Json));
        // The finished runs of a workflow (a run is kept from when it starts).
        async Task<List<JsonElement>> Runs(string workflow) =>
            [.. (await Ok<JsonElement>(await owner.GetAsync($"/api/projects/{id}/workflows/runs?workflow={workflow}"))).EnumerateArray()
                .Where(r => r.GetProperty("status").GetString() != "Running")];

        // File arrived: CSV files only.
        await Save(new
        {
            name = "on-csv",
            nodes = new object[] { new { id = "arrived", type = "FileArrivedTrigger", settings = (object)new { name = "*.csv" } } },
            connections = Array.Empty<object>()
        });
        await Ok<JsonElement>(await owner.PostAsync($"/api/projects/{id}/environments/development/files?fileName=orders.csv", new ByteArrayContent(Encoding.UTF8.GetBytes("a;b\n"))));
        await WaitForAsync(async () => (await Runs("on-csv")).Count == 1);
        var run = await Ok<JsonElement>(await owner.GetAsync($"/api/projects/{id}/workflows/runs/{(await Runs("on-csv"))[0].GetProperty("id").GetString()}"));
        Assert.Equal("File arrived orders.csv", run.GetProperty("trigger").GetString());
        Assert.Equal("orders.csv", run.GetProperty("trace")[0].GetProperty("input")[0].GetProperty("state").GetProperty("values").GetProperty("file").GetProperty("name").GetString());
        // A file that doesn't match starts nothing.
        await Ok<JsonElement>(await owner.PostAsync($"/api/projects/{id}/environments/development/files?fileName=notes.txt", new ByteArrayContent(Encoding.UTF8.GetBytes("hi"))));
        await Task.Delay(1500);
        Assert.Single(await Runs("on-csv"));

        // Record changed: a workflow's writes (the read's copies in CustomerRecord) start another.
        await Save(new
        {
            name = "on-customers",
            nodes = new object[] { new { id = "changed", type = "RecordChangedTrigger", settings = (object)new { model = "CustomerRecord", change = "created" } } },
            connections = Array.Empty<object>()
        });
        var import = new
        {
            name = "import",
            nodes = new object[]
            {
                new { id = "start", type = "ManualTrigger" },
                new { id = "read", type = "DataSource", settings = (object)new { source = "Customer List", models = new[] { "Customer" } } }
            },
            connections = new[] { new { from = "start", output = "Success", to = "read" } }
        };
        Assert.Equal("Completed", (await Ok<JsonElement>(await owner.PostAsJsonAsync($"/api/projects/{id}/workflows/run", new { workflow = import }, Json))).GetProperty("status").GetString());
        await WaitForAsync(async () => (await Runs("on-customers")).Count == 1);
        var changed = await Ok<JsonElement>(await owner.GetAsync($"/api/projects/{id}/workflows/runs/{(await Runs("on-customers"))[0].GetProperty("id").GetString()}"));
        var values = changed.GetProperty("trace")[0].GetProperty("input")[0].GetProperty("state").GetProperty("values");
        Assert.Equal(("CustomerRecord", "Created", 2), (values.GetProperty("model").GetString(), values.GetProperty("change").GetString(), values.GetProperty("ids").GetArrayLength()));
        Assert.Equal(["Ada Lovelace", "Alan Turing"], values.GetProperty("records").EnumerateArray().Select(r => r.GetProperty("Customer").GetString()).Order());

        // A workflow writing the records it listens for would start itself again: it stops three runs deep.
        await Save(new
        {
            name = "echo",
            nodes = new object[]
            {
                new { id = "changed", type = "RecordChangedTrigger", settings = (object)new { model = "CustomerRecord" } },
                new { id = "read", type = "DataSource", settings = (object)new { source = "Customer List", models = new[] { "Customer" } } }
            },
            connections = new[] { new { from = "changed", output = "Success", to = "read" } }
        });
        await Ok<JsonElement>(await owner.PostAsJsonAsync($"/api/projects/{id}/workflows/run", new { workflow = import }, Json));
        await WaitForAsync(async () => (await Runs("echo")).Count == AutomationEvents.MaxDepth);
        await Task.Delay(3000);
        Assert.Equal(AutomationEvents.MaxDepth, (await Runs("echo")).Count);
    }

    /// <summary>
    /// File-Storage-Plan S4 step 3: the catalog's outbox. Uploads (the Studio's and a data
    /// source's) and a scan's findings in a connected storage start File arrived, File changed and
    /// File missing, each once, filtered by storage and folder.
    /// </summary>
    [Fact]
    public async Task Uploads_and_scans_start_file_arrived_changed_and_missing_once_through_the_outbox()
    {
        var share = Path.Combine(Path.GetTempPath(), $"gears-outbox-{Guid.NewGuid():N}");
        Directory.CreateDirectory(share);
        try
        {
            using var app = new GearsApp(Edition.Enterprise);
            var owner = await app.ActivateAsync();
            var id = (await Ok<JsonElement>(await owner.PostAsJsonAsync("/api/projects", new { name = "Ledger", provider = "SqlLite" }, Json))).GetProperty("id").GetString()!;
            var development = $"/api/projects/{id}/environments/development";
            await SaveModelAsync(owner, id, new
            {
                models = new object[] { new { name = "Note", properties = new object[] { new { name = "Text", type = "String", maxLength = 100 } } } },
                dataSources = new[] { new { name = "Customer List", kind = "Csv", csv = new { separator = ";" }, fileName = "customers.csv" } }
            });
            await Ok<JsonElement>(await owner.PostAsJsonAsync($"/api/projects/{id}/storages", new { name = "Share", kind = "Path" }, Json));
            await Ok<JsonElement>(await owner.PutAsJsonAsync($"{development}/storages/Share/location", new { settings = new { root = share } }, Json));
            async Task Save(string name, string type, object settings) => await Ok<JsonElement>(await owner.PostAsJsonAsync($"/api/projects/{id}/workflows",
                new { workflow = new { name, nodes = new object[] { new { id = "on", type, settings } }, connections = Array.Empty<object>() } }, Json));
            async Task<List<JsonElement>> Runs(string workflow) =>
                [.. (await Ok<JsonElement>(await owner.GetAsync($"/api/projects/{id}/workflows/runs?workflow={workflow}"))).EnumerateArray()
                    .Where(r => r.GetProperty("status").GetString() != "Running")];
            async Task<JsonElement> File(string workflow, int index) => (await Ok<JsonElement>(await owner.GetAsync(
                $"/api/projects/{id}/workflows/runs/{(await Runs(workflow)).OrderBy(r => r.GetProperty("started").GetDateTime()).ElementAt(index).GetProperty("id").GetString()}")))
                .GetProperty("trace")[0].GetProperty("input")[0].GetProperty("state").GetProperty("values").GetProperty("file");
            await Save("any-file", "FileArrivedTrigger", new { });
            await Save("app-files", "FileArrivedTrigger", new { storage = "App files" });
            await Save("inbox", "FileArrivedTrigger", new { storage = "Share", folder = "/Inbox" });
            await Save("changed", "FileChangedTrigger", new { storage = "Share" });
            await Save("missing", "FileMissingTrigger", new { name = "*.pdf" });

            // Uploads through the server: the Studio's and a data source's.
            await Ok<JsonElement>(await owner.PostAsync($"{development}/files?fileName=notes.txt", new ByteArrayContent("hi"u8.ToArray())));
            await Ok<JsonElement>(await owner.PutAsync($"{development}/data-source-files/{Uri.EscapeDataString("Customer List")}?fileName=customers.csv",
                new ByteArrayContent(Encoding.UTF8.GetBytes(Csv))));
            await WaitForAsync(async () => (await Runs("app-files")).Count == 2);
            var uploaded = await File("app-files", 1);
            Assert.Equal(("customers.csv", "Customer List", "uploaded", "App files"), (uploaded.GetProperty("name").GetString(),
                uploaded.GetProperty("dataSource").GetString(), uploaded.GetProperty("event").GetString(), uploaded.GetProperty("storage").GetString()));
            Assert.Contains("@", uploaded.GetProperty("by").GetString());

            // A scan in a workflow on the server: Scan storage, then Record files.
            var index = new
            {
                name = "index",
                nodes = new object[]
                {
                    new { id = "start", type = "ManualTrigger" },
                    new { id = "scan", type = "ScanStorage", settings = (object)new { storage = "Share" } },
                    new { id = "record", type = "RecordFiles" }
                },
                connections = new[] { new { from = "start", output = "Success", to = "scan" }, new { from = "scan", output = "Files", to = "record" } }
            };
            async Task Scan() => Assert.Equal("Completed", (await Ok<JsonElement>(await owner.PostAsJsonAsync($"/api/projects/{id}/workflows/run",
                new { workflow = index }, Json))).GetProperty("status").GetString());
            System.IO.Directory.CreateDirectory(Path.Combine(share, "Inbox"));
            var invoice = Path.Combine(share, "Inbox", "invoice.pdf");
            System.IO.File.WriteAllBytes(invoice, [1, 2, 3]);
            System.IO.File.WriteAllBytes(Path.Combine(share, "readme.txt"), [4]);
            await Scan();
            await WaitForAsync(async () => (await Runs("any-file")).Count == 4);
            await WaitForAsync(async () => (await Runs("inbox")).Count == 1);
            var found = await File("inbox", 0);
            Assert.Equal(("invoice.pdf", "/Inbox/invoice.pdf", "found", "Share", "pipeline:index"), (found.GetProperty("name").GetString(),
                found.GetProperty("path").GetString(), found.GetProperty("event").GetString(), found.GetProperty("storage").GetString(), found.GetProperty("by").GetString()));

            System.IO.File.WriteAllBytes(invoice, [1, 2, 3, 4, 5]);
            System.IO.File.SetLastWriteTimeUtc(invoice, DateTime.UtcNow.AddMinutes(5));
            await Scan();
            await WaitForAsync(async () => (await Runs("changed")).Count == 1);
            Assert.Equal("modified", (await File("changed", 0)).GetProperty("event").GetString());
            System.IO.File.Delete(invoice);
            await Scan();
            await WaitForAsync(async () => (await Runs("missing")).Count == 1);

            // Each event started its workflows once; nothing that didn't match started.
            await Task.Delay(2 * (int)FileEventOutbox.Every.TotalMilliseconds);
            Assert.Equal((4, 2, 1, 1, 1), ((await Runs("any-file")).Count, (await Runs("app-files")).Count, (await Runs("inbox")).Count,
                (await Runs("changed")).Count, (await Runs("missing")).Count));
        }
        finally
        {
            try { Directory.Delete(share, recursive: true); } catch (IOException) { }
        }
    }

    [Fact]
    public void File_triggers_take_the_files_their_settings_name()
    {
        FileEventInfo File(string? storage, string? path, string name = "march.pdf", string? source = null)
            => new(FileEventKind.Arrived, "found", "1", name, 10, storage, path, source, null, DateTime.UtcNow);
        Assert.True(AutomationEvents.Matches(new() { }, File(null, null)));
        Assert.True(AutomationEvents.Matches(new() { Storage = "App files" }, File(null, null)));
        Assert.False(AutomationEvents.Matches(new() { Storage = "App files" }, File("Share", "/march.pdf")));
        Assert.True(AutomationEvents.Matches(new() { Storage = "share" }, File("Share", "/march.pdf")));
        Assert.True(AutomationEvents.Matches(new() { Folder = "Invoices/" }, File("Share", "/Invoices/2026/march.pdf")));
        Assert.False(AutomationEvents.Matches(new() { Folder = "/Invoices" }, File("Share", "/Invoices-old/march.pdf")));
        Assert.False(AutomationEvents.Matches(new() { Folder = "/Invoices" }, File(null, null)));
        Assert.False(AutomationEvents.Matches(new() { Name = "*.csv" }, File("Share", "/march.pdf")));
        Assert.True(AutomationEvents.Matches(new() { DataSource = "customer list" }, File(null, null, "c.csv", "Customer List")));
        Assert.Equal([FileEventKind.Arrived, FileEventKind.Arrived, FileEventKind.Arrived, FileEventKind.Changed, FileEventKind.Changed, FileEventKind.Missing],
            new[] { "uploaded", "found", "returned", "replaced", "modified", "missing" }.Select(a => FileEventInfo.KindOf(a)!.Value));
        Assert.Null(FileEventInfo.KindOf("renamed"));
    }

    [Theory]
    [InlineData("*.csv", "orders.CSV", true)]
    [InlineData("orders-??.xlsx", "orders-07.xlsx", true)]
    [InlineData("*.csv", "orders.csv.bak", false)]
    [InlineData("report.pdf", "report.pdf", true)]
    public void File_names_match_their_pattern(string pattern, string name, bool matches)
        => Assert.Equal(matches, AutomationEvents.Matches(pattern, name));
}
