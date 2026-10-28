using System.Net.Http.Json;
using System.Text.Json;
using Ternary.Gears.Licensing;
using static Ternary.Gears.Server.Tests.GearsApp;

namespace Ternary.Gears.Server.Tests;

/// <summary>
/// Phase 5's query page on a real SQLite project: an Owner adds data with a raw query, then a
/// Viewer filters with nested groups and two sort keys, sees the SQL, and runs hand-written SQL,
/// but can't change data. Real builds and migrations; needs the local package feed. About a minute.
/// </summary>
[Trait("Category", "Integration")]
public class QueryEndpointTests
{
    [Fact]
    public async Task Viewer_queries_with_the_builder_and_the_editor()
    {
        Assert.SkipUnless(Directory.Exists(Path.Combine(GearsRoot, "artifacts", "packages")), "Run build/pack-local.ps1 first.");
        using var app = new GearsApp(Edition.Enterprise);
        var owner = await app.ActivateAsync();
        var id = (await Ok<JsonElement>(await owner.PostAsJsonAsync("/api/projects", new { name = "Online Shop", provider = "SqlLite" }, Json))).GetProperty("id").GetString()!;
        await SaveModelAsync(owner, id, new
        {
            categories = new[] { new { name = "Online Shop", models = new[] { new
            {
                name = "Product", relations = Array.Empty<object>(),
                properties = new object[]
                {
                    new { name = "Name", type = "String", nullable = false, required = true, maxLength = 200 },
                    new { name = "Price", type = "Decimal", nullable = false, precision = 18, scale = 2 },
                    new { name = "InStock", type = "Bool", nullable = true }
                }
            } } } }
        });

        // The owner adds products with a query that changes data.
        var insert = await Ok<JsonElement>(await owner.PostAsJsonAsync($"/api/projects/{id}/query/raw", new
        {
            text = """
                INSERT INTO "Product" ("Id", "Name", "Price", "InStock", "Version") VALUES
                  (randomblob(12), 'Green Tea', '12.50', 1, '1'), (randomblob(12), 'Iced Tea', '9.00', 0, '1'),
                  (randomblob(12), 'Coffee', '4.25', 1, '1'), (randomblob(12), 'Mug', '15.00', 1, '1')
                """,
            allowWrites = true
        }, Json));
        Assert.Equal(4, insert.GetProperty("affected").GetInt32());

        // A viewer joins.
        await Ok<JsonElement>(await owner.PostAsJsonAsync("/api/users", new { email = "viewer@example.com", name = "Viewer", password = "temporary password" }, Json));
        var users = await Ok<JsonElement>(await owner.GetAsync("/api/users"));
        var viewerId = users.EnumerateArray().First(u => u.GetProperty("email").GetString() == "viewer@example.com").GetProperty("id").GetString();
        await Ok<JsonElement>(await owner.PutAsJsonAsync($"/api/projects/{id}/members/{viewerId}", new { role = "Viewer" }, Json));
        var viewer = await app.LoginAsync("viewer@example.com", "temporary password");
        Assert.True((await viewer.PostAsJsonAsync("/api/auth/password", new { currentPassword = "temporary password", newPassword = "viewer passphrase" }, Json)).IsSuccessStatusCode);

        var schema = await Ok<JsonElement>(await viewer.GetAsync($"/api/projects/{id}/query/schema"));
        Assert.False(schema.GetProperty("canWrite").GetBoolean());
        Assert.Equal("Sqlite", schema.GetProperty("dialect").GetString());
        var product = schema.GetProperty("sources")[0];
        Assert.Equal("Product", product.GetProperty("name").GetString());
        Assert.Equal(["Id", "Name", "Price", "InStock"], product.GetProperty("fields").EnumerateArray().Select(f => f.GetProperty("name").GetString()));

        // Cheap, or tea that's in stock: priciest first, then by name.
        var run = await Ok<JsonElement>(await viewer.PostAsJsonAsync($"/api/projects/{id}/query/run", new
        {
            source = "Product",
            columns = new[] { "Name", "Price" },
            filter = new
            {
                kind = "group", logic = "Or", children = new object[]
                {
                    new { kind = "condition", field = "Price", @operator = "LessThan", value = "5" },
                    new
                    {
                        kind = "group", logic = "And", children = new object[]
                        {
                            new { kind = "condition", field = "Name", @operator = "Contains", value = "tea" },
                            new { kind = "condition", field = "InStock", @operator = "Equals", value = "true" }
                        }
                    }
                }
            },
            sort = new[] { new { field = "Price", descending = true }, new { field = "Name", descending = false } },
            skip = 0,
            take = 25
        }, Json));
        var sql = run.GetProperty("query").GetProperty("text").GetString()!;
        Assert.Contains("WHERE CAST(\"Price\" AS REAL) < 5 OR (\"Name\" LIKE '%tea%' ESCAPE '!' AND \"InStock\" = 1)", sql);
        Assert.Contains("ORDER BY CAST(\"Price\" AS REAL) DESC, \"Name\"", sql);
        var result = run.GetProperty("result");
        Assert.Equal(2, result.GetProperty("total").GetInt32());
        Assert.Equal(["Green Tea", "Coffee"], result.GetProperty("rows").EnumerateArray().Select(r => r[0].GetString()));

        // The viewer writes SQL by hand.
        var raw = await Ok<JsonElement>(await viewer.PostAsJsonAsync($"/api/projects/{id}/query/raw", new
        {
            text = "SELECT \"Name\", \"Price\" FROM \"Product\" WHERE \"InStock\" = 0",
            allowWrites = false
        }, Json));
        Assert.Equal("Iced Tea", raw.GetProperty("rows")[0][0].GetString());

        // But can't change data, either way.
        await Problem(await viewer.PostAsJsonAsync($"/api/projects/{id}/query/raw", new { text = "DELETE FROM \"Product\"", allowWrites = false }, Json), 403, "forbidden");
        await Problem(await viewer.PostAsJsonAsync($"/api/projects/{id}/query/raw", new { text = "DELETE FROM \"Product\"", allowWrites = true }, Json), 403, "forbidden");

        // The Code tab shows the generated model.
        var code = await Ok<JsonElement>(await viewer.GetAsync($"/api/projects/{id}/code"));
        Assert.Contains(code.EnumerateArray(), f => f.GetProperty("path").GetString() == "Product.g.cs" && f.GetProperty("content").GetString()!.Contains("public decimal Price"));
    }
}
