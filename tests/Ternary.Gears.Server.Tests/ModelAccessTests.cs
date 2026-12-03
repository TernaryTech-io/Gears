using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Ternary.Gears.Licensing;
using static Ternary.Gears.Server.Tests.GearsApp;

namespace Ternary.Gears.Server.Tests;

/// <summary>
/// File-Storage-Plan S6a step 4: a model limited to User Groups (<c>.gears/model-access.json</c>).
/// Beside the roles, the proxy needs a group granting each operation on the app's API, for the
/// Studio's sign-in and user keys alike; pages' data and the Studio's queries need Read. Builders
/// and service keys aren't limited. Real builds and an app process; needs the local package feed.
/// </summary>
[Trait("Category", "Integration")]
public class ModelAccessTests
{
    private const string Notes = "api/granted/note";
    private const string Memos = "api/granted/memo";

    [Fact]
    public async Task A_model_limited_to_groups_is_used_only_as_they_grant()
    {
        Assert.SkipUnless(Directory.Exists(Path.Combine(GearsRoot, "artifacts", "packages")), "Run build/pack-local.ps1 first.");
        using var app = new GearsApp(Edition.Enterprise);
        var owner = await app.ActivateAsync();
        var id = (await Ok<JsonElement>(await owner.PostAsJsonAsync("/api/projects", new { name = "Granted", provider = "SqlLite" }, Json))).GetProperty("id").GetString()!;
        await SaveModelAsync(owner, id, new
        {
            models = new[]
            {
                new { name = "Note", properties = new[] { new { name = "Text", type = "String", maxLength = 100 } } },
                new { name = "Memo", properties = new[] { new { name = "Text", type = "String", maxLength = 100 } } }
            }
        });
        var editor = await MemberAsync(app, owner, id, "editor@example.com", "Editor");
        var outsider = await MemberAsync(app, owner, id, "outsider@example.com", "Editor");
        var viewer = await MemberAsync(app, owner, id, "viewer@example.com", "Viewer");
        var builder = await MemberAsync(app, owner, id, "builder@example.com", "Builder");
        var members = (await Ok<JsonElement>(await owner.GetAsync($"/api/projects/{id}/members"))).EnumerateArray()
            .ToDictionary(m => m.GetProperty("email").GetString()!, m => m.GetProperty("userId").GetString()!);

        // Finance has the editor and the viewer.
        var groups = $"/api/projects/{id}/environments/development/groups";
        var finance = (await Ok<JsonElement>(await owner.PostAsJsonAsync(groups, new { name = "Finance" }, Json))).GetProperty("id").GetString()!;
        foreach (var email in new[] { "editor@example.com", "viewer@example.com" })
            await Ok<JsonElement>(await owner.PutAsync($"{groups}/{finance}/members/{members[email]}", null));

        // Finance may create and read notes. Grants name models there are, and groups by their names.
        var access = $"/api/projects/{id}/model-access";
        object Grants(string model, string group) => new { models = new Dictionary<string, object> { [model] = new Dictionary<string, object> { [group] = new { create = true, read = true } } } };
        await Problem(await owner.PutAsJsonAsync(access, Grants("Gone", "Finance"), Json), 400, "validation");
        await Problem(await owner.PutAsJsonAsync(access, Grants("Note", "Fin,ance"), Json), 400, "validation");
        await Problem(await editor.PutAsJsonAsync(access, Grants("Note", "Finance"), Json), 403, "forbidden");
        var saved = await Ok<JsonElement>(await owner.PutAsJsonAsync(access, Grants("Note", "finance"), Json));
        Assert.True(saved.GetProperty("access").GetProperty("models").GetProperty("Note").GetProperty("finance").GetProperty("read").GetBoolean());
        Assert.Contains("Note", (await Ok<JsonElement>(await viewer.GetAsync(access))).GetProperty("models").EnumerateArray().Select(m => m.GetString()));

        await RunSucceedsAsync(owner, id, await Ok<JsonElement>(await owner.PostAsync($"/api/projects/{id}/environments/development/app/start", null)));
        string App(string path) => $"/apps/{id}/development/{path}";

        // Finance creates and reads; it wasn't granted Update or Delete.
        var created = await editor.PostAsJsonAsync(App(Notes), new { text = "Quarter close" }, Json);
        Assert.True(created.StatusCode == HttpStatusCode.Created, await created.Content.ReadAsStringAsync());
        var note = (await created.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").ToString();
        await Ok<JsonElement>(await editor.GetAsync(App(Notes)));
        await Problem(await editor.PutAsJsonAsync(App($"{Notes}/{note}"), new { text = "Changed" }, Json), 403, "forbidden");
        await Problem(await editor.DeleteAsync(App($"{Notes}/{note}")), 403, "forbidden");
        // A Viewer in Finance reads, but still never writes.
        await Ok<JsonElement>(await viewer.GetAsync(App(Notes)));
        await Problem(await viewer.PostAsJsonAsync(App(Notes), new { text = "No" }, Json), 403, "forbidden");
        // An Editor in no group doesn't reach notes, but memos aren't limited.
        await Problem(await outsider.GetAsync(App(Notes)), 403, "forbidden");
        await Problem(await outsider.PostAsJsonAsync(App($"{Notes}/query"), new { skip = 0, take = 10 }, Json), 403, "forbidden");
        Assert.Equal(HttpStatusCode.Created, (await outsider.PostAsJsonAsync(App(Memos), new { text = "Fine" }, Json)).StatusCode);
        // Builders aren't limited.
        Assert.Equal(HttpStatusCode.NoContent, (await builder.DeleteAsync(App($"{Notes}/{note}"))).StatusCode);
        Assert.Equal(HttpStatusCode.Created, (await editor.PostAsJsonAsync(App(Notes), new { text = "Year close" }, Json)).StatusCode);

        // Keys: a user key has its maker's groups; a service key isn't limited.
        async Task<string> KeyAsync(HttpClient client, string kind)
            => (await Ok<JsonElement>(await client.PostAsJsonAsync($"/api/projects/{id}/environments/development/api-keys", new { kind, name = kind }, Json))).GetProperty("key").GetString()!;
        var anonymous = app.CreateClient();
        async Task<HttpResponseMessage> ByKeyAsync(string key, string path)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, $"/development/{path}");
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key);
            return await anonymous.SendAsync(request);
        }
        await Problem(await ByKeyAsync(await KeyAsync(outsider, "User"), Notes), 403, "forbidden");
        Assert.Equal(HttpStatusCode.OK, (await ByKeyAsync(await KeyAsync(editor, "User"), Notes)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await ByKeyAsync(await KeyAsync(owner, "Service"), Notes)).StatusCode);

        // Pages' data and the Studio's queries need Read too.
        await Ok<JsonElement>(await owner.PutAsJsonAsync($"/api/projects/{id}/pages/Board", new
        {
            page = new
            {
                name = "Board",
                data = new[] { new { id = "d-notes", name = "notes", model = "Note", filters = Array.Empty<object>() } },
                components = new object[]
                {
                    new { id = "t", type = "table", name = "noteTable", layout = new { x = 0, y = 0, w = 12, h = 40 }, props = new { data = new { item = "notes", pageSize = 25 } } }
                }
            }
        }, Json));
        var data = $"/api/projects/{id}/environments/development/page-data";
        object Read = new { page = "Board", item = "notes", skip = 0, take = 25 };
        Assert.Equal(1, (await Ok<JsonElement>(await editor.PostAsJsonAsync(data, Read, Json))).GetProperty("total").GetInt32());
        await Problem(await outsider.PostAsJsonAsync(data, Read, Json), 403, "forbidden");
        var query = $"/api/projects/{id}/query/run";
        await Problem(await outsider.PostAsJsonAsync(query, new { source = "Note", skip = 0, take = 10 }, Json), 403, "forbidden");
        await Problem(await outsider.PostAsJsonAsync(query, new
        {
            source = "Memo", skip = 0, take = 10,
            joins = new[] { new { name = "N", source = "Note", kind = "Left", on = new[] { new { from = "Id", to = "Id" } } } }
        }, Json), 403, "forbidden");
        await Ok<JsonElement>(await outsider.PostAsJsonAsync(query, new { source = "Memo", skip = 0, take = 10 }, Json));

        // Out of Finance, out of its grants at once; with the grants gone, roles alone decide.
        await Ok<JsonElement>(await owner.DeleteAsync($"{groups}/{finance}/members/{members["editor@example.com"]}"));
        await Problem(await editor.GetAsync(App(Notes)), 403, "forbidden");
        await Ok<JsonElement>(await owner.PutAsJsonAsync(access, new { models = new Dictionary<string, object>() }, Json));
        await Ok<JsonElement>(await outsider.GetAsync(App(Notes)));
        await Ok<JsonElement>(await outsider.PostAsJsonAsync(data, Read, Json));
    }
}
