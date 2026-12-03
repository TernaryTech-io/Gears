using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Ternary.Gears.Licensing;
using static Ternary.Gears.Server.Tests.GearsApp;

namespace Ternary.Gears.Server.Tests;

/// <summary>
/// Api Keys: who makes, sees and revokes them, and how the app proxy takes them. The app isn't
/// started: a key the proxy lets through gets 503 (the app isn't running) rather than 401 or 403.
/// </summary>
public class ApiKeysTests
{
    private const string Products = "api/online-shop/product";

    private static async Task<(string Id, string Key)> MakeAsync(HttpClient client, string project, string environment, string kind, string name)
    {
        var made = await Ok<JsonElement>(await client.PostAsJsonAsync($"/api/projects/{project}/environments/{environment}/api-keys", new { kind, name }, Json));
        return (made.GetProperty("record").GetProperty("id").GetString()!, made.GetProperty("key").GetString()!);
    }

    private static HttpRequestMessage Call(HttpMethod method, string url, string bearer)
    {
        var request = new HttpRequestMessage(method, url);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", bearer);
        if (method == HttpMethod.Post)
            request.Content = JsonContent.Create(new { name = "Lamp" });
        return request;
    }

    [Fact]
    public async Task Keys_are_made_seen_and_revoked_by_role()
    {
        using var app = new GearsApp(Edition.Enterprise);
        var owner = await app.ActivateAsync();
        var id = (await Ok<JsonElement>(await owner.PostAsJsonAsync("/api/projects", new { name = "Online Shop", provider = "SqlLite" }, Json))).GetProperty("id").GetString()!;
        await AddEnvironmentsAsync(owner, id, "Production");
        var builder = await MemberAsync(app, owner, id, "builder@example.com", "Builder");
        var viewer = await MemberAsync(app, owner, id, "viewer@example.com", "Viewer");
        var keys = $"/api/projects/{id}/environments/development/api-keys";

        // Any member makes their own key; only Builders make service keys.
        var (viewerKeyId, viewerKey) = await MakeAsync(viewer, id, "development", "User", "My script");
        Assert.StartsWith("gak_", viewerKey);
        await Problem(await viewer.PostAsJsonAsync(keys, new { kind = "Service", name = "Sync" }, Json), 403, "forbidden");
        await Problem(await viewer.PostAsJsonAsync(keys, new { kind = "User", name = " " }, Json), 400, "validation");
        var (serviceId, _) = await MakeAsync(builder, id, "development", "Service", "Order sync");
        await MakeAsync(builder, id, "development", "User", "Builder's script");
        await Problem(await builder.PostAsJsonAsync($"/api/projects/{id}/environments/staging/api-keys", new { kind = "User", name = "x" }, Json), 404, "not_found");

        // Each sees their own; Builders service keys; Owners everything. The key itself is never listed.
        string Names(JsonElement list) => string.Join(",", list.EnumerateArray().Select(k => k.GetProperty("name").GetString()).Order());
        Assert.Equal("My script", Names(await Ok<JsonElement>(await viewer.GetAsync(keys))));
        Assert.Equal("Builder's script,Order sync", Names(await Ok<JsonElement>(await builder.GetAsync(keys))));
        var all = await Ok<JsonElement>(await owner.GetAsync(keys));
        Assert.Equal("Builder's script,My script,Order sync", Names(all));
        Assert.DoesNotContain(viewerKey, all.GetRawText());
        Assert.Empty((await Ok<JsonElement>(await owner.GetAsync($"/api/projects/{id}/environments/production/api-keys"))).EnumerateArray());

        // Revoking: not someone else's user key, unless an Owner; service keys by Builders.
        await Problem(await builder.DeleteAsync($"{keys}/{viewerKeyId}"), 403, "forbidden");
        await Problem(await viewer.DeleteAsync($"{keys}/{serviceId}"), 403, "forbidden");
        Assert.Equal(HttpStatusCode.NoContent, (await builder.DeleteAsync($"{keys}/{serviceId}")).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await owner.DeleteAsync($"{keys}/{viewerKeyId}")).StatusCode);
        Assert.Equal("Builder's script", Names(await Ok<JsonElement>(await owner.GetAsync(keys))));
    }

    [Fact]
    public async Task The_app_proxy_takes_keys_by_tier_and_refuses_cli_tokens()
    {
        using var app = new GearsApp(Edition.Enterprise);
        var owner = await app.ActivateAsync();
        var id = (await Ok<JsonElement>(await owner.PostAsJsonAsync("/api/projects", new { name = "Online Shop", provider = "SqlLite" }, Json))).GetProperty("id").GetString()!;
        await AddEnvironmentsAsync(owner, id, "Production");
        var viewer = await MemberAsync(app, owner, id, "viewer@example.com", "Viewer");
        var (_, service) = await MakeAsync(owner, id, "development", "Service", "Order sync");
        var (_, viewerKey) = await MakeAsync(viewer, id, "development", "User", "My script");
        var anonymous = app.CreateClient();
        var url = $"/apps/{id}/development/{Products}";

        // Let through (the app isn't running): a service key reads and writes; a Viewer's key reads.
        await Problem(await anonymous.SendAsync(Call(HttpMethod.Get, url, service)), 503, "unavailable");
        await Problem(await anonymous.SendAsync(Call(HttpMethod.Post, url, service)), 503, "unavailable");
        await Problem(await anonymous.SendAsync(Call(HttpMethod.Get, url, viewerKey)), 503, "unavailable");
        // A Viewer's key can't write: their role applies.
        await Problem(await anonymous.SendAsync(Call(HttpMethod.Post, url, viewerKey)), 403, "forbidden");

        // Another environment's app, an unknown key, and a CLI token are refused.
        await Problem(await anonymous.SendAsync(Call(HttpMethod.Get, $"/apps/{id}/production/{Products}", service)), 403, "forbidden");
        await Problem(await anonymous.SendAsync(Call(HttpMethod.Get, url, "gak_not-a-key")), 401, "unauthorized");
        var token = (await Ok<JsonElement>(await owner.PostAsJsonAsync("/api/tokens", new { name = "cli" }, Json))).GetProperty("token").GetString()!;
        await Problem(await anonymous.SendAsync(Call(HttpMethod.Get, url, token)), 403, "forbidden");
        // No credentials at all.
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync(url)).StatusCode);

        // A key reaches only apps, never the rest of Gears' API.
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.SendAsync(Call(HttpMethod.Get, "/api/projects", service))).StatusCode);

        // Removed from the project: their key stops working.
        var members = await Ok<JsonElement>(await owner.GetAsync($"/api/projects/{id}/members"));
        var viewerId = members.EnumerateArray().First(m => m.GetProperty("email").GetString() == "viewer@example.com").GetProperty("userId").GetString();
        await owner.DeleteAsync($"/api/projects/{id}/members/{viewerId}");
        Assert.Equal(HttpStatusCode.NotFound, (await anonymous.SendAsync(Call(HttpMethod.Get, url, viewerKey))).StatusCode);
    }

    [Fact]
    public async Task The_short_address_takes_the_project_from_the_key()
    {
        using var app = new GearsApp(Edition.Enterprise);
        var owner = await app.ActivateAsync();
        var id = (await Ok<JsonElement>(await owner.PostAsJsonAsync("/api/projects", new { name = "Online Shop", provider = "SqlLite" }, Json))).GetProperty("id").GetString()!;
        await AddEnvironmentsAsync(owner, id, "Production");
        var (_, service) = await MakeAsync(owner, id, "development", "Service", "Order sync");
        var anonymous = app.CreateClient();
        // /{environment}/api/{interface}/{model}: no project in it; the key is the project's.
        var url = $"/development/{Products}";

        // Let through to the project's app (which isn't running), reading and writing.
        await Problem(await anonymous.SendAsync(Call(HttpMethod.Get, url, service)), 503, "unavailable");
        await Problem(await anonymous.SendAsync(Call(HttpMethod.Post, url, service)), 503, "unavailable");
        await Problem(await anonymous.SendAsync(Call(HttpMethod.Get, $"{url}/0123456789abcdef01234567", service)), 503, "unavailable");

        // The key is for Development: Production's API refuses it.
        await Problem(await anonymous.SendAsync(Call(HttpMethod.Get, $"/production/{Products}", service)), 403, "forbidden");
        // Only Api Keys: none, an unknown one, and a CLI token are refused.
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync(url)).StatusCode);
        await Problem(await anonymous.SendAsync(Call(HttpMethod.Get, url, "gak_not-a-key")), 401, "unauthorized");
        var token = (await Ok<JsonElement>(await owner.PostAsJsonAsync("/api/tokens", new { name = "cli" }, Json))).GetProperty("token").GetString()!;
        await Problem(await anonymous.SendAsync(Call(HttpMethod.Get, url, token)), 401, "unauthorized");
        // The app's builder routes stay closed.
        await Problem(await anonymous.SendAsync(Call(HttpMethod.Get, "/development/api/online-shop/builder/tables", service)), 403, "forbidden");

        // Gears' own API and the Studio's pages are unaffected.
        Assert.Equal(HttpStatusCode.OK, (await owner.GetAsync("/api/projects")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.SendAsync(Call(HttpMethod.Get, "/api/projects", service))).StatusCode);
        // The long address still works for keys too.
        await Problem(await anonymous.SendAsync(Call(HttpMethod.Get, $"/apps/development/online-shop/{Products}", service)), 503, "unavailable");
    }

    [Fact]
    public async Task The_address_itself_opens_the_apps_pages()
    {
        using var app = new GearsApp(Edition.Enterprise);
        var owner = await app.ActivateAsync();
        var id = (await Ok<JsonElement>(await owner.PostAsJsonAsync("/api/projects", new { name = "Project Tracker", provider = "SqlLite" }, Json))).GetProperty("id").GetString()!;
        var browser = app.CreateClient(new Microsoft.AspNetCore.Mvc.Testing.WebApplicationFactoryClientOptions { AllowAutoRedirect = false });

        // The address the Environments page shows, with or without its slash, goes to the Studio's app.
        foreach (var address in new[] { "/apps/development/project-tracker/", "/apps/development/project-tracker" })
        {
            var opened = await browser.GetAsync(address);
            Assert.Equal(HttpStatusCode.Redirect, opened.StatusCode);
            Assert.Equal($"/projects/{id}/app/development", opened.Headers.Location!.OriginalString);
        }
        // Anything under it is still the app's: its API, here not running.
        await Problem(await owner.GetAsync($"/apps/development/project-tracker/{Products.Replace("online-shop", "project-tracker")}"), 503, "unavailable");
        // An unknown app is still not found.
        await Problem(await browser.GetAsync("/apps/development/no-such-app/"), 404, "not_found");
    }
}
