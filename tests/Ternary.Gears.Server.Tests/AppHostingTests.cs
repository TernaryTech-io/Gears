using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using Ternary.Gears.Licensing;
using static Ternary.Gears.Server.Tests.GearsApp;

namespace Ternary.Gears.Server.Tests;

/// <summary>
/// Phase 6, milestone 2: Gears runs each environment's app and proxies it. An Editor creates a
/// record through the proxy and a Viewer reads it but can't write; the builder routes and
/// strangers are refused; Testing runs on its own database; a saved change restarts the running
/// Development app on the new commit. Real builds and app processes; needs the local package
/// feed. A few minutes.
/// </summary>
[Trait("Category", "Integration")]
public class AppHostingTests
{
    private const string Products = "api/online-shop/product";

    [Fact]
    public async Task Apps_run_behind_the_role_checking_proxy()
    {
        Assert.SkipUnless(Directory.Exists(Path.Combine(GearsRoot, "artifacts", "packages")), "Run build/pack-local.ps1 first.");
        using var app = new GearsApp(Edition.Enterprise);
        var owner = await app.ActivateAsync();
        var id = (await Ok<JsonElement>(await owner.PostAsJsonAsync("/api/projects", new { name = "Online Shop", provider = "SqlLite" }, Json))).GetProperty("id").GetString()!;
        await AddEnvironmentsAsync(owner, id, "Testing", "Production");
        await SaveModelAsync(owner, id, new
        {
            models = new[] { new
            {
                name = "Product", relations = Array.Empty<object>(),
                properties = new object[] { new { name = "Name", type = "String", nullable = false, required = true, maxLength = 200 } }
            } }
        });
        var editor = await MemberAsync(app, owner, id, "editor@example.com", "Editor");
        var viewer = await MemberAsync(app, owner, id, "viewer@example.com", "Viewer");

        // Not running yet.
        var status = await Ok<JsonElement>(await viewer.GetAsync($"/api/projects/{id}/environments/development/app"));
        Assert.Equal("Stopped", status.GetProperty("status").GetString());
        await Problem(await viewer.GetAsync($"/apps/{id}/development/{Products}"), 503, "unavailable");
        await Problem(await viewer.PostAsync($"/api/projects/{id}/environments/development/app/start", null), 403, "forbidden");

        await StartAsync(owner, id, "development");
        status = await Ok<JsonElement>(await viewer.GetAsync($"/api/projects/{id}/environments/development/app"));
        Assert.Equal("Running", status.GetProperty("status").GetString());
        Assert.Equal("/apps/development/online-shop/", status.GetProperty("address").GetString());

        // A workflow listening for new products (Automation A7, step 4b).
        await Ok<JsonElement>(await owner.PostAsJsonAsync($"/api/projects/{id}/workflows", new
        {
            workflow = new
            {
                name = "new-products",
                nodes = new object[] { new { id = "changed", type = "RecordChangedTrigger", settings = (object)new { model = "Product", change = "created" } } },
                connections = Array.Empty<object>()
            }
        }, Json));
        // Saving it doesn't restart the app, which doesn't read workflows.
        await Task.Delay(1500);
        Assert.Equal("Running", (await Ok<JsonElement>(await viewer.GetAsync($"/api/projects/{id}/environments/development/app"))).GetProperty("status").GetString());

        // Editors write, Viewers read.
        var created = await editor.PostAsJsonAsync($"/apps/{id}/development/{Products}", new { name = "Lamp" }, Json);
        Assert.True(created.StatusCode == HttpStatusCode.Created, await created.Content.ReadAsStringAsync());
        // The write through the proxy started it.
        await WaitForAsync(async () => (await Ok<JsonElement>(await owner.GetAsync($"/api/projects/{id}/workflows/runs?workflow=new-products"))).EnumerateArray()
            .Any(r => r.GetProperty("status").GetString() == "Completed" && r.GetProperty("trigger").GetString()!.Contains("Created")));
        Assert.False(created.Headers.Contains("Set-Cookie"));
        var list = await Ok<JsonElement>(await viewer.GetAsync($"/apps/{id}/development/{Products}"));
        Assert.Equal(["Lamp"], list.EnumerateArray().Select(p => p.GetProperty("name").GetString()));
        await Problem(await viewer.PostAsJsonAsync($"/apps/{id}/development/{Products}", new { name = "Chair" }, Json), 403, "forbidden");
        // Gears manages the database; strangers and anonymous callers get nothing.
        await Problem(await owner.DeleteAsync($"/apps/{id}/development/api/online-shop/builder/database"), 403, "forbidden");
        var stranger = await MemberAsync(app, owner, null, "stranger@example.com", null);
        Assert.Equal(HttpStatusCode.NotFound, (await stranger.GetAsync($"/apps/{id}/development/{Products}")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await app.CreateClient().GetAsync($"/apps/{id}/development/{Products}")).StatusCode);

        // The app's output, for Builders.
        var logs = await Ok<JsonElement>(await owner.GetAsync($"/api/projects/{id}/environments/development/app/logs"));
        Assert.Contains(logs.GetProperty("lines").EnumerateArray(), l => l.GetProperty("text").GetString()!.Contains("Starting on"));
        await Problem(await viewer.GetAsync($"/api/projects/{id}/environments/development/app/logs"), 403, "forbidden");

        // Testing runs its own app on its own database.
        var commit = (await Ok<JsonElement>(await owner.GetAsync($"/api/projects/{id}/environments/development"))).GetProperty("appliedCommit").GetString();
        await RunSucceedsAsync(owner, id, await Ok<JsonElement>(await owner.PostAsync($"/api/projects/{id}/environments/testing/promotion/preview", null)));
        await RunSucceedsAsync(owner, id, await Ok<JsonElement>(await owner.PostAsJsonAsync($"/api/projects/{id}/environments/testing/promotion", new { commit, confirmed = true }, Json)));
        await StartAsync(owner, id, "testing");
        Assert.Empty((await Ok<JsonElement>(await viewer.GetAsync($"/apps/{id}/testing/{Products}"))).EnumerateArray());
        Assert.Equal(HttpStatusCode.Created, (await editor.PostAsJsonAsync($"/apps/{id}/testing/{Products}", new { name = "Testing only" }, Json)).StatusCode);
        list = await Ok<JsonElement>(await viewer.GetAsync($"/apps/{id}/development/{Products}"));
        Assert.Equal(["Lamp"], list.EnumerateArray().Select(p => p.GetProperty("name").GetString()));

        // A saved change restarts the running Development app on the new commit.
        var model = await Ok<JsonElement>(await owner.GetAsync($"/api/projects/{id}/model"));
        var document = JsonNode.Parse(model.GetProperty("document").GetRawText())!;
        document["models"]![0]!["properties"]!.AsArray().Add(new JsonObject { ["name"] = "Color", ["type"] = "String", ["nullable"] = true });
        await SaveModelAsync(owner, id, JsonDocument.Parse(document.ToJsonString()).RootElement);
        var head = (await Ok<JsonElement>(await owner.GetAsync($"/api/projects/{id}/environments/development"))).GetProperty("appliedCommit").GetString();
        await WaitForAsync(async () =>
        {
            var app = await Ok<JsonElement>(await owner.GetAsync($"/api/projects/{id}/environments/development/app"));
            return app.GetProperty("status").GetString() == "Running" && app.GetProperty("commit").GetString() == head;
        });
        var colored = await Ok<JsonElement>(await editor.PostAsJsonAsync($"/apps/{id}/development/{Products}", new { name = "Red lamp", color = "Red" }, Json));
        Assert.Equal("Red", colored.GetProperty("color").GetString());

        // Stopped apps stay stopped.
        await Ok<JsonElement>(await owner.PostAsync($"/api/projects/{id}/environments/development/app/stop", null));
        await Problem(await viewer.GetAsync($"/apps/{id}/development/{Products}"), 503, "unavailable");
        Assert.False((await Ok<JsonElement>(await owner.GetAsync($"/api/projects/{id}/environments/development/app"))).GetProperty("wanted").GetBoolean());
    }

    private static async Task StartAsync(HttpClient client, string id, string environment)
        => await RunSucceedsAsync(client, id, await Ok<JsonElement>(await client.PostAsync($"/api/projects/{id}/environments/{environment}/app/start", null)));
}
