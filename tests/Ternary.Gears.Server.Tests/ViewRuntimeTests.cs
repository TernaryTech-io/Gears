using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Ternary.Gears.Licensing;
using static Ternary.Gears.Server.Tests.GearsApp;

namespace Ternary.Gears.Server.Tests;

/// <summary>
/// Phase 6, milestone 3 (the exit criteria without renames): new models get default views; a
/// Builder makes an "Order entry" page where the order table drives the order lines, with a
/// two-column form; it's promoted to Testing, where an Editor creates an order and its line through
/// the app and a Viewer reads them (with the query route) but can't write; Development's data
/// stays apart. Saving views doesn't restart a running app. Real builds and app processes; needs
/// the local package feed. A few minutes.
/// </summary>
[Trait("Category", "Integration")]
public class ViewRuntimeTests
{
    private static object Text(string name, bool required = false) => new { name, type = "String", nullable = !required, required, maxLength = 100 };

    [Fact]
    public async Task Pages_run_against_each_environment()
    {
        Assert.SkipUnless(Directory.Exists(Path.Combine(GearsRoot, "artifacts", "packages")), "Run build/pack-local.ps1 first.");
        using var app = new GearsApp(Edition.Enterprise);
        var owner = await app.ActivateAsync();
        var id = (await Ok<JsonElement>(await owner.PostAsJsonAsync("/api/projects", new { name = "Shop", provider = "SqlLite" }, Json))).GetProperty("id").GetString()!;
        await AddEnvironmentsAsync(owner, id, "Testing", "Production");
        await SaveModelAsync(owner, id, new
        {
            models = new object[]
            {
                new
                {
                    name = "Order", properties = new[] { Text("Number", required: true), Text("Customer") },
                    relations = new[] { new { name = "Lines", kind = "HasMany", target = "OrderLine", inverseProperty = "Order" } }
                },
                new
                {
                    name = "OrderLine", properties = new object[] { Text("Product", required: true), new { name = "Quantity", type = "Int", nullable = false } },
                    relations = new[] { new { name = "Order", kind = "HasOne", target = "Order", inverseProperty = "Lines" } }
                }
            }
        });
        var editor = await MemberAsync(app, owner, id, "editor@example.com", "Editor");
        var viewer = await MemberAsync(app, owner, id, "viewer@example.com", "Viewer");

        // Each new model got a table, a form, a detail view and a page; the order's detail lists its lines.
        var views = await Ok<JsonElement>(await viewer.GetAsync($"/api/projects/{id}/views"));
        Assert.Empty(views.GetProperty("issues").EnumerateArray());
        var names = views.GetProperty("views").EnumerateArray().Select(v => v.GetProperty("name").GetString()).Order().ToList();
        Assert.Equal(["Order detail", "Order form", "Order table", "OrderLine detail", "OrderLine form", "OrderLine table", "OrderLines", "Orders"], names);
        var detail = views.GetProperty("views").EnumerateArray().Single(v => v.GetProperty("name").GetString() == "Order detail");
        Assert.Equal("OrderLine table", detail.GetProperty("related")[0].GetProperty("view").GetString());

        // The Builder's page: orders drive their lines, and orders are edited in two columns.
        var page = new
        {
            kind = "page", name = "Order entry", title = "Orders", icon = "i-lucide-shopping-cart",
            items = new object[]
            {
                new { view = "Order table" },
                new { view = "OrderLine table", master = "Order table", link = "OrderId" }
            }
        };
        await Problem(await viewer.PutAsJsonAsync($"/api/projects/{id}/views/Order%20entry", new { view = page }, Json), 403, "forbidden");
        await Problem(await owner.PutAsJsonAsync($"/api/projects/{id}/views/Order%20entry",
            new { view = page with { items = [new { view = "Order table" }, new { view = "OrderLine table", master = "Order table", link = "Customer" }] } }, Json), 400, "validation");
        await Ok<JsonElement>(await owner.PutAsJsonAsync($"/api/projects/{id}/views/Order%20entry", new { view = page }, Json));
        await Problem(await owner.PutAsJsonAsync($"/api/projects/{id}/views/Order%20entry", new { view = page }, Json), 409, "conflict");
        await Ok<JsonElement>(await owner.PutAsJsonAsync($"/api/projects/{id}/views/Order%20form", new
        {
            originalName = "Order form",
            view = new
            {
                kind = "form", name = "Order form", model = "Order",
                sections = new[] { new { title = "Order", columns = 2, fields = new[] { new { field = "Number" }, new { field = "Customer" } } } }
            }
        }, Json));
        // Views in use can't be deleted.
        await Problem(await owner.DeleteAsync($"/api/projects/{id}/views/Order%20form"), 409, "conflict");

        // Saving a view leaves the running Development app alone.
        await StartAsync(owner, id, "development");
        var started = (await Ok<JsonElement>(await owner.GetAsync($"/api/projects/{id}/environments/development/app"))).GetProperty("started").GetString();
        await Ok<JsonElement>(await owner.PutAsJsonAsync($"/api/projects/{id}/views/Orders", new
        {
            originalName = "Orders",
            view = new { kind = "page", name = "Orders", order = 5, items = new[] { new { view = "Order table" } } }
        }, Json));
        var head = (await Ok<JsonElement>(await owner.GetAsync($"/api/projects/{id}/environments/development"))).GetProperty("appliedCommit").GetString();
        await WaitForAsync(async () =>
        {
            var info = await Ok<JsonElement>(await owner.GetAsync($"/api/projects/{id}/environments/development/app"));
            return info.GetProperty("commit").GetString() == head;
        });
        var after = await Ok<JsonElement>(await owner.GetAsync($"/api/projects/{id}/environments/development/app"));
        Assert.Equal("Running", after.GetProperty("status").GetString());
        Assert.Equal(started, after.GetProperty("started").GetString());

        // Promote the page to Testing and run it there.
        await RunSucceedsAsync(owner, id, await Ok<JsonElement>(await owner.PostAsync($"/api/projects/{id}/environments/testing/promotion/preview", null)));
        await RunSucceedsAsync(owner, id, await Ok<JsonElement>(await owner.PostAsJsonAsync($"/api/projects/{id}/environments/testing/promotion", new { commit = head, confirmed = true }, Json)));
        await StartAsync(owner, id, "testing");
        var runtime = await Ok<JsonElement>(await viewer.GetAsync($"/api/projects/{id}/environments/testing/runtime"));
        Assert.Equal("Viewer", runtime.GetProperty("role").GetString());
        Assert.Equal("Running", runtime.GetProperty("app").GetProperty("status").GetString());
        Assert.Contains(runtime.GetProperty("views").EnumerateArray(), v => v.GetProperty("name").GetString() == "Order entry");
        var lineModel = runtime.GetProperty("models").EnumerateArray().Single(m => m.GetProperty("name").GetString() == "OrderLine");
        var orders = runtime.GetProperty("models").EnumerateArray().Single(m => m.GetProperty("name").GetString() == "Order").GetProperty("route").GetString();
        var lines = lineModel.GetProperty("route").GetString();
        Assert.Equal("api/shop/order-line", lines);
        Assert.Equal("OrderId", lineModel.GetProperty("relations")[0].GetProperty("foreignKey").GetString());

        // The Editor creates an order and a line through the Testing app.
        var order = await Ok<JsonElement>(await editor.PostAsJsonAsync($"/apps/{id}/testing/{orders}", new { number = "T-1", customer = "Ada" }, Json));
        var orderId = order.GetProperty("id").GetString();
        await Ok<JsonElement>(await editor.PostAsJsonAsync($"/apps/{id}/testing/{lines}", new { product = "Lamp", quantity = 2, orderId }, Json));
        await Ok<JsonElement>(await editor.PostAsJsonAsync($"/apps/{id}/testing/{orders}", new { number = "T-2" }, Json));

        // The Viewer finds the order's lines, as the page does, but can't add one.
        var found = await Ok<JsonElement>(await viewer.PostAsJsonAsync($"/apps/{id}/testing/{lines}/query", new
        {
            filter = new { kind = "group", logic = "And", children = new[] { new { kind = "condition", field = "OrderId", @operator = "Equals", value = orderId } } },
            sort = new[] { new { field = "Product", descending = false } },
            take = 25
        }, Json));
        Assert.Equal(1, found.GetProperty("total").GetInt32());
        Assert.Equal("Lamp", found.GetProperty("items")[0].GetProperty("product").GetString());
        Assert.Equal(orderId, found.GetProperty("items")[0].GetProperty("orderId").GetString());
        var sorted = await Ok<JsonElement>(await viewer.PostAsJsonAsync($"/apps/{id}/testing/{orders}/query",
            new { sort = new[] { new { field = "Number", descending = true } }, take = 1 }, Json));
        Assert.Equal(2, sorted.GetProperty("total").GetInt32());
        Assert.Equal("T-2", sorted.GetProperty("items")[0].GetProperty("number").GetString());
        await Problem(await viewer.PostAsJsonAsync($"/apps/{id}/testing/{lines}", new { product = "Chair", quantity = 1, orderId }, Json), 403, "forbidden");
        Assert.Equal(HttpStatusCode.BadRequest, (await viewer.PostAsJsonAsync($"/apps/{id}/testing/{lines}/query", new { sort = new[] { new { field = "Missing" } } }, Json)).StatusCode);

        // Development has none of it.
        var development = await Ok<JsonElement>(await viewer.PostAsJsonAsync($"/apps/{id}/development/{orders}/query", new { take = 10 }, Json));
        Assert.Equal(0, development.GetProperty("total").GetInt32());
    }

    private static async Task StartAsync(HttpClient client, string id, string environment)
        => await RunSucceedsAsync(client, id, await Ok<JsonElement>(await client.PostAsync($"/api/projects/{id}/environments/{environment}/app/start", null)));
}
