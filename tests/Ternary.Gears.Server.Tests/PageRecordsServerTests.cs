using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Ternary.Gears.Licensing;
using static Ternary.Gears.Server.Tests.GearsApp;

namespace Ternary.Gears.Server.Tests;

/// <summary>
/// Page-Records-Plan step 2 on the server: a one-record data item reads the record its Record id
/// names (sent by the page as $record), by Id or another field, and none without one; a saved
/// page's one-record item is read by name, as the app does, and its Record id is checked. On a CSV
/// External Data Source (rows with no app running). Real builds; needs the local package feed.
/// </summary>
[Trait("Category", "Integration")]
public class PageRecordsServerTests
{
    private const string Csv = "Customer Name;Email;Total Spent\nAda Lovelace;ada@example.com;1200.50\nAlan Turing;alan@example.com;340\nGrace Hopper;grace@example.com;75\n";

    [Fact]
    public async Task A_one_record_item_reads_the_record_its_id_names_and_none_without_one()
    {
        Assert.SkipUnless(Directory.Exists(Path.Combine(GearsRoot, "artifacts", "packages")) || Environment.GetEnvironmentVariable("GEARS_PACKAGE_FEED") is { Length: > 0 },
            "Run build/pack-local.ps1 first.");
        using var app = new GearsApp(Edition.Enterprise);
        var owner = await app.ActivateAsync();
        var id = (await Ok<JsonElement>(await owner.PostAsJsonAsync("/api/projects", new { name = "Recorded", provider = "SqlLite" }, Json))).GetProperty("id").GetString()!;
        await Ok<JsonElement>(await owner.PutAsync($"/api/projects/{id}/environments/development/data-source-files/{Uri.EscapeDataString("Customer List")}?fileName=customers.csv",
            new ByteArrayContent(Encoding.UTF8.GetBytes(Csv))));
        await SaveModelAsync(owner, id, new
        {
            models = new object[]
            {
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
            dataSources = new[] { new { name = "Customer List", kind = "Csv", csv = new { separator = ";" }, fileName = "customers.csv" } }
        });
        var data = $"/api/projects/{id}/environments/development/page-data";
        object One(string? recordId = "{{ page.params.email }}") => new
        {
            id = "d-customer", name = "customer", source = "Customer List", model = "Customer", one = true, recordId, recordField = "Email", pageRecord = true,
            filters = Array.Empty<object>()
        };
        static List<string?> Names(JsonElement result)
        {
            var index = result.GetProperty("columns").EnumerateArray().Select(c => c.GetProperty("name").GetString()).ToList().IndexOf("CustomerName");
            return [.. result.GetProperty("rows").EnumerateArray().Select(r => r[index].GetString())];
        }

        // The builder's canvas: the item itself, its Record id's value sent as $record; at most one row, however many are asked for.
        var alan = await Ok<JsonElement>(await owner.PostAsJsonAsync(data, new { definition = One(), values = new Dictionary<string, object> { ["$record"] = "alan@example.com" }, skip = 0, take = 25 }, Json));
        Assert.Equal(["Alan Turing"], Names(alan));
        var none = await Ok<JsonElement>(await owner.PostAsJsonAsync(data, new { definition = One(), skip = 0, take = 25 }, Json));
        Assert.Empty(Names(none));
        var nobody = await Ok<JsonElement>(await owner.PostAsJsonAsync(data, new { definition = One(), values = new Dictionary<string, object> { ["$record"] = "nobody@example.com" }, skip = 0, take = 25 }, Json));
        Assert.Empty(Names(nobody));

        // A saved page: its Record id is checked, and the app reads its item by name.
        var pages = $"/api/projects/{id}/pages";
        object Page(object item) => new
        {
            page = new
            {
                name = "Customer", @params = new[] { new { name = "email", type = "text" } }, data = new[] { item },
                props = new { title = "{{ page.record.CustomerName }} ({{ customer.found }})" }
            }
        };
        await Problem(await owner.PutAsJsonAsync($"{pages}/Customer", Page(One("{{ page.params.nope }}")), Json), 400, "validation");
        await Ok<JsonElement>(await owner.PutAsJsonAsync($"{pages}/Customer", Page(One()), Json));
        var saved = await Ok<JsonElement>(await owner.PostAsJsonAsync(data, new { page = "Customer", item = "customer", values = new Dictionary<string, object> { ["$record"] = "grace@example.com" }, skip = 0, take = 10 }, Json));
        Assert.Equal(["Grace Hopper"], Names(saved));
        var page = await Ok<JsonElement>(await owner.GetAsync($"{pages}/Customer"));
        var item = page.GetProperty("page").GetProperty("data")[0];
        Assert.True(item.GetProperty("one").GetBoolean());
        Assert.True(item.GetProperty("pageRecord").GetBoolean());
        Assert.False(item.TryGetProperty("keyField", out _));

        // Step 3: a filter whose value is an expression's, sent as $expr{n}; empty, it's skipped, or shows no rows.
        object Filtered(string? whenEmpty = null) => new
        {
            id = "d-list", name = "list", source = "Customer List", model = "Customer",
            filters = new object[] { new { field = "Email", @operator = "Equals", expression = "{{ page.params.email }}", whenEmpty } }
        };
        var one = await Ok<JsonElement>(await owner.PostAsJsonAsync(data, new { definition = Filtered(), values = new Dictionary<string, object> { ["$expr0"] = "ada@example.com" }, skip = 0, take = 25 }, Json));
        Assert.Equal(["Ada Lovelace"], Names(one));
        var all = await Ok<JsonElement>(await owner.PostAsJsonAsync(data, new { definition = Filtered(), skip = 0, take = 25 }, Json));
        Assert.Equal(3, Names(all).Count);
        var nothing = await Ok<JsonElement>(await owner.PostAsJsonAsync(data, new { definition = Filtered("None"), values = new Dictionary<string, object?> { ["$expr0"] = null }, skip = 0, take = 25 }, Json));
        Assert.Empty(Names(nothing));

        // Step 4: a saved query whose filter is {{ user.email }}, worked out on the server for whoever reads it.
        var mine = (await Ok<JsonElement>(await owner.PostAsJsonAsync($"/api/projects/{id}/queries", new
        {
            name = "Me", shared = true, mode = "Builder",
            definition = JsonSerializer.Serialize(new
            {
                source = "Customer", dataSource = "Customer List", columns = new[] { "CustomerName", "Email" },
                filter = new { kind = "group", logic = "And", children = new[] { new { kind = "condition", field = "Email", @operator = "Equals", value = "{{ user.email }}" } } }
            }, Json)
        }, Json))).GetProperty("id").GetString()!;
        await Ok<JsonElement>(await owner.PutAsJsonAsync($"{pages}/Me", new
        {
            page = new { name = "Me", data = new[] { new { id = "d-me", name = "me", query = mine, filters = Array.Empty<object>() } } }
        }, Json));
        var alanUser = await MemberAsync(app, owner, id, "alan@example.com", "Viewer");
        var graceUser = await MemberAsync(app, owner, id, "grace@example.com", "Viewer");
        async Task<List<string?>> ReadAsync(HttpClient who) => Names(await Ok<JsonElement>(await who.PostAsJsonAsync(data,
            new { page = "Me", item = "me", skip = 0, take = 25, timeZone = "America/New_York" }, Json)));
        Assert.Equal(["Alan Turing"], await ReadAsync(alanUser));
        Assert.Equal(["Grace Hopper"], await ReadAsync(graceUser));
        // A page can't say who's reading: a value sent for the query's filter changes nothing.
        Assert.Equal(["Grace Hopper"], Names(await Ok<JsonElement>(await graceUser.PostAsJsonAsync(data,
            new { page = "Me", item = "me", skip = 0, take = 25, values = new Dictionary<string, object> { ["user"] = "alan@example.com" } }, Json))));
    }
}
