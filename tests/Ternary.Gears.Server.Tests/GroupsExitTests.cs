using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Ternary.Gears.Licensing;
using static Ternary.Gears.Server.Tests.GearsApp;

namespace Ternary.Gears.Server.Tests;

/// <summary>
/// File-Storage-Plan S6a step 5, the exit test: Finance in Development and in Testing, with
/// different members. A page and a model limited to Finance are refused for everyone else and
/// allowed for its members, each environment by its own Finance: through the proxy (sign-in and
/// user keys), the page runtime and pages' data. Builders aren't limited. Real builds and two app
/// processes; needs the local package feed.
/// </summary>
[Trait("Category", "Integration")]
public class GroupsExitTests
{
    private const string Entries = "api/books/entry";
    private const string Memos = "api/books/memo";

    [Fact]
    public async Task Groups_per_environment_limit_a_page_and_a_model_through_the_proxy()
    {
        Assert.SkipUnless(Directory.Exists(Path.Combine(GearsRoot, "artifacts", "packages")), "Run build/pack-local.ps1 first.");
        using var app = new GearsApp(Edition.Enterprise);
        var owner = await app.ActivateAsync();
        var id = (await Ok<JsonElement>(await owner.PostAsJsonAsync("/api/projects", new { name = "Books", provider = "SqlLite" }, Json))).GetProperty("id").GetString()!;
        await AddEnvironmentsAsync(owner, id, "Testing");
        await SaveModelAsync(owner, id, new
        {
            models = new[]
            {
                new { name = "Entry", properties = new[] { new { name = "Text", type = "String", maxLength = 100 } } },
                new { name = "Memo", properties = new[] { new { name = "Text", type = "String", maxLength = 100 } } }
            }
        });
        var alice = await MemberAsync(app, owner, id, "alice@example.com", "Editor");
        var bob = await MemberAsync(app, owner, id, "bob@example.com", "Editor");
        var builder = await MemberAsync(app, owner, id, "builder@example.com", "Builder");
        var members = (await Ok<JsonElement>(await owner.GetAsync($"/api/projects/{id}/members"))).EnumerateArray()
            .ToDictionary(m => m.GetProperty("email").GetString()!, m => m.GetProperty("userId").GetString()!);

        // Finance in each environment: Alice in Development's, Bob in Testing's.
        foreach (var (env, email) in new[] { ("development", "alice@example.com"), ("testing", "bob@example.com") })
        {
            var groups = $"/api/projects/{id}/environments/{env}/groups";
            var finance = (await Ok<JsonElement>(await owner.PostAsJsonAsync(groups, new { name = "Finance" }, Json))).GetProperty("id").GetString()!;
            await Ok<JsonElement>(await owner.PutAsync($"{groups}/{finance}/members/{members[email]}", null));
        }

        // Two pages reading the entries; the menu limits Ledger to Finance.
        object Page(string name) => new
        {
            page = new
            {
                name,
                data = new[] { new { id = "d-entries", name = "entries", model = "Entry", filters = Array.Empty<object>() } },
                components = new object[]
                {
                    new { id = "t", type = "table", name = "entryTable", layout = new { x = 0, y = 0, w = 12, h = 40 }, props = new { data = new { item = "entries", pageSize = 25 } } }
                }
            }
        };
        foreach (var name in new[] { "Home", "Ledger" })
            await Ok<JsonElement>(await owner.PutAsJsonAsync($"/api/projects/{id}/pages/{name}", Page(name), Json));
        await Ok<JsonElement>(await owner.PutAsJsonAsync($"/api/projects/{id}/app-builder/navigation", new
        {
            menu = Array.Empty<object>(), hidden = Array.Empty<string>(), access = new Dictionary<string, string[]> { ["Ledger"] = ["Finance"] }
        }, Json));

        // Finance may create and read entries; memos aren't limited. Saved last, so Development's applied commit has it all.
        await Ok<JsonElement>(await owner.PutAsJsonAsync($"/api/projects/{id}/model-access", new
        {
            models = new Dictionary<string, object> { ["Entry"] = new Dictionary<string, object> { ["Finance"] = new { create = true, read = true } } }
        }, Json));

        // Testing gets the same commit; both apps run.
        var commit = (await Ok<JsonElement>(await owner.GetAsync($"/api/projects/{id}/environments/development"))).GetProperty("appliedCommit").GetString();
        await RunSucceedsAsync(owner, id, await Ok<JsonElement>(await owner.PostAsync($"/api/projects/{id}/environments/testing/promotion/preview", null)));
        await RunSucceedsAsync(owner, id, await Ok<JsonElement>(await owner.PostAsJsonAsync($"/api/projects/{id}/environments/testing/promotion", new { commit, confirmed = true }, Json)));
        foreach (var env in new[] { "development", "testing" })
            await RunSucceedsAsync(owner, id, await Ok<JsonElement>(await owner.PostAsync($"/api/projects/{id}/environments/{env}/app/start", null)));

        var anonymous = app.CreateClient();
        foreach (var (env, member, other) in new[] { ("development", alice, bob), ("testing", bob, alice) })
        {
            string App(string path) => $"/apps/{id}/{env}/{path}";

            // The model, through the proxy: Finance's member creates and reads, but wasn't granted Delete.
            var created = await member.PostAsJsonAsync(App(Entries), new { text = $"Opened in {env}" }, Json);
            Assert.True(created.StatusCode == HttpStatusCode.Created, $"{env}: {await created.Content.ReadAsStringAsync()}");
            var entry = (await created.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").ToString();
            Assert.Single((await Ok<JsonElement>(await member.GetAsync(App(Entries)))).EnumerateArray());
            await Problem(await member.DeleteAsync(App($"{Entries}/{entry}")), 403, "forbidden");
            // The other Editor isn't in this environment's Finance: no entries, but memos.
            await Problem(await other.GetAsync(App(Entries)), 403, "forbidden");
            await Problem(await other.PostAsJsonAsync(App(Entries), new { text = "No" }, Json), 403, "forbidden");
            Assert.Equal(HttpStatusCode.Created, (await other.PostAsJsonAsync(App(Memos), new { text = "Fine" }, Json)).StatusCode);
            // A Builder isn't limited.
            Assert.Single((await Ok<JsonElement>(await builder.GetAsync(App(Entries)))).EnumerateArray());

            // User keys follow their maker's groups in the key's environment.
            async Task<HttpResponseMessage> ByKeyAsync(HttpClient maker)
            {
                var key = (await Ok<JsonElement>(await maker.PostAsJsonAsync($"/api/projects/{id}/environments/{env}/api-keys", new { kind = "User", name = $"key {env}" }, Json))).GetProperty("key").GetString()!;
                using var request = new HttpRequestMessage(HttpMethod.Get, $"/{env}/{Entries}");
                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key);
                return await anonymous.SendAsync(request);
            }
            Assert.Equal(HttpStatusCode.OK, (await ByKeyAsync(member)).StatusCode);
            await Problem(await ByKeyAsync(other), 403, "forbidden");

            // The page: in the runtime for Finance and Builders only.
            async Task<string?[]> PagesAsync(HttpClient client)
                => [.. (await Ok<JsonElement>(await client.GetAsync($"/api/projects/{id}/environments/{env}/runtime"))).GetProperty("pages").EnumerateArray()
                    .Select(p => p.GetProperty("name").GetString()).Order()];
            Assert.Equal(["Home", "Ledger"], await PagesAsync(member));
            Assert.Equal(["Home"], await PagesAsync(other));
            Assert.Equal(["Home", "Ledger"], await PagesAsync(builder));

            // Pages' data: the limited page is no page for others; on an open page the model still needs Read.
            var data = $"/api/projects/{id}/environments/{env}/page-data";
            object Read(string page) => new { page, item = "entries", skip = 0, take = 25 };
            Assert.Equal(1, (await Ok<JsonElement>(await member.PostAsJsonAsync(data, Read("Ledger"), Json))).GetProperty("total").GetInt32());
            Assert.Equal(1, (await Ok<JsonElement>(await member.PostAsJsonAsync(data, Read("Home"), Json))).GetProperty("total").GetInt32());
            await Problem(await other.PostAsJsonAsync(data, Read("Ledger"), Json), 404, "not_found");
            await Problem(await other.PostAsJsonAsync(data, Read("Home"), Json), 403, "forbidden");
        }

        // Each environment's database has only its own entries.
        foreach (var env in new[] { "development", "testing" })
            Assert.Equal([$"Opened in {env}"], (await Ok<JsonElement>(await owner.GetAsync($"/apps/{id}/{env}/{Entries}"))).EnumerateArray()
                .Select(e => e.GetProperty("text").GetString()));
    }
}
