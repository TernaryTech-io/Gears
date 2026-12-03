using System.Globalization;
using System.Net.Http.Json;
using System.Text.Json;
using Ternary.Gears.Licensing;
using static Ternary.Gears.Server.Tests.GearsApp;

namespace Ternary.Gears.Server.Tests;

/// <summary>
/// The Query-Joins-Plan's exit test: orders, their customers, and a price list nothing relates to,
/// joined in a shared saved query (through the relationship, and by matching the customer's tier),
/// then shown on a page: the page saves with the joined columns, a table reads its rows and a
/// chart its totals. On SQLite and LiteDB, and on PostgreSQL with <c>GEARS_TEST_PGSQL</c> (a
/// connection string with a <c>{db}</c> placeholder). Not on a MongoDB project: one doesn't build
/// yet (its database step uses relational migrations; see the plan); MongoDB's joins are run on a
/// real server in the Core tests' <c>QueryTests.MongoDb_joins_with_lookups</c>.
/// Real builds; needs the package feed. About a minute each.
/// </summary>
[Trait("Category", "Integration")]
public class QueryJoinsExitTests
{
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
        return template!.Replace("{db}", $"gears_exit_{Guid.NewGuid():N}"[..28]);
    }

    private static async Task ExitAsync(string provider, string? connectionString)
    {
        Assert.SkipUnless(Directory.Exists(PackageFeed) && Directory.EnumerateFiles(PackageFeed, "Ternary.Gears.Core.*.nupkg").Any(),
            "No Ternary.Gears.Core in the package feed: run build/pack-local.ps1 (or set GEARS_PACKAGE_FEED).");
        var mongo = provider == "MongoDb";
        using var app = new GearsApp(Edition.Enterprise);
        var owner = await app.ActivateAsync();
        var id = (await Ok<JsonElement>(await owner.PostAsJsonAsync("/api/projects", new { name = "Join Exit", provider, connectionString }, Json))).GetProperty("id").GetString()!;
        await SaveModelAsync(owner, id, new
        {
            models = new object[]
            {
                new
                {
                    name = "Customer", relations = Array.Empty<object>(),
                    properties = new object[]
                    {
                        new { name = "Name", type = "String", nullable = false, required = true, maxLength = 100 },
                        new { name = "Code", type = "String", nullable = false, required = true, maxLength = 10 },
                        new { name = "Tier", type = "String", nullable = true, maxLength = 20 }
                    }
                },
                new
                {
                    name = "Order",
                    properties = new object[]
                    {
                        new { name = "Number", type = "String", nullable = false, required = true, maxLength = 20 },
                        new { name = "Total", type = "Decimal", nullable = false, precision = 18, scale = 2 },
                        new { name = "CustomerCode", type = "String", nullable = true, maxLength = 10 }
                    },
                    relations = mongo ? Array.Empty<object>() : new object[] { new { name = "Customer", kind = "HasOne", target = "Customer" } }
                },
                new
                {
                    name = "PriceList", relations = Array.Empty<object>(),
                    properties = new object[]
                    {
                        new { name = "Tier", type = "String", nullable = false, required = true, maxLength = 20 },
                        new { name = "Discount", type = "Int", nullable = false }
                    }
                }
            }
        });

        // Ada (gold) has A-1 and A-2, Bo (no tier) B-1; gold gets 10% off.
        foreach (var write in Writes(provider))
            await Ok<JsonElement>(await owner.PostAsJsonAsync($"/api/projects/{id}/query/raw", new { text = write, allowWrites = true }, Json));

        // The shared query: each order, its customer, and the customer's tier's discount.
        object customerJoin = mongo
            ? new { name = "Customer", source = "Customer", kind = "Inner", on = new[] { new { from = "CustomerCode", to = "Code" } } }
            : new { name = "Customer", relation = "Customer", kind = "Inner" };
        var saved = await Ok<JsonElement>(await owner.PostAsJsonAsync($"/api/projects/{id}/queries", new
        {
            name = "Orders with discounts", shared = true, mode = "Builder",
            definition = JsonSerializer.Serialize(new
            {
                source = "Order",
                joins = new[]
                {
                    customerJoin,
                    new { name = "Price", source = "PriceList", from = "Customer", kind = "Left", on = new[] { new { from = "Tier", to = "Tier" } } }
                },
                sort = new[] { new { field = "Number", descending = false } },
                take = 25
            }, Json)
        }, Json));
        var queryId = saved.GetProperty("id").GetString()!;

        // The Page Builder sees its joined fields.
        var schema = await Ok<JsonElement>(await owner.GetAsync($"/api/projects/{id}/page-builder/data"));
        var described = schema.GetProperty("queries").EnumerateArray().Single(q => q.GetProperty("id").GetString() == queryId);
        var fields = described.GetProperty("fields").EnumerateArray().Select(f => f.GetProperty("name").GetString()).ToList();
        Assert.Contains("Customer.Name", fields);
        Assert.Contains("Price.Discount", fields);

        // A page with a table of it saves with the joined columns, and not with one that isn't there.
        object Page(params string[] columns) => new
        {
            page = new
            {
                name = "Orders",
                data = new[] { new { id = "d-orders", name = "orders", source = (string?)null, model = (string?)null, query = queryId, filters = Array.Empty<object>(), sort = (object?)null } },
                components = new object[]
                {
                    new
                    {
                        id = "t", type = "table", name = "ordersTable", layout = new { x = 0, y = 0, w = 12, h = 40 },
                        props = new { data = new { item = "orders", pageSize = 25 }, columns = columns.Select(c => new { field = c }).ToArray() }
                    }
                }
            }
        };
        await ProblemSays(await owner.PutAsJsonAsync($"/api/projects/{id}/pages/Orders", Page("Number", "Customer.Email"), Json), 400, "validation", "Customer.Email is no longer in Orders with discounts");
        await Ok<JsonElement>(await owner.PutAsJsonAsync($"/api/projects/{id}/pages/Orders", Page("Number", "Customer.Name", "Price.Discount"), Json));

        // The table's rows, and a chart's totals per customer.
        var data = $"/api/projects/{id}/environments/development/page-data";
        var rows = await Ok<JsonElement>(await owner.PostAsJsonAsync(data, new { page = "Orders", item = "orders", component = "ordersTable", skip = 0, take = 25 }, Json));
        Assert.Equal(["A-1|Ada|10", "A-2|Ada|10", "B-1|Bo|"], Pick(rows, "Number", "Customer.Name", "Price.Discount"));
        var chart = await Ok<JsonElement>(await owner.PostAsJsonAsync(data, new
        {
            page = "Orders", item = "orders", component = "ordersTable", skip = 0, take = 12,
            groupBy = new[] { new { field = "Customer.Name" } },
            aggregates = new[] { new { function = "Sum", field = "Total", name = "v0" } },
            sort = new[] { new { field = "Customer.Name", descending = false } }
        }, Json));
        Assert.Equal(["Ada|34.5", "Bo|9"], chart.GetProperty("rows").EnumerateArray()
            .Select(r => $"{r[0].GetString()}|{decimal.Parse(r[1].ToString(), CultureInfo.InvariantCulture).ToString("0.##", CultureInfo.InvariantCulture)}"));
    }

    /// <summary>Asserts a problem response with this status and error code, whose message says <paramref name="says"/>.</summary>
    private static async Task ProblemSays(HttpResponseMessage response, int status, string error, string says)
    {
        var body = await response.Content.ReadAsStringAsync();
        Assert.True((int)response.StatusCode == status, $"Expected {status}, got {(int)response.StatusCode}: {body}");
        Assert.Equal(error, JsonDocument.Parse(body).RootElement.GetProperty("error").GetString());
        Assert.Contains(says, body, StringComparison.Ordinal);
    }

    private static List<string> Pick(JsonElement result, params string[] columns)
    {
        var names = result.GetProperty("columns").EnumerateArray().Select(c => c.GetProperty("name").GetString()).ToList();
        var indexes = columns.Select(c => names.IndexOf(c)).ToList();
        Assert.DoesNotContain(-1, indexes);
        return [.. result.GetProperty("rows").EnumerateArray()
            .Select(r => string.Join("|", indexes.Select(i => r[i].ValueKind == JsonValueKind.Null ? "" : r[i].ToString())))];
    }

    /// <summary>The data, written in the provider's own language, keys as it stores them.</summary>
    private static IEnumerable<string> Writes(string provider)
    {
        string Hex(int n) => $"{n:x2}0000000000000000000000";
        switch (provider)
        {
            case "LiteDb":
                string Oid(int n) => $"{{$oid: '{Hex(n)}'}}";
                yield return $"INSERT INTO Customer VALUES {{_id: {Oid(1)}, Name: 'Ada', Code: 'C1', Tier: 'Gold'}}, {{_id: {Oid(2)}, Name: 'Bo', Code: 'C2'}}";
                yield return $"INSERT INTO Order VALUES {{_id: {Oid(11)}, Number: 'A-1', Total: {{$numberDecimal: '30.50'}}, CustomerCode: 'C1', CustomerId: {Oid(1)}}}, " +
                    $"{{_id: {Oid(12)}, Number: 'A-2', Total: {{$numberDecimal: '4.00'}}, CustomerCode: 'C1', CustomerId: {Oid(1)}}}, " +
                    $"{{_id: {Oid(13)}, Number: 'B-1', Total: {{$numberDecimal: '9.00'}}, CustomerCode: 'C2', CustomerId: {Oid(2)}}}";
                yield return $"INSERT INTO PriceList VALUES {{_id: {Oid(21)}, Tier: 'Gold', Discount: 10}}";
                break;
            case "MongoDb":
                string Id(int n) => $$"""{"$oid": "{{Hex(n)}}"}""";
                yield return $$"""{"insert": "Customer", "documents": [{"_id": {{Id(1)}}, "Name": "Ada", "Code": "C1", "Tier": "Gold"}, {"_id": {{Id(2)}}, "Name": "Bo", "Code": "C2", "Tier": null}]}""";
                yield return $$"""
                    {"insert": "Order", "documents": [
                      {"_id": {{Id(11)}}, "Number": "A-1", "Total": {"$numberDecimal": "30.50"}, "CustomerCode": "C1"},
                      {"_id": {{Id(12)}}, "Number": "A-2", "Total": {"$numberDecimal": "4.00"}, "CustomerCode": "C1"},
                      {"_id": {{Id(13)}}, "Number": "B-1", "Total": {"$numberDecimal": "9.00"}, "CustomerCode": "C2"}]}
                    """;
                yield return $$"""{"insert": "PriceList", "documents": [{"_id": {{Id(21)}}, "Tier": "Gold", "Discount": 10}]}""";
                break;
            default:
                // SQLite keeps keys as bytes, PostgreSQL as hex text.
                string Key(int n) => provider == "SqlLite" ? $"X'{Hex(n)}'" : $"'{Hex(n)}'";
                yield return $"""
                    INSERT INTO "Customer" ("Id", "Name", "Code", "Tier", "Version") VALUES ({Key(1)}, 'Ada', 'C1', 'Gold', '1'), ({Key(2)}, 'Bo', 'C2', NULL, '1');
                    INSERT INTO "Order" ("Id", "Number", "Total", "CustomerCode", "CustomerId", "Version") VALUES
                      ({Key(11)}, 'A-1', '30.50', 'C1', {Key(1)}, '1'), ({Key(12)}, 'A-2', '4.00', 'C1', {Key(1)}, '1'), ({Key(13)}, 'B-1', '9.00', 'C2', {Key(2)}, '1');
                    INSERT INTO "PriceList" ("Id", "Tier", "Discount", "Version") VALUES ({Key(21)}, 'Gold', 10, '1');
                    """;
                break;
        }
    }
}
