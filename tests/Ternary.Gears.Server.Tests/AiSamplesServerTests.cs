using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using Ternary.Gears.Ai;
using Ternary.Gears.Core.Tests;
using Ternary.Gears.Licensing;
using Ternary.Gears.Records;
using Ternary.Gears.Workspaces;
using static Ternary.Gears.Core.Tests.FakeAiProvider;
using static Ternary.Gears.Server.Tests.GearsApp;

namespace Ternary.Gears.Server.Tests;

/// <summary>
/// AI-Studio-Plan step 5, through the running server: an AI turn makes a dataset, two models, their
/// sample data and a page; the build loads the samples into Development, linked (a job's customer
/// and status), and the page reads them. Samples changed by the next turn load in place of those
/// before, at a build with no model changes; records the builder made that point at samples keep
/// them, and a sample they use is kept, not a failure. Real builds; needs the package feed. Minutes.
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
        { "page": { "name": "Jobs", "data": [ { "name": "jobs", "model": "Job" } ],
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

        // Dataset filters by value (AI-Build-Quality-Plan step 1): StatusId takes the dataset's values (or display
        // values, in any case), which Gears turns into this database's records; a record's id still works.
        // The filter is the page's (a component's, as the page sends it); the item reads the model whole.
        async Task<List<string?>> TitlesWhereAsync(object condition)
            => [.. Column(await Ok<JsonElement>(await owner.PostAsJsonAsync(data, new
            {
                definition = new { id = "d-where", name = "where", model = "Job" }, skip = 0, take = 25,
                filter = new { kind = "group", logic = "And", children = new[] { condition } }
            }, Json)), "Title").Order()];
        Assert.Equal(["Bleed the radiators", "Fix the boiler"], await TitlesWhereAsync(new { kind = "condition", field = "StatusId", @operator = "Equals", value = "open" }));
        Assert.Equal(["Fit a sink"], await TitlesWhereAsync(new { kind = "condition", field = "StatusId", @operator = "Equals", value = "DONE" }));
        Assert.Equal(["Fit a sink"], await TitlesWhereAsync(new { kind = "condition", field = "StatusId", @operator = "NotEquals", value = "open" }));
        Assert.Equal(3, (await TitlesWhereAsync(new { kind = "condition", field = "StatusId", @operator = "In", values = new[] { "open", "Done" } })).Count);
        Assert.Empty(await TitlesWhereAsync(new { kind = "condition", field = "StatusId", @operator = "Equals", value = "closed" }));
        var doneId = Column(jobs, "StatusId")[Column(jobs, "Title").IndexOf("Fit a sink")];
        Assert.Equal(["Fit a sink"], await TitlesWhereAsync(new { kind = "condition", field = "StatusId", @operator = "Equals", value = doneId }));
        // The Query Builder's (and a saved query's) filters too.
        var run = await Ok<JsonElement>(await owner.PostAsJsonAsync($"/api/projects/{id}/query/run", new
        {
            source = "Job", filter = new { kind = "group", logic = "And", children = new object[] { new { kind = "condition", field = "StatusId", @operator = "Equals", value = "done" } } }
        }, Json));
        Assert.Equal(1, run.GetProperty("result").GetProperty("rows").GetArrayLength());
        // The Page Builder lists the dataset's values for the field.
        var schema = await Ok<JsonElement>(await owner.GetAsync($"/api/projects/{id}/page-builder/data"));
        var status = schema.GetProperty("sources")[0].GetProperty("models").EnumerateArray().Single(m => m.GetProperty("name").GetString() == "Job")
            .GetProperty("fields").EnumerateArray().Single(f => f.GetProperty("name").GetString() == "StatusId").GetProperty("relation");
        Assert.Equal([("open", "Open"), ("done", "Done")],
            status.GetProperty("values").EnumerateArray().Select(v => (v.GetProperty("key").GetString(), v.GetProperty("name").GetString())));
        // A form's choices for it carry each value's data value too, so a form given "open" saves its record's key.
        var choices = await Ok<JsonElement>(await owner.PostAsJsonAsync($"/api/projects/{id}/environments/development/page-data/choices", new { model = "Job", field = "StatusId" }, Json));
        Assert.Equal([("Done", "done"), ("Open", "open")],
            choices.GetProperty("choices").EnumerateArray().Select(c => (c.GetProperty("name").GetString(), c.GetProperty("value").GetString())));
        Assert.Equal(doneId, choices.GetProperty("choices")[0].GetProperty("key").GetString());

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

        // The builder adds jobs of their own, for Acme and for Birch: samples they point at.
        await using (var connection = new SqliteConnection(Connection(app, id)))
        {
            await connection.OpenAsync();
            await using var command = connection.CreateCommand();
            command.CommandText = """
                CREATE TEMP TABLE mine AS SELECT * FROM "Job" WHERE "Title" = 'Service the van';
                INSERT INTO mine SELECT * FROM mine;
                UPDATE mine SET "Id" = randomblob(12), "Title" = 'Unblock the drain', "CustomerId" = (SELECT "Id" FROM "Customer" WHERE "Name" = 'Acme Plumbing') WHERE rowid = 1;
                UPDATE mine SET "Id" = randomblob(12), "Title" = 'Paint the hall' WHERE rowid = 2;
                INSERT INTO "Job" SELECT * FROM mine;
                """;
            await command.ExecuteNonQueryAsync();
        }
        var builders = await JobsAsync();
        string? CustomerOf(JsonElement result, string title) => Column(result, "CustomerId")[Column(result, "Title").IndexOf(title)];
        var (acme, birch) = (CustomerOf(builders, "Unblock the drain"), CustomerOf(builders, "Paint the hall"));
        Assert.NotEqual(acme, birch);

        // The next turn renames Birch, drops Acme and adds Cedar: Birch is updated in place, so the builder's job
        // keeps it; Acme, which a job of theirs uses, stays as theirs instead of failing the load.
        provider.Then(new Tool("save_samples", """{ "model": "Customer", "records": [ { "ref": "birch", "Name": "Birch & Sons" }, { "ref": "cedar", "Name": "Cedar Ltd" } ] }"""),
            new Text("Birch renamed, Cedar added."));
        await TurnAsync("Rename Birch, swap Acme for Cedar.");
        build = await RunSucceedsAsync(owner, id, await Ok<JsonElement>(await owner.PostAsJsonAsync($"/api/projects/{id}/build", new { confirmed = false }, Json)));
        Assert.Contains("Loaded the sample data: 2 Customer, 1 Job, in place of 2 loaded before; kept 1 Customer loaded before, which other records use: they're no longer samples.",
            build.GetProperty("log").GetString());
        jobs = await JobsAsync();
        Assert.Equal(["Paint the hall", "Service the van", "Unblock the drain"], Column(jobs, "Title").Order());
        Assert.Equal(acme, CustomerOf(jobs, "Unblock the drain"));
        Assert.Equal(birch, CustomerOf(jobs, "Paint the hall"));
        Assert.Equal(birch, CustomerOf(jobs, "Service the van"));
        var customers = await Ok<JsonElement>(await owner.PostAsJsonAsync(data, new { definition = new { id = "d-customers", name = "customers", model = "Customer" }, skip = 0, take = 25 }, Json));
        Assert.Equal(["Acme Plumbing", "Birch & Sons", "Cedar Ltd"], Column(customers, "Name").Order());

        // Acme is the builder's now: loading again leaves it be.
        loaded = await Ok<JsonElement>(await owner.PostAsync($"/api/projects/{id}/samples/load", null));
        Assert.Equal("2 Customer, 1 Job, in place of 3 loaded before", loaded.GetProperty("summary").GetString());
        Assert.Equal(3, Column(await JobsAsync(), "Title").Count);
    }

    private static string Connection(GearsApp app, string id)
    {
        using var scope = app.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<Ternary.Data.IDataSourceProvider<IGearsRecord, Ternary.Data.Key>>();
        var project = db.Find<GearsProject>(q => q.ToList()).Single(p => p.Id.ToString() == id);
        return scope.ServiceProvider.GetRequiredService<EnvironmentService>().ConnectionString(project, EnvironmentSlug.Development)!;
    }
}
