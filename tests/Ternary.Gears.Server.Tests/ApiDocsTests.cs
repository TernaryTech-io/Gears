using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Ternary.Data;
using Ternary.Gears.Licensing;
using Ternary.Gears.Records;
using static Ternary.Gears.Server.Tests.GearsApp;

namespace Ternary.Gears.Server.Tests;

/// <summary>
/// The API documentation (Api-Documentation-Plan.md, step 2): Gears builds and keeps an
/// environment's OpenAPI document; members read it, and anyone does once <c>.gears/api.json</c>
/// publishes it.
/// </summary>
public class ApiDocsTests
{
    [Fact]
    public async Task Documentation_is_built_kept_and_published_by_the_api_settings()
    {
        Assert.SkipUnless(Directory.Exists(Path.Combine(GearsRoot, "artifacts", "packages")), "Run build/pack-local.ps1 first.");
        using var app = new GearsApp(Edition.Enterprise);
        var owner = await app.ActivateAsync();
        var id = (await Ok<JsonElement>(await owner.PostAsJsonAsync("/api/projects", new { name = "Online Shop", provider = "SqlLite" }, Json))).GetProperty("id").GetString()!;
        await AddEnvironmentsAsync(owner, id, "Production");
        var builder = await MemberAsync(app, owner, id, "builder@example.com", "Builder");
        var viewer = await MemberAsync(app, owner, id, "viewer@example.com", "Viewer");
        var anonymous = app.CreateClient();
        var docs = $"/api/projects/{id}/environments/development/api-docs";

        // Before the first commit there's nothing to document.
        var none = await Ok<JsonElement>(await viewer.GetAsync(docs));
        Assert.False(none.GetProperty("published").GetBoolean());
        Assert.Equal(JsonValueKind.Null, none.GetProperty("spec").ValueKind);

        await SaveModelAsync(owner, id, new
        {
            models = new[] { new
            {
                name = "Product", relations = Array.Empty<object>(),
                properties = new object[] { new { name = "Name", type = "String", nullable = false, required = true, maxLength = 200 } }
            } }
        });
        var stub = (await Ok<JsonElement>(await owner.GetAsync($"/api/projects/{id}/app-stub"))).GetProperty("stub").GetString()!;
        var published = $"/docs/development/{stub}/openapi.json";

        // Not published: members read it (and download it); anyone else gets 404.
        await Problem(await anonymous.GetAsync(published), 404, "not_found");
        var read = await Ok<JsonElement>(await viewer.GetAsync(docs));
        Assert.False(read.GetProperty("published").GetBoolean());
        Assert.Equal($"/docs/development/{stub}", read.GetProperty("address").GetString());
        Assert.StartsWith("v", read.GetProperty("release").GetString());
        var spec = read.GetProperty("spec");
        Assert.Equal("Online Shop API", spec.GetProperty("info").GetProperty("title").GetString());
        Assert.True(spec.GetProperty("paths").TryGetProperty("/online-shop/product/{key}", out _));
        var applied = (await Ok<JsonElement>(await owner.GetAsync($"/api/projects/{id}/environments/development"))).GetProperty("appliedCommit").GetString();
        Assert.Equal(applied, read.GetProperty("commit").GetString());
        var yaml = await viewer.GetAsync($"{docs}/openapi.yaml");
        Assert.Equal(HttpStatusCode.OK, yaml.StatusCode);
        Assert.Equal("application/yaml", yaml.Content.Headers.ContentType!.MediaType);
        Assert.StartsWith("openapi: ", (await yaml.Content.ReadAsStringAsync()).TrimStart());

        // Builders publish it: a commit to .gears/api.json, which Development has at once.
        await Problem(await viewer.PutAsJsonAsync($"/api/projects/{id}/api-builder/documentation", new { enabled = true }, Json), 403, "forbidden");
        var state = await Ok<JsonElement>(await builder.PutAsJsonAsync($"/api/projects/{id}/api-builder/documentation", new { enabled = true }, Json));
        Assert.True(state.GetProperty("documentation").GetBoolean());
        Assert.True((await Ok<JsonElement>(await owner.GetAsync($"/api/projects/{id}/api-builder"))).GetProperty("documentation").GetBoolean());

        var response = await anonymous.GetAsync(published);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("application/json", response.Content.Headers.ContentType!.MediaType);
        Assert.Equal("attachment", response.Content.Headers.ContentDisposition!.DispositionType);
        Assert.Equal($"{stub}-development-openapi.json", response.Content.Headers.ContentDisposition.FileName?.Trim('"'));
        Assert.Equal("*", response.Headers.GetValues("Access-Control-Allow-Origin").Single());
        var tag = response.Headers.ETag!;
        Assert.Equal("Online Shop API", JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement.GetProperty("info").GetProperty("title").GetString());
        Assert.Equal(HttpStatusCode.OK, (await anonymous.GetAsync($"/docs/development/{stub}/openapi.yaml")).StatusCode);

        // Asked again with its ETag: unchanged.
        using (var again = new HttpRequestMessage(HttpMethod.Get, published))
        {
            again.Headers.IfNoneMatch.Add(tag);
            Assert.Equal(HttpStatusCode.NotModified, (await anonymous.SendAsync(again)).StatusCode);
        }

        // Production has no commit yet; no such app or environment answers the same.
        await Problem(await anonymous.GetAsync($"/docs/production/{stub}/openapi.json"), 404, "not_found");
        await Problem(await anonymous.GetAsync("/docs/development/no-such-app/openapi.json"), 404, "not_found");
        await Problem(await anonymous.GetAsync($"/docs/nowhere/{stub}/openapi.json"), 404, "not_found");

        // An API change is built ahead, as Development moves to its commit, and the document follows it.
        var saved = await Ok<JsonElement>(await owner.PutAsJsonAsync($"/api/projects/{id}/api-builder/endpoints",
            new { endpoints = new[] { new { model = "Product", include = true, create = true, read = true, update = true, delete = false } } }, Json));
        var commit = saved.GetProperty("commit").GetString();
        var db = app.Services.GetRequiredService<IDataSourceProvider<IGearsRecord, Key>>();
        await WaitForAsync(() => Task.FromResult(db.Find<GearsApiSpec>(q => q.ToList()).Any(s => s.Environment == "development" && s.Commit == commit && s.Reason == "applied")));
        using (var changed = new HttpRequestMessage(HttpMethod.Get, published))
        {
            changed.Headers.IfNoneMatch.Add(tag);
            var after = await anonymous.SendAsync(changed);
            Assert.Equal(HttpStatusCode.OK, after.StatusCode);
            var key = JsonDocument.Parse(await after.Content.ReadAsStringAsync()).RootElement.GetProperty("paths").GetProperty("/online-shop/product/{key}");
            Assert.True(key.TryGetProperty("get", out _));
            Assert.False(key.TryGetProperty("delete", out _));
        }

        // Stopping publishing: gone for anyone, still there for members.
        await Ok<JsonElement>(await builder.PutAsJsonAsync($"/api/projects/{id}/api-builder/documentation", new { enabled = false }, Json));
        await Problem(await anonymous.GetAsync(published), 404, "not_found");
        Assert.False((await Ok<JsonElement>(await viewer.GetAsync(docs))).GetProperty("published").GetBoolean());
    }

    // On Development the API Builder's settings take effect when saved, even while a model save
    // waits for a build (Development's built commit stays): the documentation leaves the call out.
    [Fact]
    public async Task On_development_a_call_turned_off_leaves_the_documentation_when_saved()
    {
        Assert.SkipUnless(Directory.Exists(PackageFeed), "Run build/pack-local.ps1 first.");
        using var app = new GearsApp(Edition.Enterprise);
        var owner = await app.ActivateAsync();
        var id = (await Ok<JsonElement>(await owner.PostAsJsonAsync("/api/projects", new { name = "Late Shop", provider = "SqlLite" }, Json))).GetProperty("id").GetString()!;
        await SaveModelAsync(owner, id, new { models = new[] { new { name = "Product", properties = new object[] { new { name = "Name", type = "String", maxLength = 50 } } } } });
        await Ok<JsonElement>(await owner.PutAsJsonAsync($"/api/projects/{id}/api-builder/documentation", new { enabled = true }, Json));
        var anonymous = app.CreateClient();
        async Task<JsonElement> ProductKeyAsync() => (await Ok<JsonElement>(await anonymous.GetAsync("/docs/development/late-shop/openapi.json")))
            .GetProperty("paths").GetProperty("/late-shop/product/{key}");
        Assert.True((await ProductKeyAsync()).TryGetProperty("delete", out _));

        // A model saved, not built: Development's built commit stays behind the head.
        var current = await Ok<JsonElement>(await owner.GetAsync($"/api/projects/{id}/model"));
        var document = JsonSerializer.SerializeToNode(current.GetProperty("document"), Json)!.AsObject();
        foreach (var m in document["models"]!.AsArray())
            m!["originalName"] = (string?)m["name"];
        document["models"]!.AsArray().Add(JsonSerializer.SerializeToNode(new { name = "Customer", properties = new object[] { new { name = "Name", type = "String", maxLength = 50 } } }, Json));
        await RunSucceedsAsync(owner, id, await Ok<JsonElement>(await owner.PutAsJsonAsync($"/api/projects/{id}/model", new { document, confirmed = false, build = false }, Json)));
        var built = (await Ok<JsonElement>(await owner.GetAsync($"/api/projects/{id}/build"))).GetProperty("builtCommit").GetString();

        // Delete turned off: saved, it's gone from the documentation, though nothing was built.
        await Ok<JsonElement>(await owner.PutAsJsonAsync($"/api/projects/{id}/api-builder/endpoints",
            new { endpoints = new[] { new { model = "Product", include = true, create = true, read = true, update = true, delete = false } } }, Json));
        Assert.Equal(built, (await Ok<JsonElement>(await owner.GetAsync($"/api/projects/{id}/build"))).GetProperty("builtCommit").GetString());
        var key = await ProductKeyAsync();
        Assert.True(key.TryGetProperty("get", out _));
        Assert.False(key.TryGetProperty("delete", out _));
    }

    [Fact]
    public async Task Environments_cant_take_the_names_of_gears_own_addresses()
    {
        using var app = new GearsApp(Edition.Enterprise);
        var owner = await app.ActivateAsync();
        var id = (await Ok<JsonElement>(await owner.PostAsJsonAsync("/api/projects", new { name = "Online Shop", provider = "SqlLite" }, Json))).GetProperty("id").GetString()!;
        foreach (var name in new[] { "Docs", "apps", "API" })
            await Problem(await owner.PostAsJsonAsync($"/api/projects/{id}/environments", new { name }, Json), 400, "validation");
        await AddEnvironmentsAsync(owner, id, "Documentation");
    }
}
