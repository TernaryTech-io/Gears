using System.Net.Http.Json;
using System.Text.Json;
using Ternary.Gears.Licensing;
using static Ternary.Gears.Server.Tests.GearsApp;

namespace Ternary.Gears.Server.Tests;

/// <summary>
/// Related-Records-Plan step 6: record('Model', key) in a workflow's {{ }} fields reads the
/// environment's records by key as the step runs: a Set step greets the customer whose key the run
/// starts with, and gives null for a key there isn't. Real builds; needs the local package feed.
/// </summary>
[Trait("Category", "Integration")]
public class RecordInWorkflowTests
{
    [Fact]
    public async Task A_workflow_step_reads_a_record_by_key()
    {
        Assert.SkipUnless(Directory.Exists(PackageFeed) && Directory.EnumerateFiles(PackageFeed, "Ternary.Gears.Core.*.nupkg").Any(),
            "No Ternary.Gears.Core in the package feed: run build/pack-local.ps1 (or set GEARS_PACKAGE_FEED).");
        using var app = new GearsApp(Edition.Enterprise);
        var owner = await app.ActivateAsync();
        var id = (await Ok<JsonElement>(await owner.PostAsJsonAsync("/api/projects", new { name = "Record Flow", provider = "SqlLite" }, Json))).GetProperty("id").GetString()!;
        await SaveModelAsync(owner, id, new
        {
            models = new[] { new { name = "Customer", properties = new object[] { new { name = "Name", type = "String", maxLength = 50, required = true } } } }
        });
        await Ok<JsonElement>(await owner.PostAsJsonAsync($"/api/projects/{id}/query/raw", new
        {
            text = "INSERT INTO \"Customer\" (\"Id\", \"Name\", \"Version\") VALUES (X'0a0000000000000000000000', 'Ada', '1')", allowWrites = true
        }, Json));

        var workflow = new
        {
            name = "greet",
            nodes = new object[]
            {
                new { id = "start", type = "ManualTrigger", settings = new { } },
                new { id = "set", type = "SetValues", settings = (object)new { values = new[]
                {
                    new { name = "greeting", value = "Hello {{ record('Customer', customerId).Name }}" },
                    new { name = "nobody", value = "{{ record('Customer', '0b0000000000000000000000') ?? 'none' }}" }
                } } }
            },
            connections = new[] { new { from = "start", output = "Success", to = "set" } }
        };
        var ran = await Ok<JsonElement>(await owner.PostAsJsonAsync($"/api/projects/{id}/workflows/run",
            new { workflow, values = new { customerId = "0a0000000000000000000000" } }, Json));
        Assert.Equal("Completed", ran.GetProperty("status").GetString());
        var trace = ran.GetProperty("trace").GetRawText();
        Assert.Contains("Hello Ada", trace);
        Assert.Contains("\"nobody\":\"none\"", trace);
    }
}
