using System.Net.Http.Json;
using System.Text.Json;
using Ternary.Gears.Licensing;
using Ternary.Gears.Records;
using static Ternary.Gears.Server.Tests.GearsApp;

namespace Ternary.Gears.Server.Tests;

/// <summary>
/// Authentication plan AU4, reworked by AU12: a provider's groups mapped to instance admin and to
/// server groups, which give roles on projects.
/// </summary>
public partial class SsoTests
{
    private static async Task<string> ProjectAsync(HttpClient admin, string name)
        => (await Ok<JsonElement>(await admin.PostAsJsonAsync("/api/projects", new { name, provider = "Sqlite" }, Json))).GetProperty("id").GetString()!;

    private static async Task<JsonElement[]> MapAsync(HttpClient admin, string providerId, object mapping)
        => await Ok<JsonElement[]>(await admin.PostAsJsonAsync($"/api/identity-providers/{providerId}/mappings", mapping, Json));

    /// <summary>A provider group mapped to a server group of its own, which has <paramref name="role"/> on the project.</summary>
    /// <returns>The server group's id.</returns>
    private static async Task<string> MapToRoleAsync(HttpClient admin, string providerId, string group, string projectId, string role)
    {
        var id = await GroupAsync(admin, new string([.. group.Select(c => char.IsLetterOrDigit(c) ? c : '-')]).Trim('-'));
        await Ok<JsonElement>(await admin.PutAsJsonAsync($"/api/projects/{projectId}/groups/{id}", new { role }, Json));
        await MapAsync(admin, providerId, new { group, target = "Group", groupId = id });
        return id;
    }

    private static async Task<JsonElement[]> MembersAsync(HttpClient admin, string projectId)
        => await Ok<JsonElement[]>(await admin.GetAsync($"/api/projects/{projectId}/members"));

    private static async Task<JsonElement> ServerGroupAsync(HttpClient admin, string groupId)
        => (await Ok<JsonElement[]>(await admin.GetAsync("/api/groups"))).Single(g => g.GetProperty("id").GetString() == groupId);

    /// <summary>Who's in a server group, and the provider's id or null for each.</summary>
    private static async Task<Dictionary<string, string?>> GroupMembersAsync(HttpClient admin, string groupId)
        => (await ServerGroupAsync(admin, groupId)).GetProperty("members").EnumerateArray()
            .ToDictionary(m => m.GetProperty("userId").GetString()!, m => m.GetProperty("source").GetString());

    private static JsonElement? MemberOf(JsonElement[] members, string email)
        => members.Cast<JsonElement?>().FirstOrDefault(m => m!.Value.GetProperty("email").GetString() == email);

    private static async Task<JsonElement> UserAsync(HttpClient admin, string email)
        => (await Ok<JsonElement[]>(await admin.GetAsync("/api/users"))).Single(u => u.GetProperty("email").GetString() == email);

    [Fact]
    public async Task GroupMappings_PutPeopleInGroupsThatGiveRoles_AndAdmin_AndTakeAwayOnlyWhatTheyGave()
    {
        using var app = NewApp();
        await using var idp = await FakeIdentityProvider.StartAsync();
        var admin = await app.ActivateAsync();
        var provider = await AddProviderAsync(admin, idp, b => b["justInTime"] = true);
        var providerId = provider.GetProperty("id").GetString()!;
        var shop = await ProjectAsync(admin, "Shop");
        var desk = await ProjectAsync(admin, "Desk");
        // Builders is Builder on Shop; Finance is a group the Shop's pages use, with no role of its own.
        var builders = await GroupAsync(admin, "Builders");
        await Ok<JsonElement>(await admin.PutAsJsonAsync($"/api/projects/{shop}/groups/{builders}", new { role = "Builder" }, Json));
        var finance = await GroupAsync(admin, "Finance");

        await MapAsync(admin, providerId, new { group = "gears-builders", target = "Group", groupId = builders });
        await MapAsync(admin, providerId, new { group = "gears-builders", target = "Group", groupId = finance });
        var mappings = await MapAsync(admin, providerId, new { group = "Admins", target = "Admin" });
        Assert.Equal(3, mappings.Length);
        Assert.Contains(mappings, m => m.GetProperty("groupName").GetString() == "Finance" && m.GetProperty("target").GetString() == "Group");

        // Someone the provider would create, whose groups match no mapping, isn't created.
        idp.User = new FakeUser("nobody-1", "nobody@example.com", true, "Nobody", Groups: ["other"]);
        Assert.StartsWith("/login?sso=NoMapping", (await SsoAsync(new Browser(app))).Location);
        Assert.DoesNotContain(await Ok<JsonElement[]>(await admin.GetAsync("/api/users")), u => u.GetProperty("email").GetString() == "nobody@example.com");

        // In the builders' group: in Builders and Finance, by the provider, so Builder on Shop through Builders.
        idp.User = new FakeUser("pat-1", "pat@example.com", true, "Pat", Groups: ["gears-builders", "other"]);
        var browser = new Browser(app);
        Assert.Equal("/projects", (await SsoAsync(browser)).Location);
        var patId = (await browser.MeAsync()).GetProperty("id").GetString()!;
        var pat = MemberOf(await MembersAsync(admin, shop), "pat@example.com")!.Value;
        Assert.Equal("Builder", pat.GetProperty("role").GetString());
        Assert.Equal(JsonValueKind.Null, pat.GetProperty("direct").ValueKind);
        Assert.Equal("Builders", Assert.Single(pat.GetProperty("via").EnumerateArray()).GetProperty("name").GetString());
        Assert.Equal(providerId, (await GroupMembersAsync(admin, finance))[patId]);
        Assert.StartsWith("Created just in time. Groups: Builders, Finance.", Events(app).Last().Detail);

        // A role given by hand, which the provider never touches.
        await Ok<JsonElement>(await admin.PutAsJsonAsync($"/api/projects/{desk}/members/{patId}", new { role = "Editor" }, Json));

        // Matching is exact: another case is another group. In the admins' group too: an admin by the provider.
        idp.User = idp.User with { Groups = ["Gears-Builders", "gears-builders", "Admins"] };
        await SsoAsync(new Browser(app));
        var user = await UserAsync(admin, "pat@example.com");
        Assert.True(user.GetProperty("isAdmin").GetBoolean());
        Assert.Equal("Pocket ID", user.GetProperty("adminSource").GetString());

        // Out of every mapped group at the provider: what it gave goes at the next sign-in, and
        // someone it created who now matches nothing is refused. The hand-given role stays.
        idp.User = idp.User with { Groups = ["other"] };
        Assert.StartsWith("/login?sso=NoMapping", (await SsoAsync(new Browser(app))).Location);
        Assert.Null(MemberOf(await MembersAsync(admin, shop), "pat@example.com"));
        Assert.False((await GroupMembersAsync(admin, finance)).ContainsKey(patId));
        Assert.False((await UserAsync(admin, "pat@example.com")).GetProperty("isAdmin").GetBoolean());
        var onDesk = MemberOf(await MembersAsync(admin, desk), "pat@example.com")!.Value;
        Assert.Equal(("Editor", "Editor"), (onDesk.GetProperty("role").GetString(), onDesk.GetProperty("direct").GetString()));

        // A membership the provider gave and an admin then made by hand is the hand's from then on.
        idp.User = idp.User with { Groups = ["gears-builders"] };
        await SsoAsync(new Browser(app));
        await Ok<JsonElement>(await admin.PutAsync($"/api/groups/{finance}/members/{patId}", null));
        Assert.Null((await GroupMembersAsync(admin, finance))[patId]);
        await Ok<JsonElement>(await admin.PutAsJsonAsync($"/api/identity-providers/{providerId}", new
        {
            name = "Pocket ID", slug = Slug, enabled = true, issuer = idp.Issuer, clientId = FakeIdentityProvider.ClientId, justInTime = true, allowUnmapped = true
        }, Json));
        idp.User = idp.User with { Groups = [] };
        Assert.Equal("/projects", (await SsoAsync(new Browser(app))).Location); // let in now, matching nothing
        Assert.True((await GroupMembersAsync(admin, finance)).ContainsKey(patId));
        Assert.False((await GroupMembersAsync(admin, builders)).ContainsKey(patId));
        Assert.Null(MemberOf(await MembersAsync(admin, shop), "pat@example.com"));
    }

    [Fact]
    public async Task GroupMappings_SkipAGroupWhoseRoleTheLicenseHasNoSeatFor_AndTheUserStillSignsIn()
    {
        using var app = NewApp(Edition.Community); // 5 seats: the admin's and four editors'
        await using var idp = await FakeIdentityProvider.StartAsync();
        var admin = await app.ActivateAsync();
        var provider = await AddProviderAsync(admin, idp, b => b["justInTime"] = true);
        var providerId = provider.GetProperty("id").GetString()!;
        var shop = await ProjectAsync(admin, "Shop");
        for (var i = 1; i <= 4; i++)
            await MemberAsync(app, admin, shop, $"editor{i}@example.com", "Editor");
        await MapToRoleAsync(admin, providerId, "builders", shop, "Builder");
        var readers = await MapToRoleAsync(admin, providerId, "readers", shop, "Viewer");

        idp.User = new FakeUser("pat-1", "pat@example.com", true, "Pat", Groups: ["builders", "readers"]);
        var browser = new Browser(app);
        Assert.Equal("/projects", (await SsoAsync(browser)).Location);
        // No seat for Builder: only in readers, so a Viewer (no seat).
        var pat = MemberOf(await MembersAsync(admin, shop), "pat@example.com")!.Value;
        Assert.Equal("Viewer", pat.GetProperty("role").GetString());
        Assert.True((await GroupMembersAsync(admin, readers)).ContainsKey((await browser.MeAsync()).GetProperty("id").GetString()!));
        Assert.Contains("Skipped: builders (no free seat)", Events(app).Last().Detail);
    }

    [Fact]
    public async Task GroupMappings_AreForAdmins_GiveOnlyAdminOrAGroup_AndGoWithTheGroup()
    {
        using var app = NewApp();
        await using var idp = await FakeIdentityProvider.StartAsync();
        var admin = await app.ActivateAsync();
        var provider = await AddProviderAsync(admin, idp, b => b["justInTime"] = true);
        var providerId = provider.GetProperty("id").GetString()!;
        var shop = await ProjectAsync(admin, "Shop");
        var finance = await GroupAsync(admin, "Finance");
        var editor = await MemberAsync(app, admin, null, "ed@example.com", null);
        var mappings = $"/api/identity-providers/{providerId}/mappings";

        await Problem(await editor.GetAsync(mappings), 403, "forbidden");
        await Problem(await admin.PostAsJsonAsync(mappings, new { group = "", target = "Admin" }, Json), 400, "validation");
        await Problem(await admin.PostAsJsonAsync(mappings, new { group = "builders", target = "Group" }, Json), 400, "validation");
        // Project roles come through groups now.
        await Problem(await admin.PostAsJsonAsync(mappings, new { group = "builders", target = "ProjectRole", projectId = shop, role = "Builder" }, Json), 400, "validation");
        await MapAsync(admin, providerId, new { group = "finance", target = "Group", groupId = finance });
        await Problem(await admin.PostAsJsonAsync(mappings, new { group = "finance", target = "Group", groupId = finance }, Json), 409, "conflict");
        var listed = await MapAsync(admin, providerId, new { group = "admins", target = "Admin" });
        Assert.Equal(2, (await Ok<JsonElement>(await admin.GetAsync("/api/identity-providers"))).EnumerateArray().Single().GetProperty("mappings").GetInt32());

        // Removing one leaves the other; deleting the group removes its mapping.
        var adminMapping = listed.Single(m => m.GetProperty("target").GetString() == "Admin").GetProperty("id").GetString();
        Assert.Single(await Ok<JsonElement[]>(await admin.DeleteAsync($"{mappings}/{adminMapping}")));
        Assert.Equal(204, (int)(await admin.DeleteAsync($"/api/groups/{finance}")).StatusCode);
        Assert.Empty(await Ok<JsonElement[]>(await admin.GetAsync(mappings)));

        // Removing the provider keeps what it gave, as if given by hand.
        var builders = await MapToRoleAsync(admin, providerId, "builders", shop, "Builder");
        idp.User = new FakeUser("pat-1", "pat@example.com", true, "Pat", Groups: ["builders"]);
        await SsoAsync(new Browser(app));
        var patId = (await UserAsync(admin, "pat@example.com")).GetProperty("id").GetString()!;
        Assert.Equal(providerId, (await GroupMembersAsync(admin, builders))[patId]);
        Assert.Equal(204, (int)(await admin.DeleteAsync($"/api/identity-providers/{providerId}")).StatusCode);
        Assert.Null((await GroupMembersAsync(admin, builders))[patId]);
        Assert.Equal("Builder", MemberOf(await MembersAsync(admin, shop), "pat@example.com")!.Value.GetProperty("role").GetString());
    }
}
