using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Ternary.Gears.Licensing;
using static Ternary.Gears.Server.Tests.GearsApp;

namespace Ternary.Gears.Server.Tests;

/// <summary>
/// Tables' data on a real SQLite project. It covers:
/// - what a table can be bound to: the Project Database's and a CSV data source's models, and shared builder queries only;
/// - a page saved only when its data items, and its components' bindings to them, fit the schema;
/// - pages of rows (filtered, sorted, paged) from a saved page's data items, read by name, for a Viewer: a
///   model, a CSV file's shared load and a saved query; for a component, only an item it reads;
///   an unsaved item only for Builders, in Development;
/// - the environment's result limit, set by Owners within 100 to 10,000, and in the runtime;
/// - charts' groups and totals: a model's (with related names), a saved query's rows grouped, a
///   summarizing query refused, a CSV file's in memory; and a chart's fields checked when its page is saved;
/// - Editable tables: bound to a Project Database model only, editing only fields that can be; a
///   relation key's choices, by name, for Editors.
/// (Saving an Editable table's changes goes through the environment's app; the Chrome check covers it.)
/// Real builds; needs the local package feed. About a minute.
/// </summary>
[Trait("Category", "Integration")]
public class PageDataTests
{
    private const string Csv = "Customer Name;Email;Total Spent\nAda Lovelace;ada@example.com;1200.50\nAlan Turing;alan@example.com;340\nGrace Hopper;grace@example.com;75\n";

    [Fact]
    public async Task Tables_read_models_files_and_shared_queries_within_their_bindings()
    {
        Assert.SkipUnless(Directory.Exists(Path.Combine(GearsRoot, "artifacts", "packages")), "Run build/pack-local.ps1 first.");
        using var app = new GearsApp(Edition.Enterprise);
        var owner = await app.ActivateAsync();
        var id = (await Ok<JsonElement>(await owner.PostAsJsonAsync("/api/projects", new { name = "Tabled", provider = "SqlLite" }, Json))).GetProperty("id").GetString()!;
        await Ok<JsonElement>(await owner.PutAsync($"/api/projects/{id}/environments/development/data-source-files/{Uri.EscapeDataString("Customer List")}?fileName=customers.csv",
            new ByteArrayContent(Encoding.UTF8.GetBytes(Csv))));
        await SaveModelAsync(owner, id, new
        {
            models = new object[]
            {
                new
                {
                    name = "Product",
                    relations = new object[]
                    {
                        new { name = "Supplier", kind = "HasOne", target = "Supplier" },
                        new { name = "Priority", kind = "HasOne", target = "Priority" }
                    },
                    properties = new object[]
                    {
                        new { name = "Name", type = "String", nullable = false, required = true, maxLength = 200 },
                        new { name = "Price", type = "Decimal", nullable = false, precision = 18, scale = 2 },
                        new { name = "InStock", type = "Bool", nullable = true }
                    }
                },
                new
                {
                    name = "Supplier", relations = Array.Empty<object>(),
                    properties = new object[] { new { name = "CompanyName", type = "String", nullable = false, required = true, maxLength = 200 } }
                },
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
            dataSources = new[] { new { name = "Customer List", kind = "Csv", csv = new { separator = ";" }, fileName = "customers.csv" } },
            datasets = new object[]
            {
                new { name = "Priority", valueType = "String", multiple = false, allowNew = false, promoteValues = true,
                    values = new[] { new { value = "Low", display = "" }, new { value = "High", display = "Top" } } }
            }
        });
        await Ok<JsonElement>(await owner.PostAsJsonAsync($"/api/projects/{id}/query/raw", new
        {
            text = """
                INSERT INTO "Product" ("Id", "Name", "Price", "InStock", "Version") VALUES
                  (randomblob(12), 'Green Tea', '12.50', 1, '1'), (randomblob(12), 'Iced Tea', '9.00', 0, '1'),
                  (randomblob(12), 'Coffee', '4.25', 1, '1'), (randomblob(12), 'Mug', '15.00', 1, '1');
                INSERT INTO "Supplier" ("Id", "CompanyName", "Version") VALUES (randomblob(12), 'Leaf & Co', '1');
                UPDATE "Product" SET "SupplierId" = (SELECT "Id" FROM "Supplier"), "PriorityId" = (SELECT "Id" FROM "Priority" WHERE "Value" = 'High')
                  WHERE "Name" = 'Green Tea';
                """,
            allowWrites = true
        }, Json));

        // Queries: a shared builder query, a private one, and a shared one written by hand.
        string Definition(object query) => JsonSerializer.Serialize(query, Json);
        var cheap = await Ok<JsonElement>(await owner.PostAsJsonAsync($"/api/projects/{id}/queries", new
        {
            name = "Cheap products", shared = true, mode = "Builder",
            definition = Definition(new
            {
                source = "Product", columns = new[] { "Name", "Price" },
                filter = new { kind = "group", logic = "And", children = new[] { new { kind = "condition", field = "Price", @operator = "LessThan", value = "10" } } },
                sort = new[] { new { field = "Price", descending = false } }, take = 25
            })
        }, Json));
        var mine = await Ok<JsonElement>(await owner.PostAsJsonAsync($"/api/projects/{id}/queries", new
        {
            name = "Mine", shared = false, mode = "Builder", definition = Definition(new { source = "Product" })
        }, Json));
        await Ok<JsonElement>(await owner.PostAsJsonAsync($"/api/projects/{id}/queries", new
        {
            name = "Hand written", shared = true, mode = "Editor", definition = "SELECT * FROM \"Product\""
        }, Json));
        var cheapId = cheap.GetProperty("id").GetString()!;

        // What tables can be bound to.
        var schema = await Ok<JsonElement>(await owner.GetAsync($"/api/projects/{id}/page-builder/data"));
        var sources = schema.GetProperty("sources").EnumerateArray().ToList();
        Assert.Equal(["Project Database", "Customer List"], sources.Select(s => s.GetProperty("label").GetString()));
        Assert.Equal(["Product", "Supplier"], sources[0].GetProperty("models").EnumerateArray().Select(m => m.GetProperty("name").GetString()));
        var productFields = sources[0].GetProperty("models")[0].GetProperty("fields").EnumerateArray().ToList();
        Assert.Equal(["Id", "Name", "Price", "InStock", "SupplierId", "PriorityId"], productFields.Select(f => f.GetProperty("name").GetString()));
        // A relation's key says what it points to and what names its records.
        Assert.Equal("Supplier/CompanyName/False", Relation(productFields[4]));
        Assert.Equal("Priority/DisplayValue/True", Relation(productFields[5]));
        static string Relation(JsonElement field)
        {
            var r = field.GetProperty("relation");
            return $"{r.GetProperty("target").GetString()}/{r.GetProperty("display").GetString()}/{r.GetProperty("dataset").GetBoolean()}";
        }
        // Its relations to models, not its dataset's: a has-one by the key it keeps, and from the other side a has-many by the key
        // that points back. Child items follow them; a Model item includes the has-ones. A file's model has none.
        static List<string> Related(JsonElement model) => model.TryGetProperty("related", out var related) && related.ValueKind == JsonValueKind.Array
            ? [.. related.EnumerateArray().Select(r => $"{r.GetProperty("name").GetString()}/{r.GetProperty("target").GetString()}/{(r.GetProperty("many").GetBoolean() ? "many" : "one")}/{r.GetProperty("key").GetString()}/{r.GetProperty("targetKey").GetString()}")]
            : [];
        Assert.Equal(["Supplier/Supplier/one/SupplierId/Id"], Related(sources[0].GetProperty("models")[0]));
        Assert.Equal(["Product.Supplier/Product/many/Id/SupplierId"], Related(sources[0].GetProperty("models")[1]));
        Assert.Empty(Related(sources[1].GetProperty("models")[0]));
        Assert.Equal(["CustomerName", "Email", "TotalSpent"], sources[1].GetProperty("models")[0].GetProperty("fields").EnumerateArray().Select(f => f.GetProperty("name").GetString()));
        Assert.Equal(["Cheap products"], schema.GetProperty("queries").EnumerateArray().Select(q => q.GetProperty("name").GetString()));

        // A query that totals its own rows (for charts and cards, below).
        var totals = await Ok<JsonElement>(await owner.PostAsJsonAsync($"/api/projects/{id}/queries", new
        {
            name = "Stock totals", shared = true, mode = "Builder",
            definition = Definition(new { source = "Product", groupBy = new[] { new { field = "InStock" } }, aggregates = new[] { new { function = "Count" } } })
        }, Json));
        var totalsId = totals.GetProperty("id").GetString()!;

        // A page saves when its data items, and its components' bindings to them, fit; not otherwise.
        // Its one data item is `products`, which the table reads, filtering and sorting its own rows.
        object Item(string? model = "Product", string? query = null, string? source = null, string name = "products", string[]? include = null)
            => new { id = $"d-{name}", name, kind = query is null ? "model" : "query", source, model, query, include };
        object Bind(object[]? filters = null, object? sort = null, string item = "products") => new { item, pageSize = 25, filters = filters ?? [], sort };
        object Page(object? item = null, object? binding = null, object[]? columns = null, string? originalName = null, string type = "table") => new
        {
            originalName,
            page = new
            {
                name = "Products",
                data = new[] { item ?? Item() },
                components = new object[]
                {
                    new { id = "q", type = "textInput", name = "search", layout = new { x = 0, y = 0, w = 4, h = 8 } },
                    new { id = "t", type, name = "productTable", layout = new { x = 0, y = 8, w = 12, h = 40 }, props = new { data = binding ?? Bind(), columns = columns ?? [] } }
                }
            }
        };
        var pages = $"/api/projects/{id}/pages";
        await ProblemSays(await owner.PutAsJsonAsync($"{pages}/Products", Page(Item(model: "Order")), Json), 400, "validation", "has no model Order");
        await ProblemSays(await owner.PutAsJsonAsync($"{pages}/Products", Page(binding: Bind([new { field = "Colour", @operator = "Equals", value = "Red" }])), Json),
            400, "validation", "Colour isn't in Product");
        await ProblemSays(await owner.PutAsJsonAsync($"{pages}/Products", Page(binding: Bind([new { field = "InStock", @operator = "Contains", value = "x" }])), Json),
            400, "validation", "can't use Contains on InStock");
        await ProblemSays(await owner.PutAsJsonAsync($"{pages}/Products", Page(binding: Bind(sort: new { field = "Colour", descending = false })), Json),
            400, "validation", "Its sort's field Colour isn't in Product");
        await ProblemSays(await owner.PutAsJsonAsync($"{pages}/Products", Page(columns: [new { field = "Weight" }]), Json), 400, "validation", "Weight is no longer in Product");
        await ProblemSays(await owner.PutAsJsonAsync($"{pages}/Products", Page(Item(model: null, query: mine.GetProperty("id").GetString())), Json),
            400, "validation", "isn't shared");
        // A component names a data item the page has; an item's name is its own; a saved query's rows are filtered by the component too.
        await ProblemSays(await owner.PutAsJsonAsync($"{pages}/Products", Page(binding: Bind(item: "nothing")), Json), 400, "validation", "There's no data item nothing on the page");
        await ProblemSays(await owner.PutAsJsonAsync($"{pages}/Products", Page(Item(name: "search")), Json), 400, "validation", "There's already a component named search");
        await ProblemSays(await owner.PutAsJsonAsync($"{pages}/Products", Page(Item(model: null, query: cheapId), Bind([new { field = "Colour", @operator = "Equals", value = "Red" }])), Json),
            400, "validation", "Its filter's field Colour isn't in");
        await ProblemSays(await owner.PutAsJsonAsync($"{pages}/Products", Page(binding: new { model = "Product", pageSize = 25 }), Json),
            400, "validation", "chooses one of the page's data items, not a model");
        await ProblemSays(await owner.PutAsJsonAsync($"{pages}/Products", Page(binding: Bind([new { field = "Name", @operator = "Contains", component = "gone" }])), Json),
            400, "validation", "there's no other component named gone");
        // A Model item includes its model's has-ones, not a dataset's, a field or a has-many; a file's model has none; a Query item includes nothing.
        await ProblemSays(await owner.PutAsJsonAsync($"{pages}/Products", Page(Item(include: ["Supplier", "Priority"])), Json),
            400, "validation", "It includes Priority, which isn't a has-one of Product (Supplier)");
        await ProblemSays(await owner.PutAsJsonAsync($"{pages}/Products", Page(Item(model: "Supplier", include: ["Product.Supplier"])), Json),
            400, "validation", "Supplier has no has-one relations it can include");
        await ProblemSays(await owner.PutAsJsonAsync($"{pages}/Products", Page(Item(model: "Customer", source: "Customer List", include: ["Account"])), Json),
            400, "validation", "Customer has no has-one relations it can include");
        await ProblemSays(await owner.PutAsJsonAsync($"{pages}/Products", Page(Item(model: null, query: cheapId, include: ["Supplier"])), Json),
            400, "validation", "A Query item includes no relations");
        await Ok<JsonElement>(await owner.PutAsJsonAsync($"{pages}/Products", Page(
            binding: Bind([new { field = "Name", @operator = "Contains", component = "search" }], new { field = "Price", descending = true }),
            columns: [new { field = "Name", label = "Product" }, new { field = "Price" }]), Json));
        await Ok<JsonElement>(await owner.PutAsJsonAsync($"{pages}/Products", Page(Item(model: "Customer", source: "Customer List"), originalName: "Products"), Json));
        await Ok<JsonElement>(await owner.PutAsJsonAsync($"{pages}/Products", Page(Item(model: null, query: cheapId),
            Bind([new { field = "Name", @operator = "Contains", value = "tea" }]), originalName: "Products"), Json));

        // An Editable table edits a Project Database model, and only fields that can be edited.
        await ProblemSays(await owner.PutAsJsonAsync($"{pages}/Products", Page(Item(model: "Customer", source: "Customer List"), originalName: "Products", type: "editableTable"), Json),
            400, "validation", "which is read-only");
        await ProblemSays(await owner.PutAsJsonAsync($"{pages}/Products", Page(Item(model: null, query: cheapId), originalName: "Products", type: "editableTable"), Json),
            400, "validation", "which is read-only");
        await ProblemSays(await owner.PutAsJsonAsync($"{pages}/Products", Page(columns: [new { field = "Id", editable = true }], originalName: "Products", type: "editableTable"), Json),
            400, "validation", "Id can't be edited");
        await Ok<JsonElement>(await owner.PutAsJsonAsync($"{pages}/Products", Page(
            columns: [new { field = "Name", editable = true }, new { field = "Price", editable = false }, new { field = "SupplierId", editable = true }], originalName: "Products", type: "editableTable"), Json));

        // The page the app reads by name: its data items, and tables that each filter `products` their own way.
        await Ok<JsonElement>(await owner.PutAsJsonAsync($"{pages}/Catalog", new
        {
            page = new
            {
                name = "Catalog",
                data = new[]
                {
                    Item(), Item(name: "customers", model: "Customer", source: "Customer List"), Item(name: "cheap", model: null, query: cheapId),
                    Item(name: "totals", model: null, query: totalsId), Item(name: "withSupplier", include: ["Supplier"])
                },
                components = new object[]
                {
                    new { id = "q", type = "textInput", name = "search", layout = new { x = 0, y = 0, w = 4, h = 8 } },
                    Table("cheapTable", 8, Bind([new { field = "Price", @operator = "LessThan", value = "10" }])),
                    Table("teaTable", 60, Bind([new { field = "Name", @operator = "Contains", value = "tea" }])),
                    Table("searchedTable", 112, Bind([new { field = "Name", @operator = "Contains", component = "search" }], new { field = "Name", descending = false }))
                }
            }
        }, Json));
        static object Table(string name, int y, object data) => new { id = name, type = "table", name, layout = new { x = 0, y, w = 12, h = 40 }, props = new { data } };

        // Go to is checked against the other pages: Catalog takes no address values.
        await ProblemSays(await owner.PutAsJsonAsync($"{pages}/Links", new
        {
            page = new
            {
                name = "Links",
                components = new object[]
                {
                    new
                    {
                        id = "b", type = "button", name = "toCatalog", layout = new { x = 0, y = 0, w = 3, h = 5 },
                        events = new[] { new { id = "h", @event = "click", action = "goTo", @params = new { page = "Catalog", values = new { ticket = "42" } } } }
                    }
                }
            }
        }, Json), 400, "validation", "Catalog's address takes no value ticket");

        // A viewer reads rows, as the app does.
        await Ok<JsonElement>(await owner.PostAsJsonAsync("/api/users", new { email = "viewer@example.com", name = "Viewer", password = "temporary password" }, Json));
        var viewerId = (await Ok<JsonElement>(await owner.GetAsync("/api/users"))).EnumerateArray()
            .First(u => u.GetProperty("email").GetString() == "viewer@example.com").GetProperty("id").GetString();
        await Ok<JsonElement>(await owner.PutAsJsonAsync($"/api/projects/{id}/members/{viewerId}", new { role = "Viewer" }, Json));
        var viewer = await app.LoginAsync("viewer@example.com", "temporary password");
        Assert.True((await viewer.PostAsJsonAsync("/api/auth/password", new { currentPassword = "temporary password", newPassword = "viewer passphrase" }, Json)).IsSuccessStatusCode);
        var data = $"/api/projects/{id}/environments/development/page-data";
        object Has(string field, string value) => new { kind = "group", logic = "And", children = new[] { new { kind = "condition", field, @operator = "Contains", value } } };
        static List<string?> Column(JsonElement result, string name)
        {
            var index = result.GetProperty("columns").EnumerateArray().Select(c => c.GetProperty("name").GetString()).ToList().IndexOf(name);
            return [.. result.GetProperty("rows").EnumerateArray().Select(r => r[index].ToString())];
        }

        // The server reads the saved page's data item by name: a Viewer can't send one of its own,
        // and a Builder's (the canvas's, unsaved) is read only in Development.
        await Problem(await viewer.PostAsJsonAsync(data, new { definition = Item(model: "Supplier"), skip = 0, take = 25 }, Json), 403, "forbidden");
        await Problem(await viewer.PostAsJsonAsync(data, new { page = "Catalog", item = "nothing", skip = 0, take = 25 }, Json), 404, "not_found");
        await Problem(await viewer.PostAsJsonAsync(data, new { page = "Elsewhere", item = "products", skip = 0, take = 25 }, Json), 404, "not_found");
        var unsaved = await Ok<JsonElement>(await owner.PostAsJsonAsync(data, new { definition = Item(model: "Supplier"), skip = 0, take = 25 }, Json));
        Assert.Equal(["Leaf & Co"], Column(unsaved, "CompanyName"));
        await ProblemSays(await owner.PostAsJsonAsync($"/api/projects/{id}/environments/testing/page-data", new { definition = Item(), skip = 0, take = 25 }, Json),
            400, "validation", "read from Development");

        // Read for a component, the component must read the item. Its filters are the page's to send (they take its values):
        // the server reads the saved item, not the component's filters.
        var cheapTable = await Ok<JsonElement>(await viewer.PostAsJsonAsync(data, new { page = "Catalog", item = "products", component = "cheapTable", skip = 0, take = 25 }, Json));
        Assert.Equal(4, cheapTable.GetProperty("total").GetInt32());
        await ProblemSays(await viewer.PostAsJsonAsync(data, new { page = "Catalog", item = "cheap", component = "teaTable", skip = 0, take = 25 }, Json),
            400, "validation", "teaTable doesn't read cheap");
        await Problem(await viewer.PostAsJsonAsync(data, new { page = "Catalog", item = "products", component = "nobody", skip = 0, take = 25 }, Json), 404, "not_found");

        // A model: filtered, sorted, a page at a time.
        var teas = await Ok<JsonElement>(await viewer.PostAsJsonAsync(data, new
        {
            page = "Catalog", item = "products", filter = Has("Name", "tea"), sort = new[] { new { field = "Price", descending = true } }, skip = 0, take = 25
        }, Json));
        Assert.Equal(2, teas.GetProperty("total").GetInt32());
        Assert.Equal(["Green Tea", "Iced Tea"], Column(teas, "Name"));

        // Relations' keys, named: a model's record by its name-like text, a dataset's by its display value.
        var named = await Ok<JsonElement>(await viewer.PostAsJsonAsync(data, new
        {
            page = "Catalog", item = "products", filter = Has("Name", "Green"), skip = 0, take = 25, related = new[] { "SupplierId", "PriorityId", "Name" }
        }, Json));
        var related = named.GetProperty("related");
        Assert.Equal(["Leaf & Co"], related.GetProperty("SupplierId").EnumerateObject().Select(p => p.Value.GetString()));
        Assert.Equal(["Top"], related.GetProperty("PriorityId").EnumerateObject().Select(p => p.Value.GetString()));
        Assert.False(related.TryGetProperty("Name", out _));
        Assert.Equal(Column(named, "SupplierId").Single(), related.GetProperty("SupplierId").EnumerateObject().Single().Name);
        // Included: each row's supplier, whole, by its key; a row without one has none.
        var withSupplier = await Ok<JsonElement>(await viewer.PostAsJsonAsync(data, new { page = "Catalog", item = "withSupplier", skip = 0, take = 25 }, Json));
        Assert.Equal(4, withSupplier.GetProperty("rows").GetArrayLength());
        var suppliersIncluded = withSupplier.GetProperty("included").GetProperty("Supplier").GetProperty("values");
        Assert.Equal("SupplierId", withSupplier.GetProperty("included").GetProperty("Supplier").GetProperty("key").GetString());
        var supplierKey = Column(named, "SupplierId").Single()!;
        Assert.Equal([supplierKey], suppliersIncluded.EnumerateObject().Select(p => p.Name));
        Assert.Equal("Leaf & Co", suppliersIncluded.GetProperty(supplierKey).GetProperty("CompanyName").GetString());
        Assert.Equal(supplierKey, suppliersIncluded.GetProperty(supplierKey).GetProperty("Id").ToString());
        // Not for a chart's groups; nor for an item that includes nothing.
        var groupedWithSupplier = await Ok<JsonElement>(await viewer.PostAsJsonAsync(data, new
        {
            page = "Catalog", item = "withSupplier", skip = 0, take = 12, groupBy = new[] { new { field = "InStock" } }, aggregates = new[] { new { function = "Count", name = "v0" } }
        }, Json));
        Assert.True(!groupedWithSupplier.TryGetProperty("included", out var none) || none.ValueKind == JsonValueKind.Null);
        var second = await Ok<JsonElement>(await viewer.PostAsJsonAsync(data, new
        {
            page = "Catalog", item = "products", sort = new[] { new { field = "Name", descending = false } }, skip = 2, take = 2
        }, Json));
        Assert.Equal(4, second.GetProperty("total").GetInt32());
        Assert.Equal(["Iced Tea", "Mug"], Column(second, "Name"));

        // A CSV file: its shared load, in memory.
        var customers = await Ok<JsonElement>(await viewer.PostAsJsonAsync(data, new
        {
            page = "Catalog", item = "customers", sort = new[] { new { field = "TotalSpent", descending = false } }, skip = 0, take = 2
        }, Json));
        Assert.Equal(3, customers.GetProperty("total").GetInt32());
        Assert.Equal(["Grace Hopper", "Alan Turing"], Column(customers, "CustomerName"));

        // A shared query: its own filter and sort, plus the table's.
        var cheapest = await Ok<JsonElement>(await viewer.PostAsJsonAsync(data, new { page = "Catalog", item = "cheap", skip = 0, take = 25 }, Json));
        Assert.Equal(["Coffee", "Iced Tea"], Column(cheapest, "Name"));
        var cheapTea = await Ok<JsonElement>(await viewer.PostAsJsonAsync(data, new { page = "Catalog", item = "cheap", filter = Has("Name", "tea"), skip = 0, take = 25 }, Json));
        Assert.Equal(["Iced Tea"], Column(cheapTea, "Name"));
        await Problem(await owner.PostAsJsonAsync(data, new { definition = Item(model: null, query: mine.GetProperty("id").GetString()), skip = 0, take = 25 }, Json), 404, "not_found");

        // A relation key's choices, by name: a model's records, a dataset's values; for Editors, not Viewers.
        var choices = $"{data}/choices";
        var suppliers = await Ok<JsonElement>(await owner.PostAsJsonAsync(choices, new { model = "Product", field = "SupplierId" }, Json));
        Assert.Equal(["Leaf & Co"], suppliers.GetProperty("choices").EnumerateArray().Select(c => c.GetProperty("name").GetString()));
        Assert.Equal(Column(named, "SupplierId").Single(), suppliers.GetProperty("choices")[0].GetProperty("key").GetString());
        Assert.False(suppliers.GetProperty("more").GetBoolean());
        var priorities = await Ok<JsonElement>(await owner.PostAsJsonAsync(choices, new { model = "Product", field = "PriorityId" }, Json));
        Assert.Equal(2, priorities.GetProperty("choices").GetArrayLength());
        Assert.Contains("Top", priorities.GetProperty("choices").EnumerateArray().Select(c => c.GetProperty("name").GetString()));
        await ProblemSays(await owner.PostAsJsonAsync(choices, new { model = "Product", field = "Name" }, Json), 400, "validation", "isn't a relation's key");
        await Problem(await owner.PostAsJsonAsync(choices, new { model = "Order", field = "SupplierId" }, Json), 404, "not_found");
        await Problem(await viewer.PostAsJsonAsync(choices, new { model = "Product", field = "SupplierId" }, Json), 403, "forbidden");

        // Charts: groups and totals, worked out by the database, for a Viewer.
        var byStock = await Ok<JsonElement>(await viewer.PostAsJsonAsync(data, new
        {
            page = "Catalog", item = "products", skip = 0, take = 12,
            groupBy = new[] { new { field = "InStock" } },
            aggregates = new object[] { new { function = "Count", name = "v0" }, new { function = "Sum", field = "Price", name = "v1" } },
            sort = new[] { new { field = "v1", descending = true } }
        }, Json));
        Assert.Equal(["InStock", "v0", "v1"], byStock.GetProperty("columns").EnumerateArray().Select(c => c.GetProperty("name").GetString()));
        Assert.Equal(2, byStock.GetProperty("total").GetInt32());
        Assert.Equal(["3", "1"], Column(byStock, "v0"));
        Assert.Equal([31.75, 9.0], Column(byStock, "v1").Select(v => double.Parse(v!, System.Globalization.CultureInfo.InvariantCulture)));
        var bySupplier = await Ok<JsonElement>(await viewer.PostAsJsonAsync(data, new
        {
            page = "Catalog", item = "products", skip = 0, take = 12, related = new[] { "SupplierId" },
            groupBy = new[] { new { field = "SupplierId" } }, aggregates = new[] { new { function = "Count", name = "v0" } },
            sort = new[] { new { field = "v0", descending = true } }
        }, Json));
        Assert.Equal(["3", "1"], Column(bySupplier, "v0"));
        Assert.Equal(["Leaf & Co"], bySupplier.GetProperty("related").GetProperty("SupplierId").EnumerateObject().Select(p => p.Value.GetString()));
        // A saved query's rows, grouped by the chart: the cheap ones by stock.
        var cheapByStock = await Ok<JsonElement>(await viewer.PostAsJsonAsync(data, new
        {
            page = "Catalog", item = "cheap", skip = 0, take = 12, groupBy = new[] { new { field = "InStock" } }, aggregates = new[] { new { function = "Count", name = "v0" } },
            sort = new[] { new { field = "InStock", descending = false } }
        }, Json));
        Assert.Equal(["1", "1"], Column(cheapByStock, "v0"));
        // A query that totals its own rows is mapped as it is, not grouped again.
        Assert.Equal(["InStock", "Count"], (await Ok<JsonElement>(await viewer.PostAsJsonAsync(data, new { page = "Catalog", item = "totals", skip = 0, take = 12 }, Json)))
            .GetProperty("columns").EnumerateArray().Select(c => c.GetProperty("name").GetString()));
        await ProblemSays(await viewer.PostAsJsonAsync(data, new
        {
            page = "Catalog", item = "totals", skip = 0, take = 12, groupBy = new[] { new { field = "InStock" } }, aggregates = new[] { new { function = "Count", name = "v0" } }
        }, Json), 400, "validation", "already groups and totals");
        // A CSV file's rows, totaled in memory.
        var spent = await Ok<JsonElement>(await viewer.PostAsJsonAsync(data, new
        {
            page = "Catalog", item = "customers", skip = 0, take = 12, aggregates = new[] { new { function = "Sum", field = "TotalSpent", name = "v0" } }
        }, Json));
        Assert.Equal(1615.5, double.Parse(Column(spent, "v0").Single()!, System.Globalization.CultureInfo.InvariantCulture));

        // A chart's fields are checked when its page is saved: they're the model's, and a sum is of a number.
        object ChartPage(object chart, object? chartItem = null) => new
        {
            originalName = "Products",
            page = new
            {
                name = "Products",
                data = new[] { chartItem ?? Item() },
                components = new object[]
                {
                    new { id = "c", type = "barChart", name = "byStock", layout = new { x = 0, y = 0, w = 6, h = 40 }, props = new { data = Bind(), chart } }
                }
            }
        };
        object Fields(string x, string aggregate, string? field) => new { x = new { field = x }, series = new[] { new { field, aggregate } }, limit = 12, order = "x", descending = false };
        await ProblemSays(await owner.PutAsJsonAsync($"{pages}/Products", ChartPage(Fields("Colour", "Count", null)), Json), 400, "validation", "Colour isn't in Product");
        await ProblemSays(await owner.PutAsJsonAsync($"{pages}/Products", ChartPage(Fields("InStock", "Sum", "Name")), Json), 400, "validation", "Sum needs a number; Name is Text");
        await ProblemSays(await owner.PutAsJsonAsync($"{pages}/Products", ChartPage(Fields("Price", "None", "Total"), Item(model: null, query: totalsId)), Json),
            400, "validation", "Price isn't in Stock totals's columns");
        await Ok<JsonElement>(await owner.PutAsJsonAsync($"{pages}/Products", ChartPage(Fields("InStock", "Sum", "Price")), Json));
        await Ok<JsonElement>(await owner.PutAsJsonAsync($"{pages}/Products", ChartPage(Fields("InStock", "None", "Count"), Item(model: null, query: totalsId)), Json));

        // A card's totals are checked when its page is saved: the model's fields, a number to sum, a date for its periods;
        // a query that groups its rows can't be totaled again.
        object CardPage(object total, object? cardItem = null) => new
        {
            originalName = "Products",
            page = new
            {
                name = "Products",
                data = new[] { cardItem ?? Item() },
                components = new object[]
                {
                    new { id = "k", type = "trendCard", name = "stock", layout = new { x = 0, y = 0, w = 3, h = 20 }, props = new { data = Bind(), total } }
                }
            }
        };
        await ProblemSays(await owner.PutAsJsonAsync($"{pages}/Products", CardPage(new { aggregate = "Sum", field = "Name" }), Json), 400, "validation", "Sum needs a number; Name is Text");
        await ProblemSays(await owner.PutAsJsonAsync($"{pages}/Products", CardPage(new { aggregate = "Max", field = "Weight" }), Json), 400, "validation", "Count, Sum, Average");
        await ProblemSays(await owner.PutAsJsonAsync($"{pages}/Products", CardPage(new { aggregate = "Maximum", field = "Weight" }), Json), 400, "validation", "Weight isn't in Product");
        await ProblemSays(await owner.PutAsJsonAsync($"{pages}/Products", CardPage(new { aggregate = "Count", trend = new { field = "Name", bucket = "Month", periods = 6 } }), Json),
            400, "validation", "The periods need a date; Name is Text");
        await ProblemSays(await owner.PutAsJsonAsync($"{pages}/Products", CardPage(new { aggregate = "Count" }, Item(model: null, query: totalsId)), Json),
            400, "validation", "already groups and totals its rows");
        await Ok<JsonElement>(await owner.PutAsJsonAsync($"{pages}/Products", CardPage(new { aggregate = "Sum", field = "Price" }), Json));
        await Ok<JsonElement>(await owner.PutAsJsonAsync($"{pages}/Products", CardPage(new { aggregate = "Average", field = "Price" }, Item(model: null, query: cheapId)), Json));
        // The totals themselves: one row, worked out over every row (and a saved query's, with its filter).
        var sum = await Ok<JsonElement>(await viewer.PostAsJsonAsync(data, new { page = "Catalog", item = "products", skip = 0, take = 1, aggregates = new[] { new { function = "Sum", field = "Price", name = "v" } } }, Json));
        Assert.Equal(40.75, double.Parse(Column(sum, "v").Single()!, System.Globalization.CultureInfo.InvariantCulture));
        var cheapCount = await Ok<JsonElement>(await viewer.PostAsJsonAsync(data, new { page = "Catalog", item = "cheap", skip = 0, take = 1, aggregates = new[] { new { function = "Count", name = "v" } } }, Json));
        Assert.Equal("2", Column(cheapCount, "v").Single());

        // An image grid's fields are its data's.
        object GridPage(object gallery) => new
        {
            originalName = "Products",
            page = new
            {
                name = "Products",
                data = new[] { Item() },
                components = new object[]
                {
                    new { id = "g", type = "imageGrid", name = "photos", layout = new { x = 0, y = 0, w = 6, h = 36 }, props = new { itemsFrom = "data", data = Bind(), gallery } }
                }
            }
        };
        await ProblemSays(await owner.PutAsJsonAsync($"{pages}/Products", GridPage(new { image = "Photo", from = "url" }), Json), 400, "validation", "Photo isn't in Product");
        await Ok<JsonElement>(await owner.PutAsJsonAsync($"{pages}/Products", GridPage(new { image = "Name", from = "storage", caption = "Name" }), Json));

        // A container's filters (Page-Data-Plan Q2): each on a model there is, one of its fields, compared in a way its type allows;
        // a filter's expression reads where the container is.
        object ContainerPage(object filter) => new
        {
            originalName = "Products",
            page = new
            {
                name = "Products",
                data = new[] { Item() },
                components = new object[]
                {
                    new
                    {
                        id = "ct", type = "container", name = "shelf", layout = new { x = 0, y = 0, w = 12, h = 40 }, props = new { filters = new[] { filter } },
                        slots = new { body = new object[] { new { id = "t", type = "table", name = "inside", layout = new { x = 0, y = 0, w = 12, h = 20 }, props = new { data = Bind() } } } }
                    }
                }
            }
        };
        await ProblemSays(await owner.PutAsJsonAsync($"{pages}/Products", ContainerPage(new { field = "Name", @operator = "Equals", value = "Lamp" }), Json),
            400, "validation", "each filter names the model it's on");
        await ProblemSays(await owner.PutAsJsonAsync($"{pages}/Products", ContainerPage(new { model = "Gadget", field = "Name", @operator = "Equals", value = "Lamp" }), Json),
            400, "validation", "Project Database has no model Gadget");
        await ProblemSays(await owner.PutAsJsonAsync($"{pages}/Products", ContainerPage(new { model = "Product", field = "Colour", @operator = "Equals", value = "Red" }), Json),
            400, "validation", "Its field Colour isn't in Product");
        await ProblemSays(await owner.PutAsJsonAsync($"{pages}/Products", ContainerPage(new { model = "Product", field = "Price", @operator = "Contains", value = "1" }), Json),
            400, "validation", "It can't use Contains on Price");
        await ProblemSays(await owner.PutAsJsonAsync($"{pages}/Products", ContainerPage(new { model = "Product", field = "Name", @operator = "Equals", expression = "{{ nowhere.value }}" }), Json),
            400, "validation", "Its expression");
        await Ok<JsonElement>(await owner.PutAsJsonAsync($"{pages}/Products", ContainerPage(new { model = "Product", field = "Price", @operator = "GreaterThan", value = "5" }), Json));

        // The result limit: 2,000 by default; Owners set it within 100 to 10,000; the runtime has it.
        var environment = $"/api/projects/{id}/environments/development";
        Assert.Equal(2000, (await Ok<JsonElement>(await viewer.GetAsync(environment))).GetProperty("resultLimit").GetInt32());
        await Problem(await viewer.PutAsJsonAsync($"{environment}/result-limit", new { resultLimit = 5000 }, Json), 403, "forbidden");
        await Problem(await owner.PutAsJsonAsync($"{environment}/result-limit", new { resultLimit = 20000 }, Json), 400, "validation");
        Assert.Equal(5000, (await Ok<JsonElement>(await owner.PutAsJsonAsync($"{environment}/result-limit", new { resultLimit = 5000 }, Json))).GetProperty("resultLimit").GetInt32());
        Assert.Equal(5000, (await Ok<JsonElement>(await viewer.GetAsync($"{environment}/runtime"))).GetProperty("resultLimit").GetInt32());
    }

    /// <summary>Asserts a problem response with this status and error code, whose message says <paramref name="says"/>.</summary>
    private static async Task ProblemSays(HttpResponseMessage response, int status, string error, string says)
    {
        var body = await response.Content.ReadAsStringAsync();
        Assert.True((int)response.StatusCode == status, $"Expected {status}, got {(int)response.StatusCode}: {body}");
        Assert.Equal(error, JsonDocument.Parse(body).RootElement.GetProperty("error").GetString());
        Assert.Contains(says, body, StringComparison.Ordinal);
    }
}
