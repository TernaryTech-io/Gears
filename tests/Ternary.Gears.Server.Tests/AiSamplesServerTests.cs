using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Ternary.Gears.Ai;
using Ternary.Gears.Core.Tests;
using Ternary.Gears.Licensing;
using static Ternary.Gears.Core.Tests.FakeAiProvider;
using static Ternary.Gears.Server.Tests.GearsApp;

namespace Ternary.Gears.Server.Tests;

/// <summary>
/// AI-Studio-Plan step 5, through the running server: an AI turn makes a dataset, two models, their
/// sample data and a page; the build loads the samples into Development, linked (a job's customer
/// and status), and the page reads them. Samples changed by the next turn load in place of those
/// before, at a build with no model changes. Real builds; needs the package feed. Minutes.
/// </summary>
[Trait("Category", "Integration")]
public class AiSamplesServerTests
{
    private const string Dataset = """{ "dataset": { "name": "JobStatus", "values": [ { "value": "open", "display": "Open" }, { "value": "done", "display": "Done" } ] } }""";
    private const string Customer = """{ "model": { "name": "Customer", "properties": [ { "name": "Name", "type": "String", "required": true, "maxLength": 100 } ] } }""";
    private const string Job = """
        { "model": { "name": "Job", "properties": [ { "name": "Title", "type": "String", "required": true, "maxLength": 200 }, { "name": "Due", "type": "Date", "nullable": true } ],
          "relations": [ { "name": "Customer", "kind": "HasOne", "target": "Customer" }, { "name": "Status", "kind": "HasOne", "target": "JobStatus" } ] } }
        """;
    private const string Customers = """{ "model": "Customer", "records": [ { "ref": "acme", "Name": "Acme Plumbing" }, { "ref": "birch", "Name": "Birch & Co" } ] }""";
    private const string Jobs = """
        { "model": "Job", "records": [
          { "Title": "Fix the boiler", "Due": "2026-12-03", "Customer": "acme", "Status": "open" },
          { "Title": "Fit a sink", "Customer": "birch", "Status": "done" },
          { "Title": "Bleed the radiators", "Customer": "acme", "Status": "open" } ] }
        """;
    private const string JobsPage = """
        { "page": { "name": "Jobs", "data": [ { "name": "jobs", "model": "Job", "filters": [] } ],
          "components": [ { "type": "table", "name": "jobsTable", "layout": { "x": 0, "y": 0, "w": 12, "h": 40 }, "props": { "data": { "item": "jobs", "pageSize": 25 } } } ] } }
        """;

    [Fact]
    public async Task Samples_load_at_the_build_linked_and_a_later_turns_replace_them()
    {
        Assert.SkipUnless(Directory.Exists(Path.Combine(GearsRoot, "artifacts", "packages")) || Environment.GetEnvironmentVariable("GEARS_PACKAGE_FEED") is { Length: > 0 },
            "Run build/pack-local.ps1 first.");
        var provider = new FakeAiProvider(
            new Tool("save_dataset", Dataset), new Tool("save_model", Customer), new Tool("save_model", Job),
            new Tool("save_samples", Customers), new Tool("save_samples", Jobs), new Tool("save_page", JobsPage),
            new Text("Customers, jobs with a status, and a page of jobs, with some samples to try."));
        using var app = new GearsApp(Edition.Enterprise, services => services.AddHttpClient(GearsAi.ClientName).ConfigurePrimaryHttpMessageHandler(() => provider));
        var owner = await app.ActivateAsync();
        var id = (await Ok<JsonElement>(await owner.PostAsJsonAsync("/api/projects", new { name = "Field Desk", provider = "SqlLite" }, Json))).GetProperty("id").GetString()!;
        await Ok<JsonElement>(await owner.PutAsJsonAsync("/api/ai/settings", new { enabled = true, protocol = "Messages", apiKey = "sk-ant-test", model = "claude-opus-5-5", access = "Builders" }, Json));

        async Task<List<JsonElement>> TurnAsync(string message)
        {
            var response = await owner.PostAsJsonAsync($"/api/projects/{id}/ai/chat", new { place = "scaffold", message }, Json);
            var events = (await response.Content.ReadAsStringAsync()).Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(l => JsonDocument.Parse(l).RootElement).ToList();
            Assert.True(events.Any(e => e.GetProperty("type").GetString() == "saved"), string.Join("\n", events));
            return events;
        }
        await TurnAsync("A field desk: customers and their jobs, with samples.");
        var samples = await Ok<JsonElement>(await owner.GetAsync($"/api/projects/{id}/samples"));
        Assert.Equal(["Customer", "Job"], samples.GetProperty("models").EnumerateArray().Select(m => m.GetProperty("model").GetString()));
        Assert.False(samples.GetProperty("current").GetBoolean());

        // The build makes the tables and loads the samples.
        var build = await RunSucceedsAsync(owner, id, await Ok<JsonElement>(await owner.PostAsJsonAsync($"/api/projects/{id}/build", new { confirmed = true }, Json)));
        Assert.Contains("Loaded the sample data: 2 Customer, 3 Job.", build.GetProperty("log").GetString());
        samples = await Ok<JsonElement>(await owner.GetAsync($"/api/projects/{id}/samples"));
        Assert.True(samples.GetProperty("current").GetBoolean());
        Assert.Equal(5, samples.GetProperty("loadedRecords").GetInt32());

        // The page reads them, each job linked to its customer and status.
        var data = $"/api/projects/{id}/environments/development/page-data";
        async Task<JsonElement> JobsAsync() => await Ok<JsonElement>(await owner.PostAsJsonAsync(data, new { page = "Jobs", item = "jobs", skip = 0, take = 25 }, Json));
        static List<string?> Column(JsonElement result, string name)
        {
            var index = result.GetProperty("columns").EnumerateArray().Select(c => c.GetProperty("name").GetString()).ToList().IndexOf(name);
            Assert.True(index >= 0, $"No column {name}.");
            return [.. result.GetProperty("rows").EnumerateArray().Select(r => r[index].ValueKind == JsonValueKind.Null ? null : r[index].ToString())];
        }
        var jobs = await JobsAsync();
        Assert.Equal(["Bleed the radiators", "Fit a sink", "Fix the boiler"], Column(jobs, "Title").Order());
        Assert.All(Column(jobs, "CustomerId"), key => Assert.False(string.IsNullOrEmpty(key)));
        Assert.All(Column(jobs, "StatusId"), key => Assert.False(string.IsNullOrEmpty(key)));
        Assert.Equal(2, Column(jobs, "CustomerId").Distinct().Count());

        // The next turn changes the jobs' samples: a build with no model changes loads them in place of the three.
        provider.Then(new Tool("save_samples", """{ "model": "Job", "records": [ { "Title": "Service the van", "Customer": "birch", "Status": "open" } ] }"""),
            new Text("One job now."));
        await TurnAsync("Just one job, please.");
        build = await RunSucceedsAsync(owner, id, await Ok<JsonElement>(await owner.PostAsJsonAsync($"/api/projects/{id}/build", new { confirmed = false }, Json)));
        Assert.Contains("Loaded the sample data: 2 Customer, 1 Job, in place of 5 loaded before.", build.GetProperty("log").GetString());
        Assert.Equal(["Service the van"], Column(await JobsAsync(), "Title"));

        // Load now does it again, on asking: the same records, fresh.
        var loaded = await Ok<JsonElement>(await owner.PostAsync($"/api/projects/{id}/samples/load", null));
        Assert.Equal("2 Customer, 1 Job, in place of 3 loaded before", loaded.GetProperty("summary").GetString());
        Assert.Single(Column(await JobsAsync(), "Title"));
    }
}
