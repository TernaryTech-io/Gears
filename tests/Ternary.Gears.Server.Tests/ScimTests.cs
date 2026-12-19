using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Ternary.Data;
using Ternary.Gears.Licensing;
using Ternary.Gears.Records;
using Ternary.Gears.Users;
using static Ternary.Gears.Server.Tests.GearsApp;

namespace Ternary.Gears.Server.Tests;

/// <summary>
/// Authentication plan AU9: identity providers provision users and groups over SCIM 2.0, each with
/// its own token, seeing only the users linked to it (decision 11).
/// </summary>
public partial class SsoTests
{
    /// <summary>A provider's SCIM client: its token, and JSON in SCIM's media type.</summary>
    private sealed class ScimClient(GearsApp app, string? token)
    {
        private readonly HttpClient _client = app.CreateClient();

        public async Task<HttpResponseMessage> SendAsync(HttpMethod method, string path, object? body = null)
        {
            using var request = new HttpRequestMessage(method, "/scim/v2" + path);
            if (token is not null)
                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            if (body is not null)
                request.Content = new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/scim+json");
            return await _client.SendAsync(request);
        }

        public async Task<JsonElement> OkAsync(HttpMethod method, string path, object? body = null, int status = 200)
        {
            var response = await SendAsync(method, path, body);
            var text = await response.Content.ReadAsStringAsync();
            Assert.True((int)response.StatusCode == status, $"{(int)response.StatusCode} {method} {path}: {text}");
            Assert.True(response.Content.Headers.ContentType?.MediaType == "application/scim+json", $"{response.Content.Headers.ContentType} {method} {path}: {text} {string.Join(';', response.Headers.Select(h => h.Key + "=" + string.Join(',', h.Value)))}");
            return JsonDocument.Parse(text).RootElement.Clone();
        }

        public Task<JsonElement> GetAsync(string path) => OkAsync(HttpMethod.Get, path);

        /// <summary>A SCIM error: its status, and its scimType when given.</summary>
        public async Task<JsonElement> FailsAsync(HttpMethod method, string path, int status, string? scimType = null, object? body = null)
        {
            var error = await OkAsync(method, path, body, status);
            Assert.Equal(ScimService.ErrorSchema, error.GetProperty("schemas")[0].GetString());
            Assert.Equal(status.ToString(), error.GetProperty("status").GetString());
            if (scimType is not null)
                Assert.Equal(scimType, error.GetProperty("scimType").GetString());
            return error;
        }
    }

    private static object ScimUserBody(string userName, string? externalId, string email, string name, bool active = true) => new Dictionary<string, object?>
    {
        ["schemas"] = new[] { ScimService.UserSchema },
        ["userName"] = userName, ["externalId"] = externalId, ["displayName"] = name,
        ["name"] = new { givenName = name.Split(' ')[0], familyName = name.Split(' ').Last() },
        ["emails"] = new[] { new { value = email, type = "work", primary = true } },
        ["active"] = active
    };

    private static object Patch(params object[] operations) => new { schemas = new[] { "urn:ietf:params:scim:api:messages:2.0:PatchOp" }, Operations = operations };

    private static async Task<(string ProviderId, ScimClient Scim)> ScimProviderAsync(GearsApp app, HttpClient admin, FakeIdentityProvider idp, Action<Dictionary<string, object?>>? change = null)
    {
        var provider = await AddProviderAsync(admin, idp, change);
        var id = provider.GetProperty("id").GetString()!;
        var made = await Ok<JsonElement>(await admin.PostAsync($"/api/identity-providers/{id}/scim-token", null));
        Assert.EndsWith("/scim/v2", made.GetProperty("url").GetString());
        return (id, new ScimClient(app, made.GetProperty("token").GetString()));
    }

    private static IDataSourceProvider<IGearsRecord, Key> Db(GearsApp app) => app.Services.GetRequiredService<IDataSourceProvider<IGearsRecord, Key>>();

    [Fact]
    public async Task ScimTokens_AreAdminsToMake_InPaidEditions_AndOnlyTheLatestWorks()
    {
        // Small Business has no SCIM: no token, and the provider says so.
        using (var small = NewApp(Edition.SmallBusiness))
        {
            await using var idp = await FakeIdentityProvider.StartAsync();
            var admin = await small.ActivateAsync();
            var provider = await AddProviderAsync(admin, idp);
            Assert.False(provider.GetProperty("scim").GetProperty("allowed").GetBoolean());
            await Problem(await admin.PostAsync($"/api/identity-providers/{provider.GetProperty("id").GetString()}/scim-token", null), 403, "license_limit");
        }

        using var app = NewApp();
        await using var fake = await FakeIdentityProvider.StartAsync();
        var owner = await app.ActivateAsync();
        var (id, scim) = await ScimProviderAsync(app, owner, fake);
        var someone = await MemberAsync(app, owner, null, "someone@example.com", null);
        await Problem(await someone.PostAsync($"/api/identity-providers/{id}/scim-token", null), 403, "forbidden");

        var shown = (await Ok<JsonElement[]>(await owner.GetAsync("/api/identity-providers"))).Single().GetProperty("scim");
        Assert.True(shown.GetProperty("on").GetBoolean() && shown.GetProperty("allowed").GetBoolean());
        Assert.Equal(JsonValueKind.Null, shown.GetProperty("lastUsed").ValueKind);

        // Only its token: none, a user's access token, or a made-up one are refused.
        await new ScimClient(app, null).FailsAsync(HttpMethod.Get, "/Users", 401);
        var (_, userToken) = app.Services.GetRequiredService<AccessTokenService>().Create(app.Services.GetRequiredService<UserService>().FindByEmail("dev@ternary.local")!.Id, "mine");
        await new ScimClient(app, userToken).FailsAsync(HttpMethod.Get, "/Users", 401);
        await new ScimClient(app, ScimService.TokenPrefix + "made-up").FailsAsync(HttpMethod.Get, "/Users", 401);
        var empty = await scim.GetAsync("/Users");
        Assert.Equal((ScimService.ListSchema, 0), (empty.GetProperty("schemas")[0].GetString(), empty.GetProperty("totalResults").GetInt32()));
        Assert.True((await scim.GetAsync("/ServiceProviderConfig")).GetProperty("patch").GetProperty("supported").GetBoolean());
        Assert.Equal(2, (await scim.GetAsync("/ResourceTypes")).GetProperty("totalResults").GetInt32());
        Assert.NotEqual(JsonValueKind.Null, (await Ok<JsonElement[]>(await owner.GetAsync("/api/identity-providers"))).Single().GetProperty("scim").GetProperty("lastUsed").ValueKind);

        // A new token replaces the old; none stops provisioning.
        var renewed = new ScimClient(app, (await Ok<JsonElement>(await owner.PostAsync($"/api/identity-providers/{id}/scim-token", null))).GetProperty("token").GetString());
        await scim.FailsAsync(HttpMethod.Get, "/Users", 401);
        await renewed.GetAsync("/Users");
        Assert.False((await Ok<JsonElement>(await owner.DeleteAsync($"/api/identity-providers/{id}/scim-token"))).GetProperty("scim").GetProperty("on").GetBoolean());
        await renewed.FailsAsync(HttpMethod.Get, "/Users", 401);
    }

    [Fact]
    public async Task ScimUsers_AreMadeBeforeTheirFirstSignIn_TurnedOffAndOn_AndRemovedByDisablingAndUnlinking()
    {
        using var app = NewApp();
        await using var idp = await FakeIdentityProvider.StartAsync();
        var admin = await app.ActivateAsync();
        var (providerId, scim) = await ScimProviderAsync(app, admin, idp); // just in time off
        await MemberAsync(app, admin, null, "hand@example.com", null);
        var handId = (await UserAsync(admin, "hand@example.com")).GetProperty("id").GetString()!;

        // Pocket ID's way: POST, PUT, DELETE, and lists with no filter.
        var response = await scim.SendAsync(HttpMethod.Post, "/Users", ScimUserBody("pat", "pocket-1", "Pat@Example.com", "Pat Example"));
        Assert.Equal(201, (int)response.StatusCode);
        var pat = JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement.Clone();
        var patId = pat.GetProperty("id").GetString()!;
        Assert.EndsWith($"/scim/v2/Users/{patId}", response.Headers.Location!.ToString());
        Assert.Equal(("pocket-1", "pat", "pat@example.com", "Pat Example", true), (pat.GetProperty("externalId").GetString(), pat.GetProperty("userName").GetString(),
            pat.GetProperty("emails")[0].GetProperty("value").GetString(), pat.GetProperty("displayName").GetString(), pat.GetProperty("active").GetBoolean()));
        Assert.Equal(SignInOutcome.Provisioned, Events(app).Last().Outcome);
        await scim.FailsAsync(HttpMethod.Post, "/Users", 409, "uniqueness", ScimUserBody("pat-again", "pocket-1", "other@example.com", "Other"));
        await scim.FailsAsync(HttpMethod.Post, "/Users", 409, "uniqueness", ScimUserBody("PAT", "pocket-9", "other@example.com", "Other"));
        await scim.FailsAsync(HttpMethod.Post, "/Users", 400, "invalidValue", ScimUserBody("nobody", null, "nobody@example.com", "No Id"));
        // Not by email unless the provider links by verified email.
        await scim.FailsAsync(HttpMethod.Post, "/Users", 409, "uniqueness", ScimUserBody("hand", "pocket-2", "hand@example.com", "Hand"));

        // It sees only its own users: not the admin, not one made by hand.
        var listed = await scim.GetAsync("/Users");
        Assert.Equal(patId, Assert.Single(listed.GetProperty("Resources").EnumerateArray()).GetProperty("id").GetString());
        await scim.FailsAsync(HttpMethod.Get, $"/Users/{handId}", 404);
        await scim.FailsAsync(HttpMethod.Delete, $"/Users/{handId}", 404);

        // Their first sign-in finds them, with just in time off, and the link takes the issuer.
        idp.User = new FakeUser("pocket-1", "pat@example.com", true, "Pat Example");
        var browser = new Browser(app);
        Assert.Equal("/projects", (await SsoAsync(browser)).Location);
        Assert.Equal(patId, (await browser.MeAsync()).GetProperty("id").GetString());
        Assert.Equal(idp.Issuer, Single<UserLogin>(app, l => l.Subject == "pocket-1").Issuer);
        var (_, patToken) = app.Services.GetRequiredService<AccessTokenService>().Create(Key.Parse(patId), "cli");

        // Turned off: signed out, but the provider can turn them on again.
        Assert.False((await scim.OkAsync(HttpMethod.Put, $"/Users/{patId}", ScimUserBody("pat", "pocket-1", "pat@example.com", "Pat Example", active: false)))
            .GetProperty("active").GetBoolean());
        Assert.Equal(401, (int)(await browser.GetAsync("/api/auth/me")).StatusCode);
        Assert.Equal(providerId, Single<GearsUser>(app, u => u.Id.ToString() == patId).DisabledBy);
        Assert.Equal(SignInOutcome.Deprovisioned, Events(app).Last().Outcome);
        Assert.True((await scim.OkAsync(HttpMethod.Put, $"/Users/{patId}", ScimUserBody("pat", "pocket-1", "pat@example.com", "Pat Example"))).GetProperty("active").GetBoolean());
        // The hourly PUT that changes nothing logs nothing.
        var events = Events(app).Count;
        await scim.OkAsync(HttpMethod.Put, $"/Users/{patId}", ScimUserBody("pat", "pocket-1", "pat@example.com", "Pat Example"));
        Assert.Equal(events, Events(app).Count);

        // Turned off by an admin: the provider can't turn them on.
        await Ok<JsonElement>(await admin.PatchAsJsonAsync($"/api/users/{patId}", new { disabled = true }, Json));
        Assert.False((await scim.OkAsync(HttpMethod.Put, $"/Users/{patId}", ScimUserBody("pat", "pocket-1", "pat@example.com", "Pat Example"))).GetProperty("active").GetBoolean());
        await Ok<JsonElement>(await admin.PatchAsJsonAsync($"/api/users/{patId}", new { disabled = false }, Json));

        // Removed: disabled, unlinked, tokens revoked; they stay a user.
        Assert.Equal(204, (int)(await scim.SendAsync(HttpMethod.Delete, $"/Users/{patId}")).StatusCode);
        var removed = Single<GearsUser>(app, u => u.Id.ToString() == patId);
        Assert.True(removed.Disabled);
        Assert.DoesNotContain(Db(app).Find<UserLogin>(q => q.ToList()), l => l.UserId == removed.Id);
        Assert.Null(app.Services.GetRequiredService<AccessTokenService>().Validate(patToken));
        Assert.Equal(SignInOutcome.Deprovisioned, Events(app).Last().Outcome);
        await scim.FailsAsync(HttpMethod.Get, $"/Users/{patId}", 404);
        Assert.Equal(0, (await scim.GetAsync("/Users")).GetProperty("totalResults").GetInt32());

        // Sent again, they're the same user, linked and on again.
        var back = await scim.OkAsync(HttpMethod.Post, "/Users", ScimUserBody("pat", "pocket-1", "pat@example.com", "Pat Example"), 201);
        Assert.Equal((patId, true), (back.GetProperty("id").GetString(), back.GetProperty("active").GetBoolean()));

        // A removed provider leaves the users it turned off off, as if by hand.
        await scim.OkAsync(HttpMethod.Put, $"/Users/{patId}", ScimUserBody("pat", "pocket-1", "pat@example.com", "Pat Example", active: false));
        Assert.Equal(204, (int)(await admin.DeleteAsync($"/api/identity-providers/{providerId}")).StatusCode);
        var left = Single<GearsUser>(app, u => u.Id.ToString() == patId);
        Assert.True(left.Disabled);
        Assert.Null(left.DisabledBy);
    }

    [Fact]
    public async Task ScimUsers_EntrasWay_FilteredAndPatched_AndLinkedByEmailWhenTheProviderDoes()
    {
        using var app = NewApp();
        await using var idp = await FakeIdentityProvider.StartAsync();
        var admin = await app.ActivateAsync();
        var (_, scim) = await ScimProviderAsync(app, admin, idp, b => { b["linkByVerifiedEmail"] = true; b["allowedDomains"] = "contoso.com"; });
        await MemberAsync(app, admin, null, "lee@contoso.com", null);
        var leeId = (await UserAsync(admin, "lee@contoso.com")).GetProperty("id").GetString()!;

        // Entra looks someone up first, then creates them.
        Assert.Equal(0, (await scim.GetAsync("/Users?filter=" + Uri.EscapeDataString("userName eq \"pat@contoso.com\""))).GetProperty("totalResults").GetInt32());
        var pat = await scim.OkAsync(HttpMethod.Post, "/Users", ScimUserBody("pat@contoso.com", "oid-1", "pat@contoso.com", "Pat Contoso"), 201);
        var patId = pat.GetProperty("id").GetString()!;
        foreach (var filter in new[] { "userName eq \"PAT@contoso.com\"", "externalId eq \"oid-1\"", $"id eq \"{patId}\" and userName eq \"pat@contoso.com\"" })
            Assert.Equal(patId, (await scim.GetAsync("/Users?filter=" + Uri.EscapeDataString(filter))).GetProperty("Resources")[0].GetProperty("id").GetString());
        await scim.FailsAsync(HttpMethod.Get, "/Users?filter=" + Uri.EscapeDataString("userName co \"pat\""), 400, "invalidFilter");

        // A user with the email, made by hand, is linked: the provider links by verified email.
        var lee = await scim.OkAsync(HttpMethod.Post, "/Users", ScimUserBody("lee@contoso.com", "oid-2", "lee@contoso.com", "Lee"), 201);
        Assert.Equal(leeId, lee.GetProperty("id").GetString());

        // PATCH as Entra sends it: capitalized ops, booleans as text, paths and objects, attributes Gears doesn't keep.
        await scim.OkAsync(HttpMethod.Patch, $"/Users/{patId}", Patch(new { op = "Replace", path = "active", value = "False" }));
        Assert.True(Single<GearsUser>(app, u => u.Id.ToString() == patId).Disabled);
        await scim.OkAsync(HttpMethod.Patch, $"/Users/{patId}", Patch(new { op = "Replace", path = "active", value = "True" }));
        var changed = await scim.OkAsync(HttpMethod.Patch, $"/Users/{patId}", Patch(
            new { op = "Replace", value = new Dictionary<string, object> { ["displayName"] = "Pat Renamed", ["emails[type eq \"work\"].value"] = "pat.renamed@contoso.com" } },
            new { op = "Add", path = "urn:ietf:params:scim:schemas:extension:enterprise:2.0:User:department", value = "Sales" }));
        Assert.Equal(("Pat Renamed", "pat.renamed@contoso.com", true), (changed.GetProperty("displayName").GetString(),
            changed.GetProperty("emails")[0].GetProperty("value").GetString(), changed.GetProperty("active").GetBoolean()));
        await scim.FailsAsync(HttpMethod.Patch, $"/Users/{patId}", 409, "uniqueness", Patch(new { op = "replace", path = "emails[type eq \"work\"].value", value = "lee@contoso.com" }));
        await scim.FailsAsync(HttpMethod.Patch, $"/Users/{patId}", 400, "invalidSyntax", Patch(new { op = "move", path = "active", value = true }));
    }

    [Fact]
    public async Task ScimGroups_CountThroughTheProvidersMappings_AndDecideThemOverTheGroupsClaim()
    {
        using var app = NewApp();
        await using var idp = await FakeIdentityProvider.StartAsync();
        var admin = await app.ActivateAsync();
        var (providerId, scim) = await ScimProviderAsync(app, admin, idp);
        var shop = await ProjectAsync(admin, "Shop");
        var builders = await GroupAsync(admin, "Builders");
        await Ok<JsonElement>(await admin.PutAsJsonAsync($"/api/projects/{shop}/groups/{builders}", new { role = "Builder" }, Json));
        await MapAsync(admin, providerId, new { group = "eng", target = "Group", groupId = builders });

        var pat = (await scim.OkAsync(HttpMethod.Post, "/Users", ScimUserBody("pat", "p-1", "pat@example.com", "Pat"), 201)).GetProperty("id").GetString()!;
        var sam = (await scim.OkAsync(HttpMethod.Post, "/Users", ScimUserBody("sam", "p-2", "sam@example.com", "Sam"), 201)).GetProperty("id").GetString()!;
        string? RoleOn(string userId) => Db(app).Find<ServerGroupMember>(q => q.ToList()).Any(m => m.UserId.ToString() == userId && m.GroupId.ToString() == builders) ? "Builder" : null;

        // eng is mapped: Pat, in it, is in Builders for the provider, so Builder on Shop. other gives nothing.
        var eng = await scim.OkAsync(HttpMethod.Post, "/Groups", new
        {
            schemas = new[] { ScimService.GroupSchema }, displayName = "eng", externalId = "g-1", members = new[] { new { value = pat }, new { value = "not-a-user" } }
        }, 201);
        var engId = eng.GetProperty("id").GetString()!;
        Assert.Equal(pat, Assert.Single(eng.GetProperty("members").EnumerateArray()).GetProperty("value").GetString());
        await scim.OkAsync(HttpMethod.Post, "/Groups", new { schemas = new[] { ScimService.GroupSchema }, displayName = "other", members = new[] { new { value = sam } } }, 201);
        await scim.FailsAsync(HttpMethod.Post, "/Groups", 409, "uniqueness", new { displayName = "ENG" });
        Assert.Equal(("Builder", null), (RoleOn(pat), RoleOn(sam)));
        Assert.Equal(providerId, Single<ServerGroupMember>(app, m => m.UserId.ToString() == pat).Source);
        Assert.Equal("Builder", (await MembersAsync(admin, shop)).Single(m => m.GetProperty("email").GetString() == "pat@example.com").GetProperty("role").GetString());

        // Entra's way: members added and removed by PATCH; groups looked up without their members.
        await scim.OkAsync(HttpMethod.Patch, $"/Groups/{engId}", Patch(new { op = "Add", path = "members", value = new[] { new { value = sam } } }));
        await scim.OkAsync(HttpMethod.Patch, $"/Groups/{engId}", Patch(new { op = "Remove", path = $"members[value eq \"{pat}\"]" }));
        Assert.Equal((null, "Builder"), (RoleOn(pat), RoleOn(sam)));
        var found = (await scim.GetAsync("/Groups?excludedAttributes=members&filter=" + Uri.EscapeDataString("displayName eq \"eng\""))).GetProperty("Resources")[0];
        Assert.Equal(engId, found.GetProperty("id").GetString());
        Assert.False(found.TryGetProperty("members", out _));
        Assert.Contains((await scim.GetAsync($"/Users/{sam}")).GetProperty("groups").EnumerateArray(), g => g.GetProperty("display").GetString() == "eng");

        // The SCIM groups decide at sign-in now: a groups claim without eng changes nothing.
        idp.User = new FakeUser("p-2", "sam@example.com", true, "Sam", Groups: []);
        Assert.Equal("/projects", (await SsoAsync(new Browser(app))).Location);
        Assert.Equal("Builder", RoleOn(sam));

        // Renamed (PUT): eng no longer matches, until a mapping names its id.
        await scim.OkAsync(HttpMethod.Put, $"/Groups/{engId}", new { schemas = new[] { ScimService.GroupSchema }, displayName = "engineering", externalId = "g-1", members = new[] { new { value = sam } } });
        Assert.Null(RoleOn(sam));
        await MapAsync(admin, providerId, new { group = "g-1", target = "Group", groupId = builders });
        await SsoAsync(new Browser(app));
        Assert.Equal("Builder", RoleOn(sam));

        // Deleted: what it gave goes.
        Assert.Equal(204, (int)(await scim.SendAsync(HttpMethod.Delete, $"/Groups/{engId}")).StatusCode);
        Assert.Null(RoleOn(sam));
        await scim.FailsAsync(HttpMethod.Get, $"/Groups/{engId}", 404);

        // A user removed takes their provider memberships with them.
        await scim.OkAsync(HttpMethod.Post, "/Groups", new { displayName = "eng-2", externalId = "g-1", members = new[] { new { value = sam } } }, 201);
        Assert.Equal("Builder", RoleOn(sam));
        await scim.SendAsync(HttpMethod.Delete, $"/Users/{sam}");
        Assert.Null(RoleOn(sam));
    }
}
