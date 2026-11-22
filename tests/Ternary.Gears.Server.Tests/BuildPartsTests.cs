using System.Net.Http.Json;
using System.Text.Json;
using Ternary.Gears.Licensing;
using static Ternary.Gears.Server.Tests.GearsApp;

namespace Ternary.Gears.Server.Tests;

/// <summary>
/// Project-Build-Plan step 2: on Development a save doesn't restart what's running; Build does,
/// and only what reads files that changed. A page needs nothing; Converters need the running API,
/// which Build restarts on the head without compiling the project.
/// </summary>
[Trait("Category", "Integration")]
public class BuildPartsTests
{
    [Fact]
    public async Task Build_restarts_only_the_running_parts_whose_files_changed()
    {
        using var app = new GearsApp(Edition.Enterprise);
        var owner = await app.ActivateAsync();
        var id = (await Ok<JsonElement>(await owner.PostAsJsonAsync("/api/projects", new { name = "Parts Shop", provider = "SqlLite" }, Json))).GetProperty("id").GetString()!;
        await SaveModelAsync(owner, id, new { models = new[] { new { name = "Order", properties = new object[] { new { name = "Number", type = "String", maxLength = 20 } } } } });
        var env = $"/api/projects/{id}/environments/development";
        await RunSucceedsAsync(owner, id, await Ok<JsonElement>(await owner.PostAsync($"{env}/app/start", null)));
        async Task<string?> RunningAsync() => (await Ok<JsonElement>(await owner.GetAsync($"{env}/app"))).GetProperty("commit").GetString();
        async Task<string?> HeadAsync() => (await Ok<JsonElement>(await owner.GetAsync($"/api/projects/{id}/model"))).GetProperty("document").GetProperty("baseCommit").GetString();
        async Task<JsonElement> PreviewAsync() => await Ok<JsonElement>(await owner.GetAsync($"/api/projects/{id}/build"));
        await WaitForAsync(async () => await RunningAsync() == await HeadAsync());
        Assert.False((await PreviewAsync()).GetProperty("needed").GetBoolean());

        // A page: the running API doesn't read it, so nothing waits for a build.
        await Ok<JsonElement>(await owner.PutAsJsonAsync($"/api/projects/{id}/pages/Home", new { page = new { name = "Home", components = Array.Empty<object>() } }, Json));
        Assert.Empty((await PreviewAsync()).GetProperty("parts").EnumerateArray());

        // Converters: the API reads them. Saved, the running API stays on its commit; Build restarts it.
        var before = await RunningAsync();
        await Ok<JsonElement>(await owner.PutAsJsonAsync($"/api/projects/{id}/converters", new
        {
            converters = new[] { new { name = "German money", output = "Decimal", culture = "de-DE", trim = true } }
        }, Json));
        var preview = await PreviewAsync();
        var part = Assert.Single(preview.GetProperty("parts").EnumerateArray());
        Assert.Equal(("Api", true, 0), (part.GetProperty("part").GetString(), part.GetProperty("running").GetBoolean(), preview.GetProperty("saves").GetInt32()));
        await Task.Delay(3000);
        Assert.Equal(before, await RunningAsync());

        await RunSucceedsAsync(owner, id, await Ok<JsonElement>(await owner.PostAsJsonAsync($"/api/projects/{id}/build", new { confirmed = false }, Json)));
        await WaitForAsync(async () =>
        {
            var status = await Ok<JsonElement>(await owner.GetAsync($"{env}/app"));
            return status.GetProperty("status").GetString() == "Running" && status.GetProperty("commit").GetString() == await HeadAsync();
        });
        var after = await PreviewAsync();
        Assert.False(after.GetProperty("needed").GetBoolean(), after.GetRawText());
        await Ok<JsonElement>(await owner.PostAsync($"{env}/app/stop", null));
    }
}
