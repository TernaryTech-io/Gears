using System.Net.Http.Json;
using System.Text.Json;
using Ternary.Gears.Licensing;
using static Ternary.Gears.Server.Tests.GearsApp;

namespace Ternary.Gears.Server.Tests;

/// <summary>
/// Project-Build-Plan step 3: a build stops what runs on Development while it builds and updates
/// the database. A build that fails starts the previous version again, as it ran, rather than
/// leaving it down; one that succeeds starts it on the built commit.
/// </summary>
[Trait("Category", "Integration")]
public class BuildRestoreTests
{
    [Fact]
    public async Task A_failed_build_starts_the_previous_version_and_a_good_one_the_new()
    {
        using var app = new GearsApp(Edition.Enterprise);
        var owner = await app.ActivateAsync();
        var id = (await Ok<JsonElement>(await owner.PostAsJsonAsync("/api/projects", new { name = "Restore Shop", provider = "SqlLite" }, Json))).GetProperty("id").GetString()!;
        await SaveModelAsync(owner, id, new { models = new[] { new { name = "Order", properties = new object[] { new { name = "Number", type = "String", maxLength = 20 } } } } });
        var env = $"/api/projects/{id}/environments/development";
        await RunSucceedsAsync(owner, id, await Ok<JsonElement>(await owner.PostAsync($"{env}/app/start", null)));
        async Task<JsonElement> AppAsync() => await Ok<JsonElement>(await owner.GetAsync($"{env}/app"));
        async Task<JsonElement> ModelAsync() => await Ok<JsonElement>(await owner.GetAsync($"/api/projects/{id}/model"));
        var first = (await AppAsync()).GetProperty("commit").GetString();

        // A model saved, not built: a Customer.
        var document = JsonSerializer.SerializeToNode((await ModelAsync()).GetProperty("document"), Json)!.AsObject();
        var models = document["models"]!.AsArray();
        foreach (var m in models)
            m!["originalName"] = (string?)m["name"];
        models.Add(JsonSerializer.SerializeToNode(new { name = "Customer", properties = new object[] { new { name = "Name", type = "String", maxLength = 50 } } }, Json));
        await RunSucceedsAsync(owner, id, await Ok<JsonElement>(await owner.PutAsJsonAsync($"/api/projects/{id}/model", new { document, confirmed = false, build = false }, Json)));

        // A file that doesn't compile: the build fails, and the app it stopped runs its previous version.
        var repository = Directory.EnumerateDirectories(Path.Combine(app.DataPath, "repos")).Single(d => !d.Contains(".deleted"));
        var broken = Path.Combine(repository, "src", "RestoreShop.Models", "Broken.cs");
        await File.WriteAllTextAsync(broken, "namespace RestoreShop.Models; public class Broken { this is not C# }");
        var failed = await RunEndsAsync(owner, id, await Ok<JsonElement>(await owner.PostAsJsonAsync($"/api/projects/{id}/build", new { confirmed = false }, Json)));
        var log = failed.GetProperty("log").GetString()!;
        Assert.True(failed.GetProperty("status").GetString() == "Failed", log);
        Assert.Contains("Stopped the Development app", log);
        Assert.Contains("Starting the previous version of the Development app", log);
        var restored = await AppAsync();
        Assert.Equal(("Running", first), (restored.GetProperty("status").GetString(), restored.GetProperty("commit").GetString()));
        Assert.Contains("previous version", restored.GetProperty("message").GetString());
        Assert.Equal(1, (await Ok<JsonElement>(await owner.GetAsync($"/api/projects/{id}/build"))).GetProperty("saves").GetInt32());

        // Fixed and built: the app starts on the built commit.
        File.Delete(broken);
        var built = await RunSucceedsAsync(owner, id, await Ok<JsonElement>(await owner.PostAsJsonAsync($"/api/projects/{id}/build", new { confirmed = false }, Json)));
        Assert.Contains("Stopped the Development app", built.GetProperty("log").GetString());
        var head = (await ModelAsync()).GetProperty("document").GetProperty("baseCommit").GetString();
        await WaitForAsync(async () =>
        {
            var status = await AppAsync();
            return status.GetProperty("status").GetString() == "Running" && status.GetProperty("commit").GetString() == head;
        });
        Assert.NotEqual(first, head);
        await Ok<JsonElement>(await owner.PostAsync($"{env}/app/stop", null));
    }

    private static async Task<JsonElement> RunEndsAsync(HttpClient client, string projectId, JsonElement started)
    {
        var runId = started.GetProperty("run").GetProperty("id").GetString();
        JsonElement run;
        do
        {
            await Task.Delay(1000);
            run = await Ok<JsonElement>(await client.GetAsync($"/api/projects/{projectId}/builds/{runId}"));
        }
        while (run.GetProperty("status").GetString() is "Running" or "Queued");
        return run;
    }
}
