using System.Net.Http.Json;
using System.Text.Json;
using Ternary.Gears.Licensing;
using static Ternary.Gears.Server.Tests.GearsApp;

namespace Ternary.Gears.Server.Tests;

/// <summary>
/// File-Storage-Plan S6a step 2: the proxy tells the running app a caller's User Groups in that
/// environment (<c>X-Gears-Groups</c>), and <c>GearsHost</c> makes them <c>groups</c> claims for the
/// app's own code. A name with any letter arrives as it is; a caller can't send their own. Real
/// builds and an app process; needs the local package feed.
/// </summary>
[Trait("Category", "Integration")]
public class GroupClaimsTests
{
    [Fact]
    public async Task The_app_sees_the_callers_groups_in_its_environment_as_claims()
    {
        Assert.SkipUnless(Directory.Exists(Path.Combine(GearsRoot, "artifacts", "packages")), "Run build/pack-local.ps1 first.");
        using var app = new GearsApp(Edition.Enterprise);
        var owner = await app.ActivateAsync();
        var id = (await Ok<JsonElement>(await owner.PostAsJsonAsync("/api/projects", new { name = "Claimed", provider = "SqlLite" }, Json))).GetProperty("id").GetString()!;
        await AddEnvironmentsAsync(owner, id, "Production");
        await SaveModelAsync(owner, id, new { models = new[] { new { name = "Note", properties = new[] { new { name = "Text", type = "String", maxLength = 100 } } } } });
        var editor = await MemberAsync(app, owner, id, "editor@example.com", "Editor");
        var viewer = await MemberAsync(app, owner, id, "viewer@example.com", "Viewer");
        var editorId = (await Ok<JsonElement>(await owner.GetAsync($"/api/projects/{id}/members"))).EnumerateArray()
            .Single(m => m.GetProperty("email").GetString() == "editor@example.com").GetProperty("userId").GetString()!;

        // The editor is in two groups in Development, one named with letters beyond ASCII, and in none in Production.
        string Groups(string env) => $"/api/projects/{id}/environments/{env}/groups";
        foreach (var name in new[] { "Finance", "Équipe Nord" })
        {
            var group = (await Ok<JsonElement>(await owner.PostAsJsonAsync(Groups("development"), new { name }, Json))).GetProperty("id").GetString()!;
            await Ok<JsonElement>(await owner.PutAsync($"{Groups("development")}/{group}/members/{editorId}", null));
        }
        await Ok<JsonElement>(await owner.PostAsJsonAsync(Groups("production"), new { name = "Finance" }, Json));

        // The app's own code reads the claims.
        var api = Directory.EnumerateDirectories(app.DataPath, "Claimed.Api", SearchOption.AllDirectories).First();
        await File.WriteAllTextAsync(Path.Combine(api, "WhoController.cs"), """
            using Microsoft.AspNetCore.Authorization;
            using Microsoft.AspNetCore.Mvc;

            namespace Claimed.Api;

            [ApiController, Route("api/who"), Authorize]
            public class WhoController : ControllerBase
            {
                [HttpGet]
                public IActionResult Get() => Ok(new
                {
                    groups = User.FindAll(GearsHost.GroupClaim).Select(c => c.Value).ToArray(),
                    finance = User.HasClaim(GearsHost.GroupClaim, "Finance")
                });
            }
            """);
        await RunSucceedsAsync(owner, id, await Ok<JsonElement>(await owner.PostAsync($"/api/projects/{id}/environments/development/app/start", null)));

        async Task<(string?[] Groups, bool Finance)> WhoAsync(HttpClient client, string? forged = null)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, $"/apps/{id}/development/api/who");
            if (forged is not null)
                request.Headers.Add("X-Gears-Groups", forged);
            var who = await Ok<JsonElement>(await client.SendAsync(request));
            return ([.. who.GetProperty("groups").EnumerateArray().Select(g => g.GetString())], who.GetProperty("finance").GetBoolean());
        }

        var seen = await WhoAsync(editor);
        Assert.Equal(["Finance", "Équipe Nord"], seen.Groups);
        Assert.True(seen.Finance);
        // In none: no claims. A caller's own header is dropped.
        Assert.Empty((await WhoAsync(viewer)).Groups);
        var forged = await WhoAsync(viewer, "Finance,Admins");
        Assert.Empty(forged.Groups);
        Assert.False(forged.Finance);

        // The app runtime knows them too, per environment ({{ user.groups }}).
        static IEnumerable<string?> RuntimeGroups(JsonElement runtime) => runtime.GetProperty("groups").EnumerateArray().Select(g => g.GetString());
        Assert.Equal(["Finance", "Équipe Nord"], RuntimeGroups(await Ok<JsonElement>(await editor.GetAsync($"/api/projects/{id}/environments/development/runtime"))));
        Assert.Empty(RuntimeGroups(await Ok<JsonElement>(await editor.GetAsync($"/api/projects/{id}/environments/production/runtime"))));
        Assert.Empty(RuntimeGroups(await Ok<JsonElement>(await viewer.GetAsync($"/api/projects/{id}/environments/development/runtime"))));

        // Out of a group, out of its claims at once.
        var finance = (await Ok<JsonElement>(await owner.GetAsync(Groups("development")))).EnumerateArray()
            .Single(g => g.GetProperty("name").GetString() == "Finance").GetProperty("id").GetString()!;
        await Ok<JsonElement>(await owner.DeleteAsync($"{Groups("development")}/{finance}/members/{editorId}"));
        Assert.Equal(["Équipe Nord"], (await WhoAsync(editor)).Groups);
        await Ok<JsonElement>(await owner.PostAsync($"/api/projects/{id}/environments/development/app/stop", null));
    }
}
