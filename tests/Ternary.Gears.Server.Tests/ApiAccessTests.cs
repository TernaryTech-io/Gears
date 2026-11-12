using System.Net.Http.Headers;
using System.Text;
using System.Net.Http.Json;
using System.Text.Json;
using Ternary.Gears.Licensing;
using static Ternary.Gears.Server.Tests.GearsApp;

namespace Ternary.Gears.Server.Tests;

/// <summary>
/// API Builder step 3: the app proxy limits service and user keys to what the Api Endpoints offer,
/// at the environment's commit; the app's own pages aren't limited. The app isn't started: a call
/// the proxy lets through gets 503 (the app isn't running). Needs the local package feed, for the
/// model save's build.
/// </summary>
[Trait("Category", "Integration")]
public class ApiAccessTests
{
    private static HttpRequestMessage Call(HttpMethod method, string url, string? bearer)
    {
        var request = new HttpRequestMessage(method, url);
        if (bearer is not null)
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", bearer);
        if (method == HttpMethod.Post || method == HttpMethod.Put)
            request.Content = JsonContent.Create(new { name = "Lamp" });
        return request;
    }

    [Fact]
    public async Task Keys_reach_only_what_the_api_endpoints_offer()
    {
        Assert.SkipUnless(Directory.Exists(Path.Combine(GearsRoot, "artifacts", "packages")), "Run build/pack-local.ps1 first.");
        using var app = new GearsApp(Edition.Enterprise);
        var owner = await app.ActivateAsync();
        var id = (await Ok<JsonElement>(await owner.PostAsJsonAsync("/api/projects", new { name = "Online Shop", provider = "SqlLite" }, Json))).GetProperty("id").GetString()!;
        await Ok<JsonElement>(await owner.PutAsync($"/api/projects/{id}/environments/development/data-source-files/{Uri.EscapeDataString("Customer List")}?fileName=customers.csv",
            new ByteArrayContent(Encoding.UTF8.GetBytes(Csv))));
        await SaveModelAsync(owner, id, new
        {
            dataSources = new[] { new { name = "Customer List", kind = "Csv", csv = new { separator = ";" }, fileName = "customers.csv" } },
            models = new object[]
            {
                new
                {
                    name = "Product",
                    relations = new object[] { new { name = "Tags", kind = "HasMany", target = "Tag" } },
                    properties = new object[] { new { name = "Name", type = "String", nullable = false, required = true, maxLength = 200 } }
                },
                new
                {
                    name = "OrderLine", relations = Array.Empty<object>(),
                    properties = new object[] { new { name = "Quantity", type = "Int", nullable = false } }
                },
                new
                {
                    name = "Tag", relations = Array.Empty<object>(),
                    properties = new object[] { new { name = "Name", type = "String", nullable = false, required = true, maxLength = 50 } }
                },
                new
                {
                    name = "Customer", source = "Customer List",
                    properties = new object[]
                    {
                        new { name = "CustomerName", type = "String", maxLength = 255, column = 0 },
                        new { name = "TotalSpent", type = "Decimal", column = 2 }
                    }
                }
            }
        });
        var (_, service) = await MakeAsync(owner, id, "Service", "Order sync");
        var anonymous = app.CreateClient();
        var api = $"/apps/{id}/development/api/online-shop";
        async Task Expect(HttpMethod method, string path, int status, string error, string? bearer = null)
            => await Problem(await anonymous.SendAsync(Call(method, $"{api}/{path}", bearer ?? service)), status, error);

        // At the defaults every Project Database model is in, with every operation.
        await Expect(HttpMethod.Get, "product", 503, "unavailable");
        await Expect(HttpMethod.Delete, "order-line/1", 503, "unavailable");
        await Expect(HttpMethod.Get, "product/1/tags", 503, "unavailable");
        // Not a model, or not the API at all.
        await Expect(HttpMethod.Get, "supplier", 404, "not_found");
        await Problem(await anonymous.SendAsync(Call(HttpMethod.Get, $"/apps/{id}/development/swagger", service)), 404, "not_found");

        // Product can't be deleted; Tag is left out.
        await Ok<JsonElement>(await owner.PutAsJsonAsync($"/api/projects/{id}/api-builder/endpoints", new
        {
            endpoints = new object[]
            {
                new { model = "Product", include = true, create = true, read = true, update = true, delete = false },
                new { model = "Tag", include = false, create = true, read = true, update = true, delete = true }
            }
        }, Json));
        await Expect(HttpMethod.Get, "product", 503, "unavailable");
        await Expect(HttpMethod.Post, "product/query", 503, "unavailable");
        await Expect(HttpMethod.Delete, "product/1", 403, "forbidden");
        await Expect(HttpMethod.Delete, "Product?id=1", 403, "forbidden");
        // A model that's left out can't be told from one that doesn't exist, nor read through a relation.
        await Expect(HttpMethod.Get, "tag", 404, "not_found");
        await Expect(HttpMethod.Get, "product/1/tags", 404, "not_found");
        await Expect(HttpMethod.Post, "product/related/tags", 404, "not_found");
        // The file store keeps its own rules.
        await Expect(HttpMethod.Get, "files/1", 503, "unavailable");

        // A user key is limited the same way; the app's own pages aren't.
        var (_, mine) = await MakeAsync(owner, id, "User", "My script");
        await Expect(HttpMethod.Get, "tag", 404, "not_found", mine);
        await Problem(await owner.GetAsync($"{api}/tag"), 503, "unavailable");
        await Problem(await owner.DeleteAsync($"{api}/product/1"), 503, "unavailable");

        // Tag back in, read only: the relation reads, and setting it updates Product only.
        await Ok<JsonElement>(await owner.PutAsJsonAsync($"/api/projects/{id}/api-builder/endpoints", new
        {
            endpoints = new object[] { new { model = "Tag", include = true, create = false, read = true, update = false, delete = false } }
        }, Json));
        await Expect(HttpMethod.Get, "product/1/tags", 503, "unavailable");
        await Expect(HttpMethod.Put, "product/1/tags", 503, "unavailable");
        await Expect(HttpMethod.Post, "tag", 403, "forbidden");
        await Expect(HttpMethod.Post, "tag/upsert", 403, "forbidden");

        // An External Data Source's model: Gears answers it from the file, so no app is needed.
        var customers = $"/apps/{id}/development/api/customer-list/customer";
        HttpRequestMessage Request(HttpMethod method, string path, object? body = null, string? bearer = null)
        {
            var request = new HttpRequestMessage(method, $"{customers}{path}");
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", bearer ?? service);
            if (body is not null)
                request.Content = JsonContent.Create(body, options: Json);
            return request;
        }
        // Left out by default: keys can't find it, the app's pages read it, and nobody writes it.
        await Problem(await anonymous.SendAsync(Request(HttpMethod.Get, "")), 404, "not_found");
        Assert.Equal(3, (await Ok<JsonElement>(await owner.GetAsync(customers))).GetArrayLength());
        await Problem(await owner.PostAsJsonAsync(customers, new { customerName = "Edsger" }, Json), 403, "forbidden");

        await Ok<JsonElement>(await owner.PutAsJsonAsync($"/api/projects/{id}/api-builder/endpoints", new
        {
            endpoints = new object[] { new { model = "Customer", include = true, create = false, read = true, update = false, delete = false } }
        }, Json));
        var listed = await Ok<JsonElement>(await anonymous.SendAsync(Request(HttpMethod.Get, "?take=2")));
        Assert.Equal(["Ada Lovelace", "Alan Turing"], listed.EnumerateArray().Select(c => c.GetProperty("customerName").GetString()));
        var found = await Ok<JsonElement>(await anonymous.SendAsync(Request(HttpMethod.Post, "/query", new
        {
            filter = new { kind = "group", logic = "And", children = new[] { new { kind = "condition", field = "TotalSpent", @operator = "GreaterThan", value = "100" } } },
            sort = new[] { new { field = "TotalSpent", descending = false } },
            take = 10
        }, mine)));
        Assert.Equal(2, found.GetProperty("total").GetInt64());
        Assert.Equal(["Alan Turing", "Ada Lovelace"], found.GetProperty("items").EnumerateArray().Select(c => c.GetProperty("customerName").GetString()));
        // Read only, rows have no keys, and only under its own category.
        await Problem(await anonymous.SendAsync(Request(HttpMethod.Post, "", new { customerName = "Edsger" })), 403, "forbidden");
        await Problem(await anonymous.SendAsync(Request(HttpMethod.Get, "/1")), 404, "not_found");
        await Problem(await anonymous.SendAsync(Request(HttpMethod.Get, "?take=5000")), 400, "validation");
        await Expect(HttpMethod.Get, "customer", 404, "not_found");
    }

    private const string Csv = "Customer Name;Email;Total Spent\nAda Lovelace;ada@example.com;1200.50\nAlan Turing;alan@example.com;340\nGrace Hopper;grace@example.com;75\n";

    private static async Task<(string Id, string Key)> MakeAsync(HttpClient client, string project, string kind, string name)
    {
        var made = await Ok<JsonElement>(await client.PostAsJsonAsync($"/api/projects/{project}/environments/development/api-keys", new { kind, name }, Json));
        return (made.GetProperty("record").GetProperty("id").GetString()!, made.GetProperty("key").GetString()!);
    }
}
