using System.Net.Http.Json;
using System.Text.Json;
using Ternary.Gears.Licensing;
using static Ternary.Gears.Server.Tests.GearsApp;

namespace Ternary.Gears.Server.Tests;

/// <summary>
/// Authentication plan AU11 (decision 12): an environment's app given to people who aren't on the
/// project, users or server groups, who open it as Viewers and nothing of the project in the
/// Studio; and pages open to anyone signed in. No builds: the pages read no data here.
/// </summary>
public class AppGrantTests
{
    private static async Task<string> UserIdAsync(HttpClient admin, string email)
        => (await Ok<JsonElement>(await admin.GetAsync("/api/users"))).EnumerateArray()
            .Single(u => u.GetProperty("email").GetString() == email).GetProperty("id").GetString()!;

    private static async Task<string?[]> PagesAsync(HttpClient client, string runtime)
        => [.. (await Ok<JsonElement>(await client.GetAsync(runtime))).GetProperty("pages").EnumerateArray().Select(p => p.GetProperty("name").GetString()).Order()];

    private static async Task Says(HttpResponseMessage response, int status, string error, string says)
    {
        var body = await response.Content.ReadAsStringAsync();
        Assert.True((int)response.StatusCode == status, $"Expected {status}, got {(int)response.StatusCode}: {body}");
        Assert.Equal(error, JsonDocument.Parse(body).RootElement.GetProperty("error").GetString());
        Assert.Contains(says, body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task AnAppGiven_OpensAsAViewer_InItsEnvironmentOnly_AndNothingOfTheStudio()
    {
        using var app = new GearsApp(Edition.Community);
        var owner = await app.ActivateAsync();
        var id = (await Ok<JsonElement>(await owner.PostAsJsonAsync("/api/projects", new { name = "Help desk", provider = "Sqlite" }, Json))).GetProperty("id").GetString()!;
        await AddEnvironmentsAsync(owner, id, "Production");
        // File Categories make the repository without a build.
        await SaveFileCategoriesAsync(owner, id, "Documents");
        var pages = $"/api/projects/{id}/pages";
        foreach (var name in new[] { "Home", "Inside", "Welcome" })
            await Ok<JsonElement>(await owner.PutAsJsonAsync($"{pages}/{name}", new { page = new { name } }, Json));
        await GroupAsync(owner, "Staff");
        var navigation = $"/api/projects/{id}/app-builder/navigation";
        await Ok<JsonElement>(await owner.PutAsJsonAsync(navigation, new { access = new Dictionary<string, string[]> { ["Inside"] = ["Staff"] } }, Json));

        var ann = await MemberAsync(app, owner, null, "ann@example.com", null);
        var bob = await MemberAsync(app, owner, null, "bob@example.com", null);
        var annId = await UserIdAsync(owner, "ann@example.com");
        var customers = await GroupAsync(owner, "Customers", await UserIdAsync(owner, "bob@example.com"));
        var development = $"/api/projects/{id}/environments/development/runtime";
        var production = $"/api/projects/{id}/environments/production/runtime";

        // Before: nothing, and nothing listed.
        await Problem(await ann.GetAsync(development), 404, "not_found");
        var none = await Ok<JsonElement>(await ann.GetAsync("/api/apps"));
        Assert.Equal((false, 0), (none.GetProperty("studio").GetBoolean(), none.GetProperty("apps").GetArrayLength()));

        // Owners give an environment's app to a user or a group; one, not both, and an environment there is.
        var grants = $"/api/projects/{id}/app-grants";
        await Problem(await owner.PostAsJsonAsync(grants, new { environment = "development" }, Json), 400, "validation");
        await Problem(await owner.PostAsJsonAsync(grants, new { environment = "development", userId = annId, groupId = customers }, Json), 400, "validation");
        await Problem(await owner.PostAsJsonAsync(grants, new { environment = "staging", userId = annId }, Json), 404, "not_found");
        await Problem(await ann.PostAsJsonAsync(grants, new { environment = "development", userId = annId }, Json), 404, "not_found");
        var annGrant = await Ok<JsonElement>(await owner.PostAsJsonAsync(grants, new { environment = "development", userId = annId }, Json));
        Assert.Equal(annGrant.GetProperty("id").GetString(),
            (await Ok<JsonElement>(await owner.PostAsJsonAsync(grants, new { environment = "development", userId = annId }, Json))).GetProperty("id").GetString());
        await Ok<JsonElement>(await owner.PostAsJsonAsync(grants, new { environment = "production", groupId = customers }, Json));
        var listed = (await Ok<JsonElement>(await owner.GetAsync(grants))).EnumerateArray().ToList();
        Assert.Equal([("development", "ann", "ann@example.com"), ("production", "Customers", null)],
            listed.Select(g => (g.GetProperty("environment").GetString(), g.GetProperty("name").GetString(), g.GetProperty("email").GetString())).ToList());
        Assert.Equal(1, listed[1].GetProperty("members").GetInt32());

        // Ann opens Development's app as a Viewer: its pages but the one limited to Staff, and only that environment.
        var runtime = await Ok<JsonElement>(await ann.GetAsync(development));
        Assert.Equal(("Viewer", "Granted", "Help desk"), (runtime.GetProperty("role").GetString(), runtime.GetProperty("audience").GetString(), runtime.GetProperty("project").GetString()));
        Assert.Equal(["development"], runtime.GetProperty("environments").EnumerateArray().Select(e => e.GetProperty("slug").GetString()));
        Assert.Equal(["Home", "Welcome"], await PagesAsync(ann, development));
        await Problem(await ann.GetAsync(production), 404, "not_found");
        // Bob, through Customers, Production's.
        Assert.Equal("Granted", (await Ok<JsonElement>(await bob.GetAsync(production))).GetProperty("audience").GetString());
        await Problem(await bob.GetAsync(development), 404, "not_found");
        // A member sees every environment, and no audience.
        var member = await Ok<JsonElement>(await owner.GetAsync(development));
        Assert.Equal(JsonValueKind.Null, member.GetProperty("audience").ValueKind);
        Assert.Equal(2, member.GetProperty("environments").GetArrayLength());

        // Nothing of the project in the Studio.
        await Problem(await ann.GetAsync($"/api/projects/{id}"), 404, "not_found");
        await Problem(await ann.GetAsync(pages), 404, "not_found");
        await Problem(await ann.GetAsync($"/api/projects/{id}/members"), 404, "not_found");
        await Problem(await ann.GetAsync($"/api/projects/{id}/app-builder"), 404, "not_found");
        Assert.Equal(0, (await Ok<JsonElement>(await ann.GetAsync("/api/projects"))).GetArrayLength());
        // The app's files to view (past the access check: there's no database without a build), not to change.
        await Says(await ann.GetAsync($"/api/projects/{id}/environments/development/files"), 400, "validation", "no database yet");
        await Problem(await ann.PostAsJsonAsync($"/api/projects/{id}/environments/development/files/uploads", new { fileName = "a.txt", size = 1 }, Json), 403, "forbidden");
        // The app's API reaches the app (not running here), where it would otherwise be refused.
        await Says(await ann.GetAsync($"/apps/{id}/development/api/help-desk/ticket"), 503, "unavailable", "isn't running");
        await Problem(await ann.GetAsync($"/apps/{id}/production/api/help-desk/ticket"), 404, "not_found");
        await Problem(await ann.PostAsJsonAsync($"/apps/{id}/development/api/help-desk/ticket", new { }, Json), 403, "forbidden");

        // The Apps page: hers, without the Studio; the owner's, with it.
        var apps = await Ok<JsonElement>(await ann.GetAsync("/api/apps"));
        Assert.False(apps.GetProperty("studio").GetBoolean());
        var only = Assert.Single(apps.GetProperty("apps").EnumerateArray());
        Assert.Equal(("Help desk", false), (only.GetProperty("name").GetString(), only.GetProperty("member").GetBoolean()));
        Assert.Equal(["Development"], only.GetProperty("environments").EnumerateArray().Select(e => e.GetProperty("name").GetString()));
        var mine = await Ok<JsonElement>(await owner.GetAsync("/api/apps"));
        Assert.True(mine.GetProperty("studio").GetBoolean());
        Assert.True(Assert.Single(mine.GetProperty("apps").EnumerateArray()).GetProperty("member").GetBoolean());

        // Taken away: gone. A group deleted takes its grants with it.
        Assert.Equal(204, (int)(await owner.DeleteAsync($"{grants}/{annGrant.GetProperty("id").GetString()}")).StatusCode);
        await Problem(await ann.GetAsync(development), 404, "not_found");
        Assert.Equal(204, (int)(await owner.DeleteAsync($"/api/groups/{customers}")).StatusCode);
        Assert.Equal(0, (await Ok<JsonElement>(await owner.GetAsync(grants))).GetArrayLength());
        await Problem(await bob.GetAsync(production), 404, "not_found");
    }

    [Fact]
    public async Task PagesOpenToEveryoneSignedIn_AreTheOnlyOnesTheySee()
    {
        using var app = new GearsApp(Edition.Community);
        var owner = await app.ActivateAsync();
        var id = (await Ok<JsonElement>(await owner.PostAsJsonAsync("/api/projects", new { name = "Front door", provider = "Sqlite" }, Json))).GetProperty("id").GetString()!;
        // File Categories make the repository without a build.
        await SaveFileCategoriesAsync(owner, id, "Documents");
        var pages = $"/api/projects/{id}/pages";
        foreach (var name in new[] { "Home", "Inside", "Welcome" })
            await Ok<JsonElement>(await owner.PutAsJsonAsync($"{pages}/{name}", new { page = new { name } }, Json));
        await GroupAsync(owner, "Staff");
        var cy = await MemberAsync(app, owner, null, "cy@example.com", null);
        var development = $"/api/projects/{id}/environments/development/runtime";
        var navigation = $"/api/projects/{id}/app-builder/navigation";

        // None open: nothing, as if there were no project; nor its page files, footer or logo.
        await Problem(await cy.GetAsync(development), 404, "not_found");
        await Problem(await cy.GetAsync($"/api/projects/{id}/environments/development/page-files/logo.png"), 404, "not_found");
        await Problem(await cy.GetAsync($"/api/projects/{id}/app-builder/logo"), 404, "not_found");
        await Problem(await cy.PostAsJsonAsync($"/api/projects/{id}/environments/development/page-data/record", new { footer = true, model = "Ticket", keys = new[] { "1" } }, Json),
            404, "not_found");

        // A page open to everyone names a page there is, not the Files page, and isn't limited to groups too.
        await Says(await owner.PutAsJsonAsync(navigation, new { signedIn = new[] { "Nope" } }, Json), 400, "validation", "no page named Nope");
        await Says(await owner.PutAsJsonAsync(navigation, new { signedIn = new[] { "Inside" }, access = new Dictionary<string, string[]> { ["Inside"] = ["Staff"] } }, Json),
            400, "validation", "can't be limited to groups too");
        await Ok<JsonElement>(await owner.PutAsJsonAsync(navigation, new { signedIn = new[] { "Welcome" }, access = new Dictionary<string, string[]> { ["Inside"] = ["Staff"] } }, Json));

        // Anyone signed in: only that page, view only, no Files page, this environment only.
        var runtime = await Ok<JsonElement>(await cy.GetAsync(development));
        Assert.Equal(("Viewer", "SignedIn"), (runtime.GetProperty("role").GetString(), runtime.GetProperty("audience").GetString()));
        Assert.Equal(["Welcome"], await PagesAsync(cy, development));
        Assert.Equal(JsonValueKind.Null, runtime.GetProperty("files").ValueKind);
        Assert.Equal(["development"], runtime.GetProperty("environments").EnumerateArray().Select(e => e.GetProperty("slug").GetString()));
        // Members still see what they did: open pages, and the limited one only with its group.
        var viewer = await MemberAsync(app, owner, id, "viewer@example.com", "Viewer");
        Assert.Equal(["Home", "Welcome"], await PagesAsync(viewer, development));
        // Not the rest of the app: its other pages' data, its files, its API, its actions; nor the Studio, nor the Apps page.
        await Problem(await cy.PostAsJsonAsync($"/api/projects/{id}/environments/development/page-data", new { page = "Home", item = "notes", skip = 0, take = 25 }, Json),
            404, "not_found");
        await Problem(await cy.GetAsync($"/api/projects/{id}/environments/development/files"), 404, "not_found");
        await Problem(await cy.GetAsync($"/apps/{id}/development/api/front-door/ticket"), 404, "not_found");
        await Problem(await cy.PostAsJsonAsync($"/api/projects/{id}/environments/development/page-actions/run", new { kind = "workflow", name = "Anything" }, Json),
            404, "not_found");
        await Problem(await cy.GetAsync(pages), 404, "not_found");
        Assert.Equal(0, (await Ok<JsonElement>(await cy.GetAsync("/api/apps"))).GetProperty("apps").GetArrayLength());

        // Renamed, it stays open; deleted, it's gone from the list.
        await Ok<JsonElement>(await owner.PutAsJsonAsync($"{pages}/Hello", new { originalName = "Welcome", page = new { name = "Hello" } }, Json));
        Assert.Equal(["Hello"], await PagesAsync(cy, development));
        Assert.Equal(["Hello"], (await Ok<JsonElement>(await owner.GetAsync($"/api/projects/{id}/app-builder"))).GetProperty("navigation").GetProperty("signedIn")
            .EnumerateArray().Select(n => n.GetString()));
        await Ok<JsonElement>(await owner.DeleteAsync($"{pages}/Hello"));
        await Problem(await cy.GetAsync(development), 404, "not_found");
    }
}
