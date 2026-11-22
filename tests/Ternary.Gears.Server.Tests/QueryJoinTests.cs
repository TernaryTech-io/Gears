using System.Net.Http.Json;
using System.Text.Json;
using Ternary.Gears.Licensing;
using static Ternary.Gears.Server.Tests.GearsApp;

namespace Ternary.Gears.Server.Tests;

/// <summary>
/// Joins in the Query Builder on a real project (Query-Joins-Plan, step 2): tables EF made through
/// Gears' build, joined along a has one, its other side, a single-sided has many, a dataset, a
/// multi-select dataset's join table, and a manual match. On SQLite, and on PostgreSQL when
/// <c>GEARS_TEST_PGSQL</c> holds a connection string to a server it may create databases on.
/// Real builds and migrations; needs the package feed. About a minute each.
/// </summary>
[Trait("Category", "Integration")]
public class QueryJoinTests
{
    [Fact]
    public Task Sqlite_joins_along_relationships_and_matched_fields()
        => JoinsAsync("SqlLite", null);

    [Fact]
    public Task PostgreSql_joins_along_relationships_and_matched_fields()
    {
        var server = Environment.GetEnvironmentVariable("GEARS_TEST_PGSQL");
        Assert.SkipWhen(string.IsNullOrEmpty(server), "Set GEARS_TEST_PGSQL to a PostgreSQL connection string (without a database) to run this.");
        return JoinsAsync("PgSql", $"{server!.TrimEnd(';')};Database=gears_joins_{Guid.NewGuid():N}");
    }

    private static async Task JoinsAsync(string provider, string? connectionString)
    {
        Assert.SkipUnless(Directory.Exists(PackageFeed) && Directory.EnumerateFiles(PackageFeed, "Ternary.Gears.Core.*.nupkg").Any(),
            "No Ternary.Gears.Core in the package feed: run build/pack-local.ps1 (or set GEARS_PACKAGE_FEED).");
        var sqlite = provider == "SqlLite";
        using var app = new GearsApp(Edition.Enterprise);
        var owner = await app.ActivateAsync();
        var id = (await Ok<JsonElement>(await owner.PostAsJsonAsync("/api/projects", new { name = "Join Shop", provider, connectionString }, Json))).GetProperty("id").GetString()!;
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
                        new { name = "Tier", type = "String", nullable = true, maxLength = 20 }
                    }
                },
                new
                {
                    name = "Order",
                    properties = new object[]
                    {
                        new { name = "Number", type = "String", nullable = false, required = true, maxLength = 20 },
                        new { name = "Total", type = "Decimal", nullable = false, precision = 18, scale = 2 }
                    },
                    relations = new object[]
                    {
                        new { name = "Customer", kind = "HasOne", target = "Customer" },
                        new { name = "Lines", kind = "HasMany", target = "Line" },
                        new { name = "Priority", kind = "HasOne", target = "Priority" },
                        new { name = "Tags", kind = "HasMany", target = "Tag" }
                    }
                },
                new
                {
                    name = "Line", relations = Array.Empty<object>(),
                    properties = new object[]
                    {
                        new { name = "Product", type = "String", nullable = false, required = true, maxLength = 100 },
                        new { name = "Quantity", type = "Int", nullable = false }
                    }
                },
                // Nothing relates to it: matched by tier.
                new
                {
                    name = "Discount", relations = Array.Empty<object>(),
                    properties = new object[]
                    {
                        new { name = "Tier", type = "String", nullable = false, required = true, maxLength = 20 },
                        new { name = "Percent", type = "Int", nullable = false }
                    }
                }
            },
            datasets = new object[]
            {
                new { name = "Priority", valueType = "String", multiple = false, allowNew = false, promoteValues = true,
                    values = new[] { new { value = "Low", display = "" }, new { value = "High", display = "" } } },
                new { name = "Tag", valueType = "String", multiple = true, allowNew = false, promoteValues = true,
                    values = new[] { new { value = "Gift", display = "" }, new { value = "Rush", display = "" } } }
            }
        });

        // Keys as each database keeps them: bytes on SQLite, hex text on PostgreSQL.
        string Key(int n) => sqlite ? $"X'{n:x2}0000000000000000000000'" : $"'{n:x2}0000000000000000000000'";
        string Priority(string value) => $"(SELECT \"Id\" FROM \"Priority\" WHERE \"Value\" = '{value}')";
        string Tag(string value) => $"(SELECT \"Id\" FROM \"Tag\" WHERE \"Value\" = '{value}')";
        // Ada (gold) has A-1 (two lines, high, gift and rush) and A-2 (no lines); Bo (no tier) has B-1 (one line, low).
        // The join table is as EF made it: OrderTag (Order1Id, TagsId), Order1Id because Tag has an Order
        // property of its own. Gears reads those names from the model snapshot.
        await Ok<JsonElement>(await owner.PostAsJsonAsync($"/api/projects/{id}/query/raw", new
        {
            text = $"""
                INSERT INTO "Customer" ("Id", "Name", "Tier", "Version") VALUES ({Key(1)}, 'Ada', 'Gold', '1'), ({Key(2)}, 'Bo', NULL, '1');
                INSERT INTO "Order" ("Id", "Number", "Total", "CustomerId", "PriorityId", "Version") VALUES
                  ({Key(11)}, 'A-1', '30.50', {Key(1)}, {Priority("High")}, '1'),
                  ({Key(12)}, 'A-2', '4.00', {Key(1)}, NULL, '1'),
                  ({Key(13)}, 'B-1', '9.00', {Key(2)}, {Priority("Low")}, '1');
                INSERT INTO "Line" ("Id", "Product", "Quantity", "OrderId", "Version") VALUES
                  ({Key(21)}, 'Lamp', 2, {Key(11)}, '1'), ({Key(22)}, 'Chair', 1, {Key(11)}, '1'), ({Key(23)}, 'Desk', 1, {Key(13)}, '1');
                INSERT INTO "OrderTag" ("Order1Id", "TagsId") VALUES ({Key(11)}, {Tag("Gift")}), ({Key(11)}, {Tag("Rush")});
                INSERT INTO "Discount" ("Id", "Tier", "Percent", "Version") VALUES ({Key(31)}, 'Gold', 10, '1');
                """,
            allowWrites = true
        }, Json));

        // The schema lists each model's relationships, and the datasets to join.
        var schema = await Ok<JsonElement>(await owner.GetAsync($"/api/projects/{id}/query/schema"));
        var order = schema.GetProperty("sources").EnumerateArray().Single(s => s.GetProperty("name").GetString() == "Order");
        Assert.Equal(["Customer", "Lines", "Priority", "Tags"], order.GetProperty("relations").EnumerateArray().Select(r => r.GetProperty("name").GetString()));
        Assert.Equal("OrderTag", order.GetProperty("relations")[3].GetProperty("link").GetProperty("table").GetString());
        var customer = schema.GetProperty("sources").EnumerateArray().Single(s => s.GetProperty("name").GetString() == "Customer");
        Assert.Equal(["Order.Customer"], customer.GetProperty("relations").EnumerateArray().Select(r => r.GetProperty("name").GetString()));
        Assert.Equal(["Priority", "Tag"], schema.GetProperty("datasets").EnumerateArray().Select(d => d.GetProperty("name").GetString()));

        async Task<List<string>> Rows(object query)
        {
            var run = await Ok<JsonElement>(await owner.PostAsJsonAsync($"/api/projects/{id}/query/run", query, Json));
            return [.. run.GetProperty("result").GetProperty("rows").EnumerateArray()
                .Select(r => string.Join("|", r.EnumerateArray().Select(v => v.ValueKind == JsonValueKind.Null ? "" : v.ToString())))];
        }

        // Orders with their customer (a has one) and lines (the many side, kept without any), totalled per customer.
        Assert.Equal(["Ada|3|3", "Bo|1|1"], await Rows(new
        {
            source = "Order",
            joins = new object[]
            {
                new { name = "Customer", relation = "Customer" },
                new { name = "Lines", relation = "Lines", kind = "Left" }
            },
            groupBy = new[] { new { field = "Customer.Name" } },
            aggregates = new object[] { new { function = "Sum", field = "Lines.Quantity" }, new { function = "Count", name = "Rows" } },
            sort = new[] { new { field = "Customer.Name", descending = false } }
        }));

        // From a customer: their orders, the other side of Order.Customer, which Customer doesn't list.
        Assert.Equal(["Ada|A-1", "Ada|A-2", "Bo|B-1"], await Rows(new
        {
            source = "Customer",
            joins = new[] { new { name = "Orders", relation = "Order.Customer" } },
            columns = new[] { "Name", "Orders.Number" },
            sort = new[] { new { field = "Name", descending = false }, new { field = "Orders.Number", descending = false } }
        }));

        // A dataset, and a multi-select dataset through its join table; A-2 has neither.
        Assert.Equal(["A-1|High|Gift", "A-1|High|Rush", "A-2||", "B-1|Low|"], await Rows(new
        {
            source = "Order",
            joins = new object[]
            {
                new { name = "Priority", relation = "Priority", kind = "Left" },
                new { name = "Tags", relation = "Tags", kind = "Left" }
            },
            columns = new[] { "Number", "Priority.Value", "Tags.Value" },
            sort = new[] { new { field = "Number", descending = false }, new { field = "Tags.Value", descending = false } }
        }));

        // A manual match, with no relationship, filtered on the joined side: orders of gold customers and their discount.
        Assert.Equal(["A-1|10", "A-2|10"], await Rows(new
        {
            source = "Order",
            joins = new object[]
            {
                new { name = "Customer", relation = "Customer" },
                new { name = "Discount", source = "Discount", from = "Customer", on = new[] { new { from = "Tier", to = "Tier" } } }
            },
            columns = new[] { "Number", "Discount.Percent" },
            filter = new { kind = "group", logic = "And", children = new object[] { new { kind = "condition", field = "Total", @operator = "GreaterThan", value = "1" } } },
            sort = new[] { new { field = "Number", descending = false } }
        }));
    }
}
