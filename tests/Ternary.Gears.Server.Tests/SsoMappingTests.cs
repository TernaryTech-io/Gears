using System.Net.Http.Json;
using System.Text.Json;
using Ternary.Gears.Licensing;
using Ternary.Gears.Records;
using static Ternary.Gears.Server.Tests.GearsApp;

namespace Ternary.Gears.Server.Tests;

/// <summary>Authentication plan AU4: a provider's groups mapped to instance admin, project roles and User Groups.</summary>
public partial class SsoTests
{
    private static async Task<string> ProjectAsync(HttpClient admin, string name)
        => (await Ok<JsonElement>(await admin.PostAsJsonAsync("/api/projects", new { name, provider = "Sqlite" }, Json))).GetProperty("id").GetString()!;

    private static async Task<string> UserGroupAsync(HttpClient admin, string projectId, string name)
        => (await Ok<JsonElement>(await admin.PostAsJsonAsync($"/api/projects/{projectId}/environments/development/groups", new { name }, Json))).GetProperty("id").GetString()!;

    private static async Task<JsonElement[]> MapAsync(HttpClient admin, string providerId, object mapping)
        => await Ok<JsonElement[]>(await admin.PostAsJsonAsync($"/api/identity-providers/{providerId}/mappings", mapping, Json));

    private static async Task<JsonElement[]> MembersAsync(HttpClient admin, string projectId)
        => await Ok<JsonElement[]>(await admin.GetAsync($"/api/projects/{projectId}/members"));

    private static async Task<string[]> GroupMembersAsync(HttpClient admin, string projectId, string groupId)
        => [.. (await Ok<JsonElement[]>(await admin.GetAsync($"/api/projects/{projectId}/environments/development/groups")))
            .Single(g => g.GetProperty("id").GetString() == groupId).GetProperty("members").EnumerateArray().Select(m => m.GetString()!)];

    private static JsonElement? MemberOf(JsonElement[] members, string email)
        => members.Cast<JsonElement?>().FirstOrDefault(m => m!.Value.GetProperty("email").GetString() == email);

    private static async Task<JsonElement> UserAsync(HttpClient admin, string email)
        => (await Ok<JsonElement[]>(await admin.GetAsync("/api/users"))).Single(u => u.GetProperty("email").GetString() == email);

    [Fact]
    public async Task GroupMappings_GiveRolesUserGroupsAndAdmin_AndTakeAwayOnlyWhatTheyGave()
    {
        using var app = NewApp();
        await using var idp = await FakeIdentityProvider.StartAsync();
        var admin = await app.ActivateAsync();
        var provider = await AddProviderAsync(admin, idp, b => b["justInTime"] = true);
        var providerId = provider.GetProperty("id").GetString()!;
        var shop = await ProjectAsync(admin, "Shop");
        var desk = await ProjectAsync(admin, "Desk");
        var finance = await UserGroupAsync(admin, shop, "Finance");

        await MapAsync(admin, providerId, new { group = "gears-builders", target = "ProjectRole", projectId = shop, role = "Builder" });
        await MapAsync(admin, providerId, new { group = "gears-builders", target = "UserGroup", userGroupId = finance });
        var mappings = await MapAsync(admin, providerId, new { group = "Admins", target = "Admin" });
        Assert.Equal(3, mappings.Length);
        Assert.Contains(mappings, m => m.GetProperty("userGroupName").GetString() == "Finance" && m.GetProperty("projectName").GetString() == "Shop");

        // Someone the provider would create, whose groups match no mapping, isn't created.
        idp.User = new FakeUser("nobody-1", "nobody@example.com", true, "Nobody", Groups: ["other"]);
        Assert.StartsWith("/login?sso=NoMapping", (await SsoAsync(new Browser(app))).Location);
        Assert.DoesNotContain(await Ok<JsonElement[]>(await admin.GetAsync("/api/users")), u => u.GetProperty("email").GetString() == "nobody@example.com");

        // In the builders' group: Builder on Shop and in Finance, both kept by the provider.
        idp.User = new FakeUser("pat-1", "pat@example.com", true, "Pat", Groups: ["gears-builders", "other"]);
        var browser = new Browser(app);
        Assert.Equal("/projects", (await SsoAsync(browser)).Location);
        var patId = (await browser.MeAsync()).GetProperty("id").GetString()!;
        var pat = MemberOf(await MembersAsync(admin, shop), "pat@example.com")!.Value;
        Assert.Equal(("Builder", "Pocket ID"), (pat.GetProperty("role").GetString(), pat.GetProperty("source").GetString()));
        Assert.Contains(patId, await GroupMembersAsync(admin, shop, finance));
        Assert.StartsWith("Created just in time. Groups: Builder on Shop, Finance in Shop/development.", Events(app).Last().Detail);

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
        Assert.DoesNotContain(patId, await GroupMembersAsync(admin, shop, finance));
        Assert.False((await UserAsync(admin, "pat@example.com")).GetProperty("isAdmin").GetBoolean());
        var onDesk = MemberOf(await MembersAsync(admin, desk), "pat@example.com")!.Value;
        Assert.Equal("Editor", onDesk.GetProperty("role").GetString());
        Assert.Equal(JsonValueKind.Null, onDesk.GetProperty("source").ValueKind);

        // A role the provider gave and an Owner then changed by hand is the hand's from then on.
        idp.User = idp.User with { Groups = ["gears-builders"] };
        await SsoAsync(new Browser(app));
        await Ok<JsonElement>(await admin.PutAsJsonAsync($"/api/projects/{shop}/members/{patId}", new { role = "Viewer" }, Json));
        await Ok<JsonElement>(await admin.PutAsJsonAsync($"/api/identity-providers/{providerId}", new
        {
            name = "Pocket ID", slug = Slug, enabled = true, issuer = idp.Issuer, clientId = FakeIdentityProvider.ClientId, justInTime = true, allowUnmapped = true
        }, Json));
        idp.User = idp.User with { Groups = [] };
        Assert.Equal("/projects", (await SsoAsync(new Browser(app))).Location); // let in now, matching nothing
        Assert.Equal("Viewer", MemberOf(await MembersAsync(admin, shop), "pat@example.com")!.Value.GetProperty("role").GetString());
        Assert.DoesNotContain(patId, await GroupMembersAsync(admin, shop, finance));
    }

    [Fact]
    public async Task GroupMappings_SkipASeatTheLicenseHasNoRoomFor_AndTheUserStillSignsIn()
    {
        using var app = NewApp(Edition.Community); // 5 seats: the admin's and four editors'
        await using var idp = await FakeIdentityProvider.StartAsync();
        var admin = await app.ActivateAsync();
        var provider = await AddProviderAsync(admin, idp, b => b["justInTime"] = true);
        var providerId = provider.GetProperty("id").GetString()!;
        var shop = await ProjectAsync(admin, "Shop");
        var finance = await UserGroupAsync(admin, shop, "Finance");
        for (var i = 1; i <= 4; i++)
            await MemberAsync(app, admin, shop, $"editor{i}@example.com", "Editor");
        await MapAsync(admin, providerId, new { group = "builders", target = "ProjectRole", projectId = shop, role = "Builder" });
        await MapAsync(admin, providerId, new { group = "builders", target = "UserGroup", userGroupId = finance });

        idp.User = new FakeUser("pat-1", "pat@example.com", true, "Pat", Groups: ["builders"]);
        var browser = new Browser(app);
        Assert.Equal("/projects", (await SsoAsync(browser)).Location);
        // No seat for Builder: a Viewer (no seat), still in Finance.
        var pat = MemberOf(await MembersAsync(admin, shop), "pat@example.com")!.Value;
        Assert.Equal("Viewer", pat.GetProperty("role").GetString());
        Assert.Contains((await browser.MeAsync()).GetProperty("id").GetString()!, await GroupMembersAsync(admin, shop, finance));
        Assert.Contains("Skipped: Builder on Shop (no free seat)", Events(app).Last().Detail);
    }

    [Fact]
    public async Task GroupMappings_AreForAdmins_AndGoWithWhatTheyPointAt()
    {
        using var app = NewApp();
        await using var idp = await FakeIdentityProvider.StartAsync();
        var admin = await app.ActivateAsync();
        var provider = await AddProviderAsync(admin, idp, b => b["justInTime"] = true);
        var providerId = provider.GetProperty("id").GetString()!;
        var shop = await ProjectAsync(admin, "Shop");
        var finance = await UserGroupAsync(admin, shop, "Finance");
        var editor = await MemberAsync(app, admin, null, "ed@example.com", null);
        var mappings = $"/api/identity-providers/{providerId}/mappings";

        await Problem(await editor.GetAsync(mappings), 403, "forbidden");
        await Problem(await admin.PostAsJsonAsync(mappings, new { group = "", target = "Admin" }, Json), 400, "validation");
        await Problem(await admin.PostAsJsonAsync(mappings, new { group = "builders", target = "ProjectRole", projectId = shop }, Json), 400, "validation");
        await MapAsync(admin, providerId, new { group = "builders", target = "ProjectRole", projectId = shop, role = "Builder" });
        await Problem(await admin.PostAsJsonAsync(mappings, new { group = "builders", target = "ProjectRole", projectId = shop, role = "Builder" }, Json), 409, "conflict");
        var listed = await MapAsync(admin, providerId, new { group = "finance", target = "UserGroup", userGroupId = finance });
        Assert.Equal(2, (await Ok<JsonElement>(await admin.GetAsync("/api/identity-providers"))).EnumerateArray().Single().GetProperty("mappings").GetInt32());

        // Removing one leaves the other; deleting the User Group removes its mapping.
        var roleMapping = listed.Single(m => m.GetProperty("target").GetString() == "ProjectRole").GetProperty("id").GetString();
        Assert.Single(await Ok<JsonElement[]>(await admin.DeleteAsync($"{mappings}/{roleMapping}")));
        Assert.Equal(204, (int)(await admin.DeleteAsync($"/api/projects/{shop}/environments/development/groups/{finance}")).StatusCode);
        Assert.Empty(await Ok<JsonElement[]>(await admin.GetAsync(mappings)));

        // Removing the provider keeps what it gave, as if given by hand.
        await MapAsync(admin, providerId, new { group = "builders", target = "ProjectRole", projectId = shop, role = "Builder" });
        idp.User = new FakeUser("pat-1", "pat@example.com", true, "Pat", Groups: ["builders"]);
        await SsoAsync(new Browser(app));
        Assert.Equal(204, (int)(await admin.DeleteAsync($"/api/identity-providers/{providerId}")).StatusCode);
        var pat = MemberOf(await MembersAsync(admin, shop), "pat@example.com")!.Value;
        Assert.Equal(("Builder", JsonValueKind.Null), (pat.GetProperty("role").GetString(), pat.GetProperty("source").ValueKind));
    }
}
