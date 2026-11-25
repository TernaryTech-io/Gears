using System.Net.Http.Json;
using System.Text.Json;
using Ternary.Gears.Licensing;
using static Ternary.Gears.Server.Tests.GearsApp;

namespace Ternary.Gears.Server.Tests;

/// <summary>
/// File-Storage-Plan S6a step 3: a page limited to User Groups (the menu's <c>access</c>) is served
/// only to their members, in each environment by its own groups, and to Builders: it's left out of
/// the runtime and the page lists, refused by name, and its data isn't read for anyone else. Real
/// builds; needs the local package feed.
/// </summary>
[Trait("Category", "Integration")]
public class PageAccessTests
{
    [Fact]
    public async Task A_page_limited_to_groups_is_served_only_to_their_members_and_Builders()
    {
        Assert.SkipUnless(Directory.Exists(Path.Combine(GearsRoot, "artifacts", "packages")), "Run build/pack-local.ps1 first.");
        using var app = new GearsApp(Edition.Enterprise);
        var owner = await app.ActivateAsync();
        var id = (await Ok<JsonElement>(await owner.PostAsJsonAsync("/api/projects", new { name = "Ledgered", provider = "SqlLite" }, Json))).GetProperty("id").GetString()!;
        await AddEnvironmentsAsync(owner, id, "Production");
        await SaveModelAsync(owner, id, new { models = new[] { new { name = "Note", properties = new[] { new { name = "Text", type = "String", maxLength = 100 } } } } });
        var editor = await MemberAsync(app, owner, id, "editor@example.com", "Editor");
        var viewer = await MemberAsync(app, owner, id, "viewer@example.com", "Viewer");
        var builder = await MemberAsync(app, owner, id, "builder@example.com", "Builder");
        var editorId = (await Ok<JsonElement>(await owner.GetAsync($"/api/projects/{id}/members"))).EnumerateArray()
            .Single(m => m.GetProperty("email").GetString() == "editor@example.com").GetProperty("userId").GetString()!;

        // Two pages; Ledger reads the notes.
        var pages = $"/api/projects/{id}/pages";
        await Ok<JsonElement>(await owner.PutAsJsonAsync($"{pages}/Home", new { page = new { name = "Home" } }, Json));
        await Ok<JsonElement>(await owner.PutAsJsonAsync($"{pages}/Ledger", new
        {
            page = new
            {
                name = "Ledger",
                data = new[] { new { id = "d-notes", name = "notes", model = "Note", filters = Array.Empty<object>() } },
                components = new object[]
                {
                    new { id = "t", type = "table", name = "noteTable", layout = new { x = 0, y = 0, w = 12, h = 40 }, props = new { data = new { item = "notes", pageSize = 25 } } }
                }
            }
        }, Json));

        // Finance in Development has the editor; Production's Finance has no one.
        foreach (var env in new[] { "development", "production" })
        {
            var group = (await Ok<JsonElement>(await owner.PostAsJsonAsync($"/api/projects/{id}/environments/{env}/groups", new { name = "Finance" }, Json))).GetProperty("id").GetString()!;
            if (env == "development")
                await Ok<JsonElement>(await owner.PutAsync($"/api/projects/{id}/environments/{env}/groups/{group}/members/{editorId}", null));
        }

        // The menu limits Ledger to Finance, by name, case aside; a limit names groups, and their names are a group's.
        var navigation = $"/api/projects/{id}/app-builder/navigation";
        object Menu(object access) => new { menu = Array.Empty<object>(), hidden = Array.Empty<string>(), access };
        await ProblemSays(await owner.PutAsJsonAsync(navigation, Menu(new Dictionary<string, string[]> { ["Ledger"] = [] }), Json), 400, "validation", "names none");
        await ProblemSays(await owner.PutAsJsonAsync(navigation, Menu(new Dictionary<string, string[]> { ["Ledger"] = ["Fin,ance"] }), Json), 400, "validation", "isn't a group's name");
        await Ok<JsonElement>(await owner.PutAsJsonAsync(navigation, Menu(new Dictionary<string, string[]> { ["Ledger"] = ["finance"] }), Json));

        static async Task<string?[]> RuntimePagesAsync(HttpClient client, string runtime)
            => [.. (await Ok<JsonElement>(await client.GetAsync(runtime))).GetProperty("pages").EnumerateArray().Select(p => p.GetProperty("name").GetString()).Order()];
        var development = $"/api/projects/{id}/environments/development/runtime";
        Assert.Equal(["Home", "Ledger"], await RuntimePagesAsync(editor, development));
        Assert.Equal(["Home"], await RuntimePagesAsync(viewer, development));
        Assert.Equal(["Home", "Ledger"], await RuntimePagesAsync(builder, development));

        // Its data: read for Finance, refused for anyone else as if there were no such page (by any case).
        var data = $"/api/projects/{id}/environments/development/page-data";
        await Ok<JsonElement>(await editor.PostAsJsonAsync(data, new { page = "Ledger", item = "notes", skip = 0, take = 25 }, Json));
        await Problem(await viewer.PostAsJsonAsync(data, new { page = "Ledger", item = "notes", skip = 0, take = 25 }, Json), 404, "not_found");
        await Problem(await viewer.PostAsJsonAsync(data, new { page = "ledger", item = "notes", skip = 0, take = 25 }, Json), 404, "not_found");

        // The page lists and the page by name, likewise.
        static async Task<string?[]> ListedAsync(HttpClient client, string path)
            => [.. (await Ok<JsonElement>(await client.GetAsync(path))).GetProperty("pages").EnumerateArray().Select(p => p.GetProperty("name").GetString()).Order()];
        Assert.Equal(["Home"], await ListedAsync(viewer, pages));
        Assert.Equal(["Home", "Ledger"], await ListedAsync(editor, pages));
        await Problem(await viewer.GetAsync($"{pages}/Ledger"), 404, "not_found");
        await Ok<JsonElement>(await editor.GetAsync($"{pages}/Ledger"));

        // In Production its own Finance decides: the editor isn't in it there.
        var commit = (await Ok<JsonElement>(await owner.GetAsync($"/api/projects/{id}/app-builder"))).GetProperty("commit").GetString();
        await RunSucceedsAsync(owner, id, await Ok<JsonElement>(await owner.PostAsync($"/api/projects/{id}/environments/production/promotion/preview", null)));
        await RunSucceedsAsync(owner, id, await Ok<JsonElement>(await owner.PostAsJsonAsync($"/api/projects/{id}/environments/production/promotion", new { commit, confirmed = true }, Json)));
        var production = $"/api/projects/{id}/environments/production/runtime";
        Assert.Equal(["Home"], await RuntimePagesAsync(editor, production));
        Assert.Equal(["Home"], await ListedAsync(editor, $"{pages}?environment=production"));
        Assert.Equal(["Home", "Ledger"], await RuntimePagesAsync(owner, production));

        // Open to everyone again: the limit gone, everyone sees it.
        await Ok<JsonElement>(await owner.PutAsJsonAsync(navigation, Menu(new Dictionary<string, string[]>()), Json));
        Assert.Equal(["Home", "Ledger"], await RuntimePagesAsync(viewer, development));
    }

    private static async Task ProblemSays(HttpResponseMessage response, int status, string error, string says)
    {
        var body = await response.Content.ReadAsStringAsync();
        Assert.True((int)response.StatusCode == status, $"Expected {status}, got {(int)response.StatusCode}: {body}");
        Assert.Equal(error, JsonDocument.Parse(body).RootElement.GetProperty("error").GetString());
        Assert.Contains(says, body, StringComparison.Ordinal);
    }
}
