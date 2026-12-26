using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Gears.Licensing;
using static Gears.Server.Tests.GearsApp;

namespace Gears.Server.Tests;

/// <summary>
/// Search-Plan SR1's exit: the database search of an environment's records and files, on SQLite.
/// <list type="bullet">
/// <item>Text finds records of two models and files by name, in one request.</item>
/// <item>On Invoices, "vendor contains Acme, status is Paid, invoice date after 2026-01-01" finds
/// exactly the matching invoices.</item>
/// <item>A file search by tag finds exactly the tagged files; by metadata, by a property's value;
/// by linked record, the files linked to a Customer whose name is Acme Corp.</item>
/// <item>Model access: without Read, or with Read but not Search, a model gives no hits (and
/// refuses a search that names it), though its records still list; a Viewer role grant lets
/// every Viewer search, and doesn't reach Editors. A file category someone can't see gives
/// none of its files.</item>
/// <item>The app's API searches a model too (<c>POST …/{model}/search</c>), checked the same way.</item>
/// </list>
/// </summary>
public class SearchTests
{
    private const string Customers = "Name;City\nAcme Corp;Austin\nBold Ltd;Boston\n";
    private const string Invoices = "Number;Vendor;Status;InvoiceDate\nINV-1;Acme Corp;Paid;2026-02-15\nINV-2;Acme Corp;Open;2026-03-01\nINV-3;Acme Corp;Paid;2025-12-20\nINV-4;Bold Ltd;Paid;2026-04-01\n";

    private static object Where(params object[] conditions) => new { logic = "And", children = conditions };

    private static object Condition(string field, string op, string? value = null) => new { kind = "condition", field, @operator = op, value };

    [Fact]
    public async Task Records_and_files_are_found_as_their_access_allows()
    {
        using var app = new GearsApp(Edition.Enterprise);
        var owner = await app.ActivateAsync();
        var id = (await Ok<JsonElement>(await owner.PostAsJsonAsync("/api/projects", new { name = "Shop", provider = "Sqlite" }, Json))).GetProperty("id").GetString()!;
        var env = $"/api/projects/{id}/environments/development";
        await Ok<JsonElement>(await owner.PutAsync($"{env}/data-source-files/Customers?fileName=customers.csv", new ByteArrayContent(Encoding.UTF8.GetBytes(Customers))));
        await Ok<JsonElement>(await owner.PutAsync($"{env}/data-source-files/Invoices?fileName=invoices.csv", new ByteArrayContent(Encoding.UTF8.GetBytes(Invoices))));
        await SaveFileCategoriesAsync(owner, id, "Legal");
        object Text(string name, int? column, int length = 100) => new { name, type = "String", maxLength = length, column };
        object[] CustomerFields(bool columns) => [Text("Name", columns ? 0 : null), Text("City", columns ? 1 : null)];
        object[] InvoiceFields(bool columns) =>
        [
            Text("Number", columns ? 0 : null, 20), Text("Vendor", columns ? 1 : null), Text("Status", columns ? 2 : null, 20),
            new { name = "InvoiceDate", type = "Date", column = columns ? 3 : (int?)null }
        ];
        await SaveModelAsync(owner, id, new
        {
            models = new object[]
            {
                new { name = "Customer", properties = CustomerFields(false) },
                new { name = "Invoice", properties = InvoiceFields(false) },
                new { name = "CustomerRow", source = "Customers", projectModel = "Customer", properties = CustomerFields(true) },
                new { name = "InvoiceRow", source = "Invoices", projectModel = "Invoice", properties = InvoiceFields(true) },
                new { name = "Contract", fileType = true, fileCategory = "Legal", properties = new object[] { new { name = "Counterparty", type = "String", maxLength = 100, nullable = true } } }
            },
            dataSources = new[]
            {
                new { name = "Customers", kind = "Csv", csv = new { separator = ";" }, fileName = "customers.csv" },
                new { name = "Invoices", kind = "Csv", csv = new { separator = ";" }, fileName = "invoices.csv" }
            }
        });
        foreach (var (source, model) in new[] { ("Customers", "CustomerRow"), ("Invoices", "InvoiceRow") })
            await Ok<JsonElement>(await owner.PostAsJsonAsync($"/api/projects/{id}/workflows/run", new
            {
                workflow = new
                {
                    name = "import",
                    nodes = new object[]
                    {
                        new { id = "start", type = "ManualTrigger" },
                        new { id = "read", type = "DataSource", settings = (object)new { source, models = new[] { model } } }
                    },
                    connections = new[] { new { from = "start", output = "Success", to = "read" } }
                }
            }, Json));
        var customers = (await Ok<JsonElement>(await owner.PostAsJsonAsync($"/api/projects/{id}/query/run", new { source = "Customer", columns = new[] { "Name", "Id" } }, Json)))
            .GetProperty("result").GetProperty("rows").EnumerateArray().ToDictionary(r => r[0].GetString()!, r => r[1].GetString()!);

        // Files: tagged, linked to customers, and one a Contract (Legal).
        var files = $"{env}/files";
        async Task<string> Upload(string name, string tags) => (await Ok<JsonElement>(await owner.PostAsync($"{files}?fileName={name}&tags={tags}",
            new ByteArrayContent(Encoding.UTF8.GetBytes(name))))).GetProperty("id").GetString()!;
        var contract = await Upload("acme-contract.pdf", "contract");
        var invoice = await Upload("invoice-1.pdf", "invoice,Paid");
        var plural = await Upload("invoices-2026.pdf", "invoices");
        await Upload("memo.txt", "");
        await Ok<JsonElement>(await owner.PutAsJsonAsync($"{files}/{contract}/type", new { type = "Contract", values = new { counterparty = "Acme" } }, Json));
        foreach (var (file, customer) in new[] { (contract, "Acme Corp"), (invoice, "Acme Corp"), (plural, "Bold Ltd") })
            await Ok<JsonElement>(await owner.PostAsJsonAsync($"{files}/{file}/links", new { model = "Customer", record = customers[customer] }, Json));

        var search = $"{env}/search";
        async Task<JsonElement> Search(HttpClient client, object request) => await Ok<JsonElement>(await client.PostAsJsonAsync(search, request, Json));
        static List<string> Titles(JsonElement result, string model)
            => [.. result.GetProperty("groups").EnumerateArray().Where(g => g.GetProperty("model").GetString() == model)
                .SelectMany(g => g.GetProperty("hits").EnumerateArray()).Select(h => h.GetProperty("title").GetString()!).Order(StringComparer.Ordinal)];
        static List<string> Models(JsonElement result) => [.. result.GetProperty("groups").EnumerateArray().Select(g => g.GetProperty("model").GetString()!)];

        // Text: records of two models and the files, in one request; each word in a text field.
        var acme = await Search(owner, new { text = "acme" });
        Assert.Equal("Database", acme.GetProperty("provider").GetString());
        Assert.Equal(["Contract", "Customer", "Invoice", "Files"], Models(acme));
        Assert.Equal(["Acme Corp"], Titles(acme, "Customer"));
        Assert.Equal(["INV-1", "INV-2", "INV-3"], Titles(acme, "Invoice"));
        Assert.Equal(["acme-contract.pdf"], Titles(acme, "Files"));
        Assert.Equal(["Acme Corp"], Titles(await Search(owner, new { text = "corp AUSTIN" }), "Customer"));
        await Problem(await owner.PostAsJsonAsync(search, new { text = " " }, Json), 400, "validation");

        // The form's schema (SR2): each model with the fields a criterion can name, then the files.
        var schema = await Ok<JsonElement>(await owner.GetAsync($"{search}/schema"));
        JsonElement ModelOf(JsonElement all, string name) => all.GetProperty("models").EnumerateArray().Single(m => m.GetProperty("name").GetString() == name);
        Assert.Equal(["Contract", "Customer", "Invoice", "CustomerRow", "InvoiceRow", "Files"],
            schema.GetProperty("models").EnumerateArray().Select(m => m.GetProperty("name").GetString()));
        var invoiceFields = ModelOf(schema, "Invoice").GetProperty("fields").EnumerateArray().ToList();
        Assert.Equal(["Number", "Vendor", "Status", "InvoiceDate"], invoiceFields.Select(f => f.GetProperty("name").GetString()));
        Assert.Equal("Invoice Date", invoiceFields[3].GetProperty("label").GetString());
        Assert.Contains("GreaterThan", invoiceFields[3].GetProperty("operators").EnumerateArray().Select(o => o.GetString()));
        var fileSchema = ModelOf(schema, "Files");
        Assert.Equal(["Contract", "Customer", "Invoice"], fileSchema.GetProperty("linkable").EnumerateArray().Select(m => m.GetString()));
        var fileFields = fileSchema.GetProperty("fields").EnumerateArray().ToDictionary(f => f.GetProperty("name").GetString()!);
        Assert.Equal("tags", fileFields["Tags"].GetProperty("special").GetString());
        Assert.Equal("metadata", fileFields["Metadata"].GetProperty("special").GetString());
        Assert.Equal(["Unclassified", "Contract"], fileFields["FileType"].GetProperty("choices").EnumerateArray().Select(c => c.GetProperty("key").GetString()));

        // Search settings: Invoice's text only in its Number, titled by Vendor; Customer left out.
        var settings = $"/api/projects/{id}/search-settings";
        Assert.Contains("Vendor", (await Ok<JsonElement>(await owner.GetAsync(settings))).GetProperty("models").EnumerateArray()
            .Single(m => m.GetProperty("name").GetString() == "Invoice").GetProperty("textFields").EnumerateArray().Select(f => f.GetString()));
        await Problem(await owner.PutAsJsonAsync(settings, new { models = new Dictionary<string, object> { ["Invoice"] = new { fields = new[] { "InvoiceDate" } } } }, Json), 400, "validation");
        // Facets (SR5): a text, yes or no, or whole-number field, or a dataset; not an amount or a date.
        Assert.Equal(["Number", "Vendor", "Status"], (await Ok<JsonElement>(await owner.GetAsync(settings))).GetProperty("models").EnumerateArray()
            .Single(m => m.GetProperty("name").GetString() == "Invoice").GetProperty("facetable").EnumerateArray().Select(f => f.GetString()));
        await Problem(await owner.PutAsJsonAsync(settings, new { models = new Dictionary<string, object> { ["Invoice"] = new { facets = new[] { "Amount" } } } }, Json), 400, "validation");
        var tuned = await Ok<JsonElement>(await owner.PutAsJsonAsync(settings, new
        {
            models = new Dictionary<string, object> { ["Invoice"] = new { fields = new[] { "Number" }, title = "Vendor", searchable = true }, ["Customer"] = new { searchable = false } }
        }, Json));
        // Kept in is the default, so it isn't saved.
        Assert.Equal(JsonValueKind.Null, tuned.GetProperty("settings").GetProperty("models").GetProperty("Invoice").GetProperty("searchable").ValueKind);
        var narrowed = await Search(owner, new { text = "acme" });
        Assert.DoesNotContain("Customer", Models(narrowed));
        Assert.Empty(Titles(narrowed, "Invoice"));
        // Each word in one of its text fields: only INV-1 has both; its title is its Vendor now.
        Assert.Equal(["Acme Corp"], Titles(await Search(owner, new { text = "INV-1 INV" }), "Invoice"));
        Assert.DoesNotContain("Customer", (await Ok<JsonElement>(await owner.GetAsync($"{search}/schema"))).GetProperty("models").EnumerateArray()
            .Select(m => m.GetProperty("name").GetString()));
        await Problem(await owner.PostAsJsonAsync(search, new { targets = new[] { new { model = "Customer" } } }, Json), 400, "validation");
        await Ok<JsonElement>(await owner.PutAsJsonAsync(settings, new { models = new Dictionary<string, object>() }, Json));

        // The Invoices search: criteria on a model's properties, each with a comparison that suits its type.
        object PaidAcme2026 = new
        {
            targets = new[]
            {
                new
                {
                    model = "Invoice",
                    filter = Where(Condition("Vendor", "Contains", "Acme"), Condition("Status", "Equals", "Paid"), Condition("InvoiceDate", "GreaterThan", "2026-01-01"))
                }
            }
        };
        var paid = await Search(owner, PaidAcme2026);
        Assert.Equal(["INV-1"], Titles(paid, "Invoice"));
        var group = paid.GetProperty("groups")[0];
        Assert.Equal(1, group.GetProperty("total").GetInt32());
        Assert.Equal("Number", group.GetProperty("titleField").GetString());
        Assert.Equal("Acme Corp", group.GetProperty("hits")[0].GetProperty("values").GetProperty("Vendor").GetString());

        // Files by tag, exactly: "invoice" isn't "invoices"; tags come back as a list.
        object Files(object? filter = null, object[]? linked = null) => new { targets = new[] { new { model = "Files", filter, linked } } };
        var tagged = await Search(owner, Files(Where(Condition("Tags", "Equals", "INVOICE"))));
        Assert.Equal(["invoice-1.pdf"], Titles(tagged, "Files"));
        Assert.Equal(["invoice", "Paid"], tagged.GetProperty("groups")[0].GetProperty("hits")[0].GetProperty("values").GetProperty("Tags").EnumerateArray().Select(t => t.GetString()));
        // By a metadata property: a data source's file is marked with its data source.
        Assert.Equal(["invoices.csv"], Titles(await Search(owner, Files(Where(Condition("Metadata.gears.dataSource", "Equals", "Invoices")))), "Files"));
        Assert.Equal(["invoices.csv"], Titles(await Search(owner, Files(Where(Condition("Metadata.gears.dataSource", "Contains", "voice")))), "Files"));
        // By linked record: invoices linked to a Customer whose name is Acme Corp.
        var linked = new[] { new { model = "Customer", filter = Where(Condition("Name", "Equals", "Acme Corp")) } };
        Assert.Equal(["acme-contract.pdf", "invoice-1.pdf"], Titles(await Search(owner, Files(null, linked)), "Files"));
        Assert.Equal(["invoice-1.pdf"], Titles(await Search(owner, Files(Where(Condition("Tags", "Contains", "invoice")), linked)), "Files"));
        Assert.Empty(Titles(await Search(owner, Files(Where(Condition("Tags", "Equals", "contract")),
            [new { model = "Customer", filter = Where(Condition("Name", "Equals", "Bold Ltd")) }])), "Files"));
        // Deleted files aren't found.
        await Ok<JsonElement>(await owner.DeleteAsync($"{files}/{plural}"));
        Assert.Empty(Titles(await Search(owner, Files(Where(Condition("Tags", "Equals", "invoices")))), "Files"));
        // What a search can't take.
        await Problem(await owner.PostAsJsonAsync(search, new { targets = new[] { new { model = "Gone" } } }, Json), 404, "not_found");
        await Problem(await owner.PostAsJsonAsync(search, Files(Where(Condition("Tags", "GreaterThan", "a"))), Json), 400, "validation");
        await Problem(await owner.PostAsJsonAsync(search, new { targets = new[] { new { model = "Invoice", linked } } }, Json), 400, "validation");

        // Model access: Finance reads invoices but doesn't search them; every Viewer reads and searches customers.
        var editor = await MemberAsync(app, owner, id, "editor@example.com", "Editor");
        var outsider = await MemberAsync(app, owner, id, "outsider@example.com", "Editor");
        var viewer = await MemberAsync(app, owner, id, "viewer@example.com", "Viewer");
        var members = (await Ok<JsonElement>(await owner.GetAsync($"/api/projects/{id}/members"))).EnumerateArray()
            .ToDictionary(m => m.GetProperty("email").GetString()!, m => m.GetProperty("userId").GetString()!);
        await GroupAsync(owner, "Finance", members["editor@example.com"]);
        await Ok<JsonElement>(await owner.PutAsJsonAsync($"/api/projects/{id}/model-access", new
        {
            models = new Dictionary<string, object> { ["Invoice"] = new Dictionary<string, object> { ["Finance"] = new { read = true, search = false } } },
            roles = new Dictionary<string, object> { ["Customer"] = new Dictionary<string, object> { ["viewer"] = new { read = true } } }
        }, Json));
        var saved = await Ok<JsonElement>(await owner.GetAsync($"/api/projects/{id}/model-access"));
        Assert.True(saved.GetProperty("access").GetProperty("roles").GetProperty("Customer").GetProperty("Viewer").GetProperty("read").GetBoolean());
        // Read but not Search: the records list, a search doesn't find them.
        await Ok<JsonElement>(await editor.PostAsJsonAsync($"/api/projects/{id}/query/run", new { source = "Invoice" }, Json));
        Assert.DoesNotContain("Invoice", Models(await Search(editor, new { text = "acme" })));
        await Problem(await editor.PostAsJsonAsync(search, PaidAcme2026, Json), 403, "forbidden");
        // No grant: neither model; a named one is refused.
        var outside = await Search(outsider, new { text = "acme" });
        Assert.DoesNotContain("Invoice", Models(outside));
        Assert.DoesNotContain("Customer", Models(outside));
        await Problem(await outsider.PostAsJsonAsync(search, PaidAcme2026, Json), 403, "forbidden");
        // The Viewer role grant: every Viewer, no group needed.
        var viewed = await Search(viewer, new { text = "acme" });
        Assert.Equal(["Acme Corp"], Titles(viewed, "Customer"));
        Assert.DoesNotContain("Invoice", Models(viewed));
        var viewerSchema = (await Ok<JsonElement>(await viewer.GetAsync($"{search}/schema"))).GetProperty("models").EnumerateArray()
            .Select(m => m.GetProperty("name").GetString()).ToList();
        Assert.Contains("Customer", viewerSchema);
        Assert.DoesNotContain("Invoice", viewerSchema);
        // Files linked to customers need searching Customer too.
        Assert.Equal(["acme-contract.pdf", "invoice-1.pdf"], Titles(await Search(viewer, Files(null, linked)), "Files"));
        await Problem(await outsider.PostAsJsonAsync(search, Files(null, linked), Json), 403, "forbidden");

        // A file category someone can't see: Legal is only Finance's, so its Contract isn't found by anyone else below Builder.
        await Ok<JsonElement>(await owner.PutAsJsonAsync($"{env}/file-grants/Legal", new
        {
            grants = new[] { new { grantee = "Finance", kind = "Group", permissions = new { see = true, add = false, change = false, move = false, delete = false, manageHolds = false } } }
        }, Json));
        Assert.Equal(["acme-contract.pdf"], Titles(await Search(editor, new { text = "acme" }), "Files"));
        Assert.Empty(Titles(await Search(outsider, new { text = "acme" }), "Files"));
        Assert.Equal(["acme-contract.pdf"], Titles(await Search(owner, new { text = "acme" }), "Files"));

        // The app's API searches a model as the search does: Gears answers it, checked the same way.
        var api = $"/apps/{id}/development/api/shop/invoice/search";
        var byApp = await Ok<JsonElement>(await owner.PostAsJsonAsync(api, new { text = "acme", filter = Where(Condition("Status", "Equals", "Paid")) }, Json));
        Assert.Equal(2, byApp.GetProperty("total").GetInt32());
        Assert.Equal(["INV-1", "INV-3"], byApp.GetProperty("hits").EnumerateArray().Select(h => h.GetProperty("title").GetString()).Order(StringComparer.Ordinal));
        await Problem(await editor.PostAsJsonAsync(api, new { text = "acme" }, Json), 403, "forbidden");
        Assert.Equal(1, (await Ok<JsonElement>(await viewer.PostAsJsonAsync($"/apps/{id}/development/api/shop/customer/search", new { text = "acme" }, Json)))
            .GetProperty("total").GetInt32());
    }
}

/// <summary>
/// Search-Plan SR3 on the server's side: once an environment has a search pipeline (made from the
/// Set up search template), the records a workflow writes are queued for it, by their model's
/// class name and ids; before, nothing is. With no Worker running, the Search changes trigger
/// starts nothing, and the changes wait.
/// </summary>
public class SearchQueueTests
{
    private const string Customers = "Name;City\nAcme Corp;Austin\nBold Ltd;Boston\n";

    [Fact]
    public async Task Writes_are_queued_once_there_is_a_search_pipeline_and_wait_for_the_Worker()
    {
        using var app = new GearsApp(Edition.Enterprise);
        var owner = await app.ActivateAsync();
        var id = (await Ok<JsonElement>(await owner.PostAsJsonAsync("/api/projects", new { name = "Queue", provider = "Sqlite" }, Json))).GetProperty("id").GetString()!;
        var env = $"/api/projects/{id}/environments/development";
        await Ok<JsonElement>(await owner.PutAsync($"{env}/data-source-files/Customers?fileName=customers.csv", new ByteArrayContent(Encoding.UTF8.GetBytes(Customers))));
        object Text(string name, int? column) => new { name, type = "String", maxLength = 100, column };
        await SaveModelAsync(owner, id, new
        {
            models = new object[]
            {
                new { name = "Customer", properties = new[] { Text("Name", null), Text("City", null) } },
                new { name = "CustomerRow", source = "Customers", projectModel = "Customer", properties = new[] { Text("Name", 0), Text("City", 1) } }
            },
            dataSources = new[] { new { name = "Customers", kind = "Csv", csv = new { separator = ";" }, fileName = "customers.csv" } }
        });
        async Task ImportAsync() => await Ok<JsonElement>(await owner.PostAsJsonAsync($"/api/projects/{id}/workflows/run", new
        {
            workflow = new
            {
                name = "import",
                nodes = new object[]
                {
                    new { id = "start", type = "ManualTrigger" },
                    new { id = "read", type = "DataSource", settings = (object)new { source = "Customers", models = new[] { "CustomerRow" } } }
                },
                connections = new[] { new { from = "start", output = "Success", to = "read" } }
            }
        }, Json));
        var changes = app.Services.GetRequiredService<Search.SearchChanges>();
        var project = app.Services.GetRequiredService<Projects.ProjectService>().Find(Gears.Data.Key.Parse(id));
        async Task<Search.SearchQueueStatus> StatusAsync()
        {
            // Queued in the background: a moment to land.
            for (var i = 0; i < 50; i++)
            {
                var status = await changes.StatusAsync(project, Records.EnvironmentSlug.Development);
                if (status.Queued > 0 || i == 49)
                    return status;
                await Task.Delay(100);
            }
            throw new InvalidOperationException();
        }

        // No search pipeline: nothing's queued.
        await ImportAsync();
        await Task.Delay(500);
        var before = await changes.StatusAsync(project, Records.EnvironmentSlug.Development);
        Assert.Equal((null, 0), (before.Pipeline, before.Queued));

        // Set up search: the pipeline checks clean, and is found by its Search changes trigger.
        var pipeline = (await Ok<JsonElement>(await owner.PostAsJsonAsync($"/api/projects/{id}/automation-templates/search",
            new { name = "search", values = new { credential = "search-engine", seconds = "15" } }, Json))).GetProperty("pipeline");
        await Ok<JsonElement>(await owner.PostAsJsonAsync($"/api/projects/{id}/pipelines", new { pipeline }, Json));
        await Task.Delay(Search.SearchChanges.Remember + TimeSpan.FromSeconds(1));

        await ImportAsync();
        var after = await StatusAsync();
        Assert.Equal(new Search.SearchPipelineInfo("search", "changed", 15, "rebuild"), after.Pipeline);
        Assert.Equal(2, after.Queued);
        Assert.True(changes.HasWork(project, Records.EnvironmentSlug.Development, DateTime.UtcNow));
        // No Worker running: nothing starts, and the changes wait for it.
        Assert.False(await app.Services.GetRequiredService<Search.SearchTriggers>().TickAsync(project, Records.EnvironmentSlug.Development, DateTime.UtcNow));
        Assert.Equal(2, (await changes.StatusAsync(project, Records.EnvironmentSlug.Development)).Queued);
    }
}

/// <summary>
/// Search-Plan SR4's exit, on the server's side: once the search pipeline has built its indexes,
/// the search engine answers (its kind is the provider; hits carry scores), through the same
/// criteria and access as the database search; a hit the database doesn't give the caller is
/// left out; while the engine can't be reached the database search answers, with a notice. The
/// engine here is the in-memory one, standing in for the search pipeline's.
/// </summary>
public class EngineSearchTests
{
    private const string Customers = "Name;City\nAcme Corp;Austin\nBold Ltd;Boston\n";
    private const string Invoices = "Number;Vendor;Status;Amount;InvoiceDate\nINV-1;Acme Corp;Paid;120.5;2026-02-15\nINV-2;Acme Corp;Open;80;2026-03-01\nINV-3;Acme Corp;Paid;300;2025-12-20\nINV-4;Bold Ltd;Paid;45;2026-04-01\n";

    private static object Where(params object[] conditions) => new { logic = "And", children = conditions };

    private static object Condition(string field, string op, string? value = null) => new { kind = "condition", field, @operator = op, value };

    /// <summary>The environment's engine is the test's.</summary>
    private sealed class TestEngines(Connectors.Testing.InMemorySearchEngine engine, Automation.PipelineService pipelines, Connectors.ProjectConnectors connectors,
        Vault.ProjectVault vault, Microsoft.Extensions.Logging.ILoggerFactory loggers) : Gears.Search.SearchEngines(pipelines, connectors, vault, loggers)
    {
        /// <summary>What the pipeline indexes, as its read nodes would say; everything when null.</summary>
        public Gears.Search.SearchCoverage? Covers { get; set; }

        public override Task<(Gears.Search.EngineTarget? Target, string? Problem)> ForAsync(Records.GearsProject project, Records.EnvironmentSlug environment,
            CancellationToken token = default)
            => Task.FromResult<(Gears.Search.EngineTarget?, string?)>((new Gears.Search.EngineTarget("InMemory", "search-engine", "gears", engine,
                Gears.Search.SearchIndexNames.Alias("gears", project.Slug, environment.Value, Gears.Search.SearchIndexKinds.Records),
                Gears.Search.SearchIndexNames.Alias("gears", project.Slug, environment.Value, Gears.Search.SearchIndexKinds.Files), Covers), null));
    }

    [Fact]
    public async Task The_engine_answers_once_its_indexes_are_built_and_the_database_when_it_is_down()
    {
        var engine = new Connectors.Testing.InMemorySearchEngine();
        using var app = new GearsApp(Edition.Enterprise, s => s.AddSingleton<Gears.Search.SearchEngines>(p => ActivatorUtilities.CreateInstance<TestEngines>(p, engine)));
        var owner = await app.ActivateAsync();
        var id = (await Ok<JsonElement>(await owner.PostAsJsonAsync("/api/projects", new { name = "Shop", provider = "Sqlite" }, Json))).GetProperty("id").GetString()!;
        var env = $"/api/projects/{id}/environments/development";
        await Ok<JsonElement>(await owner.PutAsync($"{env}/data-source-files/Customers?fileName=customers.csv", new ByteArrayContent(Encoding.UTF8.GetBytes(Customers))));
        await Ok<JsonElement>(await owner.PutAsync($"{env}/data-source-files/Invoices?fileName=invoices.csv", new ByteArrayContent(Encoding.UTF8.GetBytes(Invoices))));
        await SaveFileCategoriesAsync(owner, id, "Legal");
        object Text(string name, int? column, int length = 100) => new { name, type = "String", maxLength = length, column };
        object[] CustomerFields(bool columns) => [Text("Name", columns ? 0 : null), Text("City", columns ? 1 : null)];
        object[] InvoiceFields(bool columns) =>
        [
            Text("Number", columns ? 0 : null, 20), Text("Vendor", columns ? 1 : null), Text("Status", columns ? 2 : null, 20),
            new { name = "Amount", type = "Decimal", column = columns ? 3 : (int?)null },
            new { name = "InvoiceDate", type = "Date", column = columns ? 4 : (int?)null }
        ];
        await SaveModelAsync(owner, id, new
        {
            models = new object[]
            {
                new { name = "Customer", properties = CustomerFields(false) },
                new { name = "Invoice", properties = InvoiceFields(false) },
                new { name = "CustomerRow", source = "Customers", projectModel = "Customer", properties = CustomerFields(true) },
                new { name = "InvoiceRow", source = "Invoices", projectModel = "Invoice", properties = InvoiceFields(true) },
                new { name = "Contract", fileType = true, fileCategory = "Legal", properties = new object[] { new { name = "Counterparty", type = "String", maxLength = 100, nullable = true } } }
            },
            dataSources = new[]
            {
                new { name = "Customers", kind = "Csv", csv = new { separator = ";" }, fileName = "customers.csv" },
                new { name = "Invoices", kind = "Csv", csv = new { separator = ";" }, fileName = "invoices.csv" }
            }
        });
        // The search pipeline, before anything's written (the server remembers there's none for a while).
        var pipeline = (await Ok<JsonElement>(await owner.PostAsJsonAsync($"/api/projects/{id}/automation-templates/search",
            new { name = "search", values = new { credential = "search-engine" } }, Json))).GetProperty("pipeline");
        await Ok<JsonElement>(await owner.PostAsJsonAsync($"/api/projects/{id}/pipelines", new { pipeline }, Json));
        foreach (var (source, model) in new[] { ("Customers", "CustomerRow"), ("Invoices", "InvoiceRow") })
            await Ok<JsonElement>(await owner.PostAsJsonAsync($"/api/projects/{id}/workflows/run", new
            {
                workflow = new
                {
                    name = "import",
                    nodes = new object[]
                    {
                        new { id = "start", type = "ManualTrigger" },
                        new { id = "read", type = "DataSource", settings = (object)new { source, models = new[] { model } } }
                    },
                    connections = new[] { new { from = "start", output = "Success", to = "read" } }
                }
            }, Json));
        async Task<List<JsonElement>> Rows(string source, params string[] columns)
            => [.. (await Ok<JsonElement>(await owner.PostAsJsonAsync($"/api/projects/{id}/query/run", new { source, columns }, Json)))
                .GetProperty("result").GetProperty("rows").EnumerateArray()];
        var customers = (await Rows("Customer", "Name", "City", "Id")).ToDictionary(r => r[0].GetString()!, r => r);
        var invoices = await Rows("Invoice", "Number", "Vendor", "Status", "Amount", "InvoiceDate", "Id");

        var files = $"{env}/files";
        async Task<string> Upload(string name, string tags) => (await Ok<JsonElement>(await owner.PostAsync($"{files}?fileName={name}&tags={tags}",
            new ByteArrayContent(Encoding.UTF8.GetBytes(name))))).GetProperty("id").GetString()!;
        var contract = await Upload("acme-contract.pdf", "contract");
        var invoice = await Upload("invoice-1.pdf", "invoice,Paid");
        var memo = await Upload("memo.txt", "");
        await Ok<JsonElement>(await owner.PutAsJsonAsync($"{files}/{contract}/type", new { type = "Contract", values = new { counterparty = "Acme" } }, Json));
        foreach (var file in new[] { contract, invoice })
            await Ok<JsonElement>(await owner.PostAsJsonAsync($"{files}/{file}/links", new { model = "Customer", record = customers["Acme Corp"][2].GetString() }, Json));

        var search = $"{env}/search";
        async Task<JsonElement> Search(HttpClient client, object request) => await Ok<JsonElement>(await client.PostAsJsonAsync(search, request, Json));
        static List<string> Titles(JsonElement result, string model)
            => [.. result.GetProperty("groups").EnumerateArray().Where(g => g.GetProperty("model").GetString() == model)
                .SelectMany(g => g.GetProperty("hits").EnumerateArray()).Select(h => h.GetProperty("title").GetString()!)];

        // Not built yet: the database answers.
        Assert.Equal("Database", (await Search(owner, new { text = "acme" })).GetProperty("provider").GetString());

        // The indexes, as the search pipeline builds them: the records' documents and the files'.
        var project = app.Services.GetRequiredService<Projects.ProjectService>().Find(Gears.Data.Key.Parse(id));
        var records = Gears.Search.SearchIndexNames.Alias("gears", project.Slug, "development", Gears.Search.SearchIndexKinds.Records);
        var filesIndex = Gears.Search.SearchIndexNames.Alias("gears", project.Slug, "development", Gears.Search.SearchIndexKinds.Files);
        static System.Text.Json.Nodes.JsonObject Values(params (string Name, System.Text.Json.Nodes.JsonNode? Value)[] values)
            => new([.. values.Select(v => KeyValuePair.Create(v.Name, v.Value))]);
        Connectors.SearchDocument Record(string model, string recordId, string title, string text, System.Text.Json.Nodes.JsonObject values)
            => new($"{model}:{recordId}", new System.Text.Json.Nodes.JsonObject
            {
                ["kind"] = "record", ["model"] = model, ["id"] = recordId, ["title"] = title, ["text"] = text,
                ["values"] = new System.Text.Json.Nodes.JsonObject { [model] = values }
            });
        List<Connectors.SearchDocument> recordDocuments =
        [
            .. customers.Values.Select(c => Record("Customer", c[2].GetString()!, c[0].GetString()!, $"{c[0].GetString()} {c[1].GetString()}",
                Values(("Name", c[0].GetString()), ("City", c[1].GetString())))),
            .. invoices.Select(i => Record("Invoice", i[5].GetString()!, i[0].GetString()!, $"{i[0].GetString()} {i[1].GetString()} {i[2].GetString()}",
                Values(("Number", i[0].GetString()), ("Vendor", i[1].GetString()), ("Status", i[2].GetString()), ("Amount", i[3].ValueKind == JsonValueKind.Number ? i[3].GetDecimal() : decimal.Parse(i[3].GetString()!, System.Globalization.CultureInfo.InvariantCulture)), ("InvoiceDate", i[4].GetString()))))
        ];
        // One the database no longer has: the search leaves it out.
        recordDocuments.Add(Record("Customer", "0123456789abcdef01234567", "Acme Ghost", "Acme Ghost", Values(("Name", "Acme Ghost"))));
        Connectors.SearchDocument FileDocument(string fileId, string name, string[] tags, string? type, bool linked) => new(fileId, new System.Text.Json.Nodes.JsonObject
        {
            ["kind"] = "file", ["id"] = fileId, ["title"] = name, ["text"] = string.Join(' ', [name, .. tags, .. linked ? ["Acme Corp"] : Array.Empty<string>()]),
            ["name"] = name, ["path"] = "", ["fileType"] = type, ["tags"] = new System.Text.Json.Nodes.JsonArray([.. tags.Select(t => (System.Text.Json.Nodes.JsonNode?)t)]),
            ["metadata"] = new System.Text.Json.Nodes.JsonObject()
        });
        foreach (var (index, documents) in new[]
        {
            (records, recordDocuments),
            (filesIndex, [FileDocument(contract, "acme-contract.pdf", ["contract"], "Contract", true), FileDocument(invoice, "invoice-1.pdf", ["invoice", "Paid"], null, true),
                FileDocument(memo, "memo.txt", [], null, false)])
        })
        {
            await engine.EnsureIndexAsync($"{index}-1", new Connectors.SearchMapping(new Dictionary<string, Connectors.SearchFieldKind>(), "test"));
            await engine.BulkAsync($"{index}-1", documents, []);
            await engine.SwitchAliasAsync(index, $"{index}-1");
        }
        app.Services.GetRequiredService<Vault.ProjectVault>().Use(project, Records.EnvironmentSlug.Development, source => source.Insert(new List<Vault.SearchState>
        {
            new() { Name = Gears.Search.SearchIndexKinds.Records, Index = $"{records}-1", Documents = recordDocuments.Count },
            new() { Name = Gears.Search.SearchIndexKinds.Files, Index = $"{filesIndex}-1", Documents = 3 }
        }));

        // Built: the engine answers, with scores; the record the database doesn't have isn't found.
        var acme = await Search(owner, new { text = "acme" });
        Assert.Equal("InMemory", acme.GetProperty("provider").GetString());
        Assert.True(acme.GetProperty("capabilities").GetProperty("relevance").GetBoolean());
        Assert.Equal(["Acme Corp"], Titles(acme, "Customer"));
        Assert.Equal(["INV-1", "INV-2", "INV-3"], Titles(acme, "Invoice").Order(StringComparer.Ordinal));
        Assert.Equal(["acme-contract.pdf", "invoice-1.pdf"], Titles(acme, "Files").Order(StringComparer.Ordinal));

        // SR6: indexes built on another engine (Index for search's Engine, or its credential, changed) aren't
        // searched; the database answers until a rebuild on this one. A state from before SR6 is this engine's.
        void BuiltOn(string? on) => app.Services.GetRequiredService<Vault.ProjectVault>().Use(project, Records.EnvironmentSlug.Development, source =>
        {
            foreach (var state in source.Query<Vault.SearchState>(q => q.ToList()))
            {
                state.Engine = on;
                source.Update(state);
            }
            return 0;
        });
        BuiltOn("OpenSearch:old-cluster");
        Assert.Equal("Database", (await Search(owner, new { text = "acme" })).GetProperty("provider").GetString());
        BuiltOn(Gears.Search.SearchIndexNames.EngineOf("InMemory", "search-engine"));
        Assert.Equal("InMemory", (await Search(owner, new { text = "acme" })).GetProperty("provider").GetString());
        BuiltOn(null);

        // SR5. Typos: a word a letter off still finds it.
        Assert.Equal(["Acme Corp"], Titles(await Search(owner, new { targets = new[] { new { model = "Customer" } }, text = "acne" }), "Customer"));
        // Highlights: the passage that matched, the match marked.
        var parts = acme.GetProperty("groups").EnumerateArray().Single(g => g.GetProperty("model").GetString() == "Customer").GetProperty("hits")[0].GetProperty("highlight");
        Assert.Contains(parts.EnumerateArray(), p => p.GetProperty("match").GetBoolean() && p.GetProperty("text").GetString() == "Acme");
        // Facets: the search settings' fields, counted among what matched; choosing one counts again.
        await Ok<JsonElement>(await owner.PutAsJsonAsync($"/api/projects/{id}/search-settings",
            new { models = new Dictionary<string, object> { ["Invoice"] = new { facets = new[] { "Status" } } } }, Json));
        static List<string> Counts(JsonElement result, string field) => [.. result.GetProperty("groups")[0].GetProperty("facets").EnumerateArray()
            .Single(f => f.GetProperty("field").GetString() == field).GetProperty("values").EnumerateArray()
            .Select(v => $"{v.GetProperty("value").GetString()} {v.GetProperty("count").GetInt64()}")];
        Assert.Equal(["Paid 2", "Open 1"], Counts(await Search(owner, new { targets = new[] { new { model = "Invoice" } }, text = "acme" }), "Status"));
        Assert.Equal(["Paid 2"], Counts(await Search(owner, new { targets = new[] { new { model = "Invoice", filter = Where(Condition("Status", "Equals", "Paid")) } },
            text = "acme" }), "Status"));
        Assert.Equal(["contract 1", "invoice 1", "Paid 1"], Counts(await Search(owner, new { targets = new[] { new { model = "Files" } }, text = "acme" }), "Tags"));
        // The schema says what each model's search can do now, and what it counts.
        var schema = (await Ok<JsonElement>(await owner.GetAsync($"{search}/schema"))).GetProperty("models").EnumerateArray().ToDictionary(m => m.GetProperty("name").GetString()!);
        Assert.True(schema["Invoice"].GetProperty("capabilities").GetProperty("fuzzy").GetBoolean());
        Assert.Equal(["Status"], schema["Invoice"].GetProperty("facets").EnumerateArray().Select(f => f.GetString()));
        Assert.False(schema["CustomerRow"].GetProperty("capabilities").GetProperty("facetCounts").GetBoolean());
        Assert.Equal(["FileType", "Tags", "Storage"], schema["Files"].GetProperty("facets").EnumerateArray().Select(f => f.GetString()));
        Assert.NotEqual(JsonValueKind.Null, acme.GetProperty("groups").EnumerateArray().Single(g => g.GetProperty("model").GetString() == "Customer").GetProperty("hits")[0].GetProperty("score").ValueKind);
        // The last word is a beginning: "acm" finds Acme.
        Assert.Equal(["Acme Corp"], Titles(await Search(owner, new { text = "acm" }), "Customer"));
        // An External Data Source's model is still the database's.
        Assert.Equal(["Acme Corp"], Titles(await Search(owner, new { targets = new[] { new { model = "CustomerRow" } }, text = "acme" }), "CustomerRow"));

        // Criteria: on text (whole, case aside, or a part), numbers and dates.
        var paid = await Search(owner, new
        {
            targets = new[] { new { model = "Invoice", filter = Where(Condition("Vendor", "Contains", "acme"), Condition("Status", "Equals", "paid"), Condition("InvoiceDate", "GreaterThan", "2026-01-01")) } }
        });
        Assert.Equal(["INV-1"], Titles(paid, "Invoice"));
        Assert.Equal(1, paid.GetProperty("groups")[0].GetProperty("total").GetInt32());
        Assert.Equal("Acme Corp", paid.GetProperty("groups")[0].GetProperty("hits")[0].GetProperty("values").GetProperty("Vendor").GetString());
        Assert.Equal(["INV-2", "INV-4"], Titles(await Search(owner, new
        {
            targets = new[] { new { model = "Invoice", filter = Where(Condition("Amount", "LessThan", "100")), sort = new[] { new { field = "Number", descending = false } } } }
        }), "Invoice"));
        Assert.Equal(["INV-4"], Titles(await Search(owner, new { targets = new[] { new { model = "Invoice", filter = Where(Condition("Vendor", "NotEquals", "Acme Corp")) } } }), "Invoice"));

        // Files: by tag, exactly; by linked record.
        object Files(object? filter = null, object[]? linked = null) => new { targets = new[] { new { model = "Files", filter, linked } } };
        Assert.Equal(["invoice-1.pdf"], Titles(await Search(owner, Files(Where(Condition("Tags", "Equals", "INVOICE")))), "Files"));
        var linkedToAcme = new[] { new { model = "Customer", filter = Where(Condition("Name", "Equals", "Acme Corp")) } };
        Assert.Equal(["acme-contract.pdf", "invoice-1.pdf"], Titles(await Search(owner, Files(null, linkedToAcme)), "Files").Order(StringComparer.Ordinal));
        Assert.Empty(Titles(await Search(owner, Files(null, [new { model = "Customer", filter = Where(Condition("Name", "Equals", "Bold Ltd")) }])), "Files"));

        // Access is the database's: a file category someone can't see gives none of its files.
        var outsider = await MemberAsync(app, owner, id, "outsider@example.com", "Editor");
        await Ok<JsonElement>(await owner.PutAsJsonAsync($"{env}/file-grants/Legal", new
        {
            grants = new[] { new { grantee = "Nobody", kind = "Group", permissions = new { see = true, add = false, change = false, move = false, delete = false, manageHolds = false } } }
        }, Json));
        await Ok<JsonElement>(await owner.PutAsJsonAsync($"/api/projects/{id}/model-access", new
        {
            roles = new Dictionary<string, object> { ["Customer"] = new Dictionary<string, object> { ["editor"] = new { read = true, search = true } } }
        }, Json));
        var outside = await Search(outsider, new { text = "acme" });
        Assert.Equal("InMemory", outside.GetProperty("provider").GetString());
        Assert.Equal(["invoice-1.pdf"], Titles(outside, "Files"));
        Assert.Equal(["Acme Corp"], Titles(outside, "Customer"));
        Assert.Equal(["INV-1", "INV-2", "INV-3"], Titles(outside, "Invoice").Order(StringComparer.Ordinal));

        // The Search card: the engine, its documents, and Rebuild (no Worker running here).
        var status = await Ok<JsonElement>(await owner.GetAsync($"{search}/status"));
        Assert.Equal("InMemory", status.GetProperty("provider").GetString());
        Assert.Equal("rebuild", status.GetProperty("pipeline").GetProperty("rebuildNode").GetString());
        Assert.Equal("In memory", status.GetProperty("engine").GetProperty("engine").GetString());
        Assert.Equal(recordDocuments.Count, status.GetProperty("engine").GetProperty("records").GetInt32());
        Assert.Equal(3, status.GetProperty("engine").GetProperty("files").GetInt32());
        await Problem(await owner.PostAsync($"{search}/rebuild", null), 409, "conflict");
        await Problem(await outsider.PostAsync($"{search}/rebuild", null), 403, "forbidden");

        // What the pipeline doesn't index is the database's: Invoice and the files, when it sends only Customer and some files.
        var engines = (TestEngines)app.Services.GetRequiredService<Gears.Search.SearchEngines>();
        HashSet<string> Set(params string[] names) => new(names, StringComparer.OrdinalIgnoreCase);
        engines.Covers = new Gears.Search.SearchCoverage(Set("Customer"), [new Gears.Search.SearchFileScope(Set("Contract"), null)]);
        var some = await Search(owner, new { text = "acme" });
        JsonValueKind Score(string model) => some.GetProperty("groups").EnumerateArray().Single(g => g.GetProperty("model").GetString() == model)
            .GetProperty("hits")[0].GetProperty("score").ValueKind;
        Assert.Equal((JsonValueKind.Number, JsonValueKind.Null, JsonValueKind.Null), (Score("Customer"), Score("Invoice"), Score("Files")));
        Assert.Equal(["INV-1", "INV-2", "INV-3"], Titles(some, "Invoice").Order(StringComparer.Ordinal));
        Assert.Null(some.TryGetProperty("notice", out var none) ? none.GetString() : null);
        var covered = await Ok<JsonElement>(await owner.GetAsync($"{search}/status"));
        Assert.Equal(["Customer"], covered.GetProperty("engine").GetProperty("models").EnumerateArray().Select(m => m.GetString()));
        Assert.False(covered.GetProperty("engine").GetProperty("allFiles").GetBoolean());
        Assert.Equal(["Contract"], covered.GetProperty("engine").GetProperty("fileScopes").EnumerateArray().Select(m => m.GetString()));
        // A files search kept to the indexed file type is the engine's.
        var contracts = await Search(owner, new { targets = new[] { new { model = "Files", filter = Where(Condition("FileType", "Equals", "Contract")) } }, text = "acme" });
        Assert.Equal("InMemory", contracts.GetProperty("provider").GetString());
        Assert.Equal(["acme-contract.pdf"], Titles(contracts, "Files"));
        Assert.Equal(JsonValueKind.Number, contracts.GetProperty("groups")[0].GetProperty("hits")[0].GetProperty("score").ValueKind);
        engines.Covers = null;

        // SR6: an engine that can't match part of a metadata value, case aside (Elasticsearch), leaves those searches to the database.
        object MetadataIs(string op) => new { targets = new[] { new { model = "Files", filter = Where(Condition("Metadata.source", op, "scan")) } } };
        Assert.Equal("InMemory", (await Search(owner, MetadataIs("Contains"))).GetProperty("provider").GetString());
        engine.PatternsInFlattened = false;
        Assert.Equal("Database", (await Search(owner, MetadataIs("Contains"))).GetProperty("provider").GetString());
        Assert.Equal("InMemory", (await Search(owner, MetadataIs("Equals"))).GetProperty("provider").GetString());
        engine.PatternsInFlattened = true;

        // Unclassified, as a file type, is a file with none: to the engine, and to the database (below).
        object FileTypeIs(string op, params string[] values) => new { targets = new[] { new { model = "Files",
            filter = Where(new { kind = "condition", field = "FileType", @operator = op, value = values[0], values }) } } };
        void Unclassified(JsonElement result, string provider, bool contracts)
        {
            Assert.Equal(provider, result.GetProperty("provider").GetString());
            Assert.Contains("invoice-1.pdf", Titles(result, "Files"));
            Assert.Equal(contracts, Titles(result, "Files").Contains("acme-contract.pdf"));
        }
        Unclassified(await Search(owner, FileTypeIs("Equals", "Unclassified")), "InMemory", false);
        Unclassified(await Search(owner, FileTypeIs("In", "unclassified", "Contract")), "InMemory", true);

        // Down: the database answers, and says so.
        engine.Down = true;
        Unclassified(await Search(owner, FileTypeIs("Equals", "Unclassified")), "Database", false);
        Unclassified(await Search(owner, FileTypeIs("In", "unclassified", "Contract")), "Database", true);
        Assert.DoesNotContain("invoice-1.pdf", Titles(await Search(owner, FileTypeIs("NotEquals", "Unclassified")), "Files"));
        var fallback = await Search(owner, new { text = "acme" });
        Assert.Equal("Database", fallback.GetProperty("provider").GetString());
        Assert.Equal(Gears.Search.SearchService.EngineDownNotice, fallback.GetProperty("notice").GetString());
        Assert.Equal(["Acme Corp"], Titles(fallback, "Customer"));
        var down = await Ok<JsonElement>(await owner.GetAsync($"{search}/status"));
        Assert.Equal(JsonValueKind.String, down.GetProperty("engine").GetProperty("problem").ValueKind);
    }
}
