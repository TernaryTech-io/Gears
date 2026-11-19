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

    [Theory]
    [InlineData("*.csv", "orders.CSV", true)]
    [InlineData("orders-??.xlsx", "orders-07.xlsx", true)]
    [InlineData("*.csv", "orders.csv.bak", false)]
    [InlineData("report.pdf", "report.pdf", true)]
    public void File_names_match_their_pattern(string pattern, string name, bool matches)
        => Assert.Equal(matches, AutomationEvents.Matches(pattern, name));
}
