using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Ternary.Gears.Licensing;
using static Ternary.Gears.Server.Tests.GearsApp;

namespace Ternary.Gears.Server.Tests;

/// <summary>
/// Project-Build-Plan step 1: a model saved without building is committed, and nothing is compiled
/// or migrated: Development's built commit stays, and a page saved meanwhile doesn't move it (so
/// promotion takes only built commits). Build builds every save since, after confirming risky
/// changes; then the database has the new model, and the head is built.
/// </summary>
[Trait("Category", "Integration")]
public class SaveWithoutBuildTests
{
    private static object Model(bool customer, bool orderNumber) => new
    {
        models = new object[]
        {
            new { name = "Order", properties = orderNumber ? new object[] { new { name = "Number", type = "String", maxLength = 20 } } : [] },
        }.Concat(customer ? [new { name = "Customer", properties = new object[] { new { name = "Name", type = "String", maxLength = 50 } } }] : []).ToArray()
    };

    [Fact]
    public async Task Saves_wait_for_a_build_which_confirms_risky_changes_and_builds_them_all()
    {
        using var app = new GearsApp(Edition.Enterprise);
        var owner = await app.ActivateAsync();
        var id = (await Ok<JsonElement>(await owner.PostAsJsonAsync("/api/projects", new { name = "Build Shop", provider = "SqlLite" }, Json))).GetProperty("id").GetString()!;
        await SaveModelAsync(owner, id, Model(customer: false, orderNumber: true));
        async Task<JsonElement> ModelAsync() => await Ok<JsonElement>(await owner.GetAsync($"/api/projects/{id}/model"));
        async Task<JsonElement> PreviewAsync() => await Ok<JsonElement>(await owner.GetAsync($"/api/projects/{id}/build"));
        var built = (await PreviewAsync()).GetProperty("builtCommit").GetString();
        Assert.Equal((await ModelAsync()).GetProperty("document").GetProperty("baseCommit").GetString(), built);
        async Task<bool> CustomersReadAsync() => (await owner.PostAsJsonAsync($"/api/projects/{id}/query/run",
            new { source = "Customer", columns = new[] { "Name" }, skip = 0, take = 1 }, Json)).IsSuccessStatusCode;
        async Task SaveAsync(object model)
        {
            var document = JsonDocument.Parse(JsonSerializer.Serialize(model, Json)).RootElement.Clone();
            var current = await ModelAsync();
            var withBase = JsonSerializer.SerializeToNode(document, Json)!.AsObject();
            withBase["baseCommit"] = current.GetProperty("document").GetProperty("baseCommit").GetString();
            // Keep the models' names as they were, so they're matched rather than made again.
            foreach (var m in withBase["models"]!.AsArray())
                m!["originalName"] = (string?)m["name"];
            foreach (var p in withBase["models"]!.AsArray().SelectMany(m => m!["properties"]!.AsArray()))
                p!["originalName"] = (string?)p["name"];
            var saved = await Ok<JsonElement>(await owner.PutAsJsonAsync($"/api/projects/{id}/model", new { document = withBase, confirmed = false, build = false }, Json));
            await RunSucceedsAsync(owner, id, saved);
        }

        // Saved, not built: a Customer model, whose table isn't there yet.
        await SaveAsync(Model(customer: true, orderNumber: true));
        var preview = await PreviewAsync();
        Assert.Equal((built, 1, false), (preview.GetProperty("builtCommit").GetString(), preview.GetProperty("saves").GetInt32(), preview.GetProperty("needsConfirmation").GetBoolean()));
        Assert.False(await CustomersReadAsync());

        // A page saved meanwhile is committed, but Development stays built at its last build.
        await Ok<JsonElement>(await owner.PutAsJsonAsync($"/api/projects/{id}/pages/Home", new { page = new { name = "Home", components = Array.Empty<object>() } }, Json));
        Assert.Equal(built, (await PreviewAsync()).GetProperty("builtCommit").GetString());

        // A risky change saved too (Order loses its Number): it's confirmed at the build, not the save.
        await SaveAsync(Model(customer: true, orderNumber: false));
        preview = await PreviewAsync();
        Assert.Equal((2, true), (preview.GetProperty("saves").GetInt32(), preview.GetProperty("needsConfirmation").GetBoolean()));
        Assert.Contains(preview.GetProperty("changes").EnumerateArray(), c => c.GetProperty("risk").GetString() != "Safe");
        var refused = await owner.PostAsJsonAsync($"/api/projects/{id}/build", new { confirmed = false }, Json);
        Assert.Equal(HttpStatusCode.Conflict, refused.StatusCode);
        Assert.Contains("confirmation_required", await refused.Content.ReadAsStringAsync());
        Assert.Equal(HttpStatusCode.Conflict, (await owner.PostAsync($"/api/projects/{id}/environments/development/update", null)).StatusCode);

        // Built: both saves, one migration; the Customer table is there, and the head is built.
        await RunSucceedsAsync(owner, id, await Ok<JsonElement>(await owner.PostAsJsonAsync($"/api/projects/{id}/build", new { confirmed = true }, Json)));
        preview = await PreviewAsync();
        Assert.Equal(0, preview.GetProperty("saves").GetInt32());
        Assert.Equal((await ModelAsync()).GetProperty("document").GetProperty("baseCommit").GetString(), preview.GetProperty("builtCommit").GetString());
        Assert.True(await CustomersReadAsync());

        // Nothing pending: a page save moves Development along again.
        await Ok<JsonElement>(await owner.PutAsJsonAsync($"/api/projects/{id}/pages/Home", new { page = new { name = "Home", components = Array.Empty<object>(), props = new { title = "Home" } }, originalName = "Home" }, Json));
        Assert.Equal((await ModelAsync()).GetProperty("document").GetProperty("baseCommit").GetString(), (await PreviewAsync()).GetProperty("builtCommit").GetString());
    }
}
