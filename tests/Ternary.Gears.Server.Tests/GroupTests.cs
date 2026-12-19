using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Ternary.Data;
using Ternary.Gears.Licensing;
using Ternary.Gears.Projects;
using Ternary.Gears.Records;
using Ternary.Gears.Users;
using static Ternary.Gears.Server.Tests.GearsApp;

namespace Ternary.Gears.Server.Tests;

/// <summary>
/// Authentication plan AU12: groups are the server's. Admins make them and say who's in them;
/// each environment maps the group names its project uses to them (by default, the group of the
/// same name); projects give them roles; what came before converts at start.
/// </summary>
public class GroupTests
{
    private static async Task<string> ProjectAsync(HttpClient owner, string name)
        => (await Ok<JsonElement>(await owner.PostAsJsonAsync("/api/projects", new { name, provider = "Sqlite" }, Json))).GetProperty("id").GetString()!;

    private static async Task<string> UserIdAsync(HttpClient admin, string email)
        => (await Ok<JsonElement>(await admin.GetAsync("/api/users"))).EnumerateArray()
            .Single(u => u.GetProperty("email").GetString() == email).GetProperty("id").GetString()!;

    [Fact]
    public async Task Groups_are_the_servers_made_by_admins_and_hold_any_user()
    {
        using var app = new GearsApp(Edition.Enterprise);
        var admin = await app.ActivateAsync();
        var id = await ProjectAsync(admin, "Grouped");
        var ada = await MemberAsync(app, admin, id, "ada@example.com", "Owner");
        await MemberAsync(app, admin, null, "outsider@example.com", null);
        var outsider = await UserIdAsync(admin, "outsider@example.com");

        var finance = await Ok<JsonElement>(await admin.PostAsJsonAsync("/api/groups", new { name = "Finance", description = " Pays the bills " }, Json));
        var financeId = finance.GetProperty("id").GetString()!;
        Assert.Equal(("Finance", "Pays the bills"), (finance.GetProperty("name").GetString(), finance.GetProperty("description").GetString()));
        await Problem(await admin.PostAsJsonAsync("/api/groups", new { name = "finance" }, Json), 409, "conflict");
        await Problem(await admin.PostAsJsonAsync("/api/groups", new { name = "  " }, Json), 400, "validation");
        await Problem(await admin.PostAsJsonAsync("/api/groups", new { name = "a/b" }, Json), 400, "validation");

        // Anyone can be in one, on a project or not.
        var withOutsider = await Ok<JsonElement>(await admin.PutAsync($"/api/groups/{financeId}/members/{outsider}", null));
        var member = Assert.Single(withOutsider.GetProperty("members").EnumerateArray());
        Assert.Equal((outsider, JsonValueKind.Null), (member.GetProperty("userId").GetString(), member.GetProperty("source").ValueKind));

        // Only admins manage them, project Owners included; anyone signed in can list their names.
        await Problem(await ada.PostAsJsonAsync("/api/groups", new { name = "Mine" }, Json), 403, "forbidden");
        await Problem(await ada.GetAsync("/api/groups"), 403, "forbidden");
        await Problem(await ada.PutAsync($"/api/groups/{financeId}/members/{outsider}", null), 403, "forbidden");
        Assert.Equal(["Finance"], (await Ok<JsonElement>(await ada.GetAsync("/api/groups/names"))).EnumerateArray().Select(g => g.GetProperty("name").GetString()));

        // Renamed; a member out; deleted.
        var renamed = await Ok<JsonElement>(await admin.PutAsJsonAsync($"/api/groups/{financeId}", new { name = "Accounts", description = (string?)null }, Json));
        Assert.Equal(("Accounts", JsonValueKind.Null), (renamed.GetProperty("name").GetString(), renamed.GetProperty("description").ValueKind));
        Assert.Equal(0, (await Ok<JsonElement>(await admin.DeleteAsync($"/api/groups/{financeId}/members/{outsider}"))).GetProperty("members").GetArrayLength());
        Assert.True((await admin.DeleteAsync($"/api/groups/{financeId}")).IsSuccessStatusCode);
        Assert.Empty((await Ok<JsonElement>(await admin.GetAsync("/api/groups"))).EnumerateArray());
    }

    [Fact]
    public async Task Environments_map_the_names_their_project_uses_and_a_name_with_no_map_is_its_own_group()
    {
        using var app = new GearsApp(Edition.Enterprise);
        var admin = await app.ActivateAsync();
        var id = await ProjectAsync(admin, "Mapped");
        await AddEnvironmentsAsync(admin, id, "Production");
        var ada = await MemberAsync(app, admin, id, "ada@example.com", "Editor");
        var bo = await MemberAsync(app, admin, id, "bo@example.com", "Owner");
        var adaId = await UserIdAsync(admin, "ada@example.com");
        var boId = await UserIdAsync(admin, "bo@example.com");
        var finance = await GroupAsync(admin, "Finance", adaId);
        var testers = await GroupAsync(admin, "Finance testers", boId);
        var groups = app.Services.GetRequiredService<GroupService>();
        var project = Ternary.Data.Key.Parse(id);
        IReadOnlyList<string> Of(string env, string user) => groups.GroupsOf(project, new EnvironmentSlug(env), Ternary.Data.Key.Parse(user));

        // With no map, Finance is the Finance group everywhere.
        Assert.Equal(["Finance"], Of("development", adaId));
        Assert.Equal(["Finance testers"], Of("development", boId));

        // Development's Finance is the testers; Production keeps the real one. Owners map, anyone on the project sees.
        await Problem(await ada.PutAsJsonAsync($"/api/projects/{id}/environments/development/groups/Finance", new { groupIds = new[] { testers } }, Json), 403, "forbidden");
        var mapped = await MapGroupAsync(bo, id, "development", "Finance", testers);
        Assert.True(mapped.GetProperty("mapped").GetBoolean());
        Assert.Equal([boId], mapped.GetProperty("members").EnumerateArray().Select(m => m.GetString()));
        Assert.Equal(["Finance", "Finance testers"], Of("development", boId).Order());
        Assert.Empty(Of("development", adaId));
        Assert.Equal(["Finance"], Of("production", adaId));

        // The list: every name, mapped or a group's own, and whether the project's pages, models or files use it.
        await SaveModelAsync(admin, id, new { models = new[] { new { name = "Note", properties = new[] { new { name = "Text", type = "String", maxLength = 100 } } } } });
        await Ok<JsonElement>(await admin.PutAsJsonAsync($"/api/projects/{id}/pages/Home", new { page = new { name = "Home" } }, Json));
        await Ok<JsonElement>(await admin.PutAsJsonAsync($"/api/projects/{id}/app-builder/navigation", new
        {
            menu = Array.Empty<object>(), hidden = Array.Empty<string>(), access = new Dictionary<string, string[]> { ["Home"] = ["Finance", "Auditors"] }
        }, Json));
        var listed = (await Ok<JsonElement>(await ada.GetAsync($"/api/projects/{id}/environments/development/groups"))).EnumerateArray()
            .ToDictionary(g => g.GetProperty("name").GetString()!);
        Assert.Equal(["Auditors", "Finance", "Finance testers"], listed.Keys.Order());
        Assert.True(listed["Finance"].GetProperty("mapped").GetBoolean() && listed["Finance"].GetProperty("used").GetBoolean());
        Assert.Equal("Finance testers", Assert.Single(listed["Finance"].GetProperty("groups").EnumerateArray()).GetProperty("name").GetString());
        // A name the menu uses that nothing stands for: flagged, nobody in it.
        Assert.True(listed["Auditors"].GetProperty("used").GetBoolean());
        Assert.Equal(0, listed["Auditors"].GetProperty("groups").GetArrayLength());
        Assert.False(listed["Finance testers"].GetProperty("mapped").GetBoolean() || listed["Finance testers"].GetProperty("used").GetBoolean());

        // Several groups, or none: nobody here, though there's a group of the name.
        await MapGroupAsync(bo, id, "production", "Finance", finance, testers);
        Assert.Equal(["Finance", "Finance testers"], Of("production", boId).Order());
        await MapGroupAsync(bo, id, "production", "Finance");
        Assert.Empty(Of("production", adaId));
        Assert.Equal(["Finance testers"], [.. Of("production", boId)]);

        // Unmapped: the group of the name again. A deleted group leaves the names that mapped to it.
        Assert.Equal(204, (int)(await bo.DeleteAsync($"/api/projects/{id}/environments/production/groups/Finance")).StatusCode);
        Assert.Equal(["Finance"], Of("production", adaId));
        Assert.True((await admin.DeleteAsync($"/api/groups/{testers}")).IsSuccessStatusCode);
        Assert.Empty(Of("development", boId));
        Assert.Equal(["Finance"], Of("development", adaId));
    }

    [Fact]
    public async Task Projects_give_groups_roles_and_a_user_has_the_highest()
    {
        using var app = new GearsApp(Edition.Community); // 5 seats
        var admin = await app.ActivateAsync();
        var id = await ProjectAsync(admin, "Roles");
        var owner = await MemberAsync(app, admin, id, "owner@example.com", "Owner");
        var viewer = await MemberAsync(app, admin, id, "viewer@example.com", "Viewer");
        await MemberAsync(app, admin, null, "pat@example.com", null);
        var patId = await UserIdAsync(admin, "pat@example.com");
        var viewerId = await UserIdAsync(admin, "viewer@example.com");
        var ops = await GroupAsync(admin, "Ops", patId, viewerId);

        // Pat isn't on the project until Ops gets a role; the viewer has Viewer by hand and Builder through Ops.
        await Problem(await viewer.PutAsJsonAsync($"/api/projects/{id}/groups/{ops}", new { role = "Editor" }, Json), 403, "forbidden");
        var given = await Ok<JsonElement>(await owner.PutAsJsonAsync($"/api/projects/{id}/groups/{ops}", new { role = "Builder" }, Json));
        Assert.Equal(("Ops", "Builder", 2), (given.GetProperty("name").GetString(), given.GetProperty("role").GetString(), given.GetProperty("members").GetInt32()));
        var members = (await Ok<JsonElement>(await owner.GetAsync($"/api/projects/{id}/members"))).EnumerateArray().ToDictionary(m => m.GetProperty("email").GetString()!);
        Assert.Equal(("Builder", JsonValueKind.Null), (members["pat@example.com"].GetProperty("role").GetString(), members["pat@example.com"].GetProperty("direct").ValueKind));
        Assert.Equal(("Builder", "Viewer"), (members["viewer@example.com"].GetProperty("role").GetString(), members["viewer@example.com"].GetProperty("direct").GetString()));
        Assert.Equal("Ops", Assert.Single(members["viewer@example.com"].GetProperty("via").EnumerateArray()).GetProperty("name").GetString());
        Assert.Equal("Builder", (await Ok<JsonElement>(await viewer.GetAsync($"/api/projects/{id}"))).GetProperty("role").GetString());

        // Removing a member by hand takes only their own role; one only through a group can't be.
        Assert.True((await owner.DeleteAsync($"/api/projects/{id}/members/{viewerId}")).IsSuccessStatusCode);
        Assert.Equal("Builder", (await Ok<JsonElement>(await viewer.GetAsync($"/api/projects/{id}"))).GetProperty("role").GetString());
        await Problem(await owner.DeleteAsync($"/api/projects/{id}/members/{patId}"), 409, "conflict");

        // Seats: Ops' members count as Builders. Its members' seats need room (admin, owner, pat, viewer = 4 of 5).
        await MemberAsync(app, admin, null, "one@example.com", null);
        await MemberAsync(app, admin, null, "two@example.com", null);
        var one = await UserIdAsync(admin, "one@example.com");
        var two = await UserIdAsync(admin, "two@example.com");
        await Ok<JsonElement>(await admin.PutAsync($"/api/groups/{ops}/members/{one}", null));
        await Problem(await admin.PutAsync($"/api/groups/{ops}/members/{two}", null), 403, "license_limit");
        var crew = await GroupAsync(admin, "Crew", two);
        await Problem(await owner.PutAsJsonAsync($"/api/projects/{id}/groups/{crew}", new { role = "Editor" }, Json), 403, "license_limit");
        await Ok<JsonElement>(await owner.PutAsJsonAsync($"/api/projects/{id}/groups/{crew}", new { role = "Viewer" }, Json));

        // The project keeps an Owner: a group that holds the only one can't lose it.
        // (The admin made the project, so is its Owner by hand: off it first.)
        var heads = await GroupAsync(admin, "Heads", await UserIdAsync(admin, "owner@example.com"));
        await Ok<JsonElement>(await admin.PutAsJsonAsync($"/api/projects/{id}/groups/{heads}", new { role = "Owner" }, Json));
        var ownerId = await UserIdAsync(admin, "owner@example.com");
        Assert.True((await admin.DeleteAsync($"/api/projects/{id}/members/{await UserIdAsync(admin, "dev@ternary.local")}")).IsSuccessStatusCode);
        Assert.True((await admin.DeleteAsync($"/api/projects/{id}/members/{ownerId}")).IsSuccessStatusCode);
        await Problem(await admin.DeleteAsync($"/api/projects/{id}/groups/{heads}"), 409, "conflict");
        await Problem(await admin.DeleteAsync($"/api/groups/{heads}/members/{ownerId}"), 409, "conflict");
        await Problem(await admin.DeleteAsync($"/api/groups/{heads}"), 409, "conflict");

        // Taking Ops' role away takes Pat off the project.
        Assert.Equal(204, (int)(await owner.DeleteAsync($"/api/projects/{id}/groups/{ops}")).StatusCode);
        Assert.DoesNotContain((await Ok<JsonElement>(await owner.GetAsync($"/api/projects/{id}/members"))).EnumerateArray(),
            m => m.GetProperty("email").GetString() == "pat@example.com");
        Assert.Equal(["Crew", "Heads"], (await Ok<JsonElement>(await owner.GetAsync($"/api/projects/{id}/groups"))).EnumerateArray().Select(g => g.GetProperty("name").GetString()));
    }

    [Fact]
    public async Task Environment_groups_and_provider_mappings_from_before_convert_once()
    {
        using var app = new GearsApp(Edition.Enterprise);
        var admin = await app.ActivateAsync();
        var shop = await ProjectAsync(admin, "Shop");
        await AddEnvironmentsAsync(admin, shop, "Production");
        var desk = await ProjectAsync(admin, "Desk");
        await MemberAsync(app, admin, shop, "ada@example.com", "Editor");
        await MemberAsync(app, admin, null, "pat@example.com", null);
        var ada = Ternary.Data.Key.Parse(await UserIdAsync(admin, "ada@example.com"));
        var pat = Ternary.Data.Key.Parse(await UserIdAsync(admin, "pat@example.com"));
        var db = app.Services.GetRequiredService<IDataSourceProvider<IGearsRecord, Key>>();
        var shopKey = Ternary.Data.Key.Parse(shop);
        var deskKey = Ternary.Data.Key.Parse(desk);

        // As before AU12: Finance in Shop's Development and Production, Legal in Development, a provider's mappings.
        var provider = db.Insert(new IdentityProvider { Name = "Pocket ID", Slug = "pocket", Issuer = "https://id.example.com", ClientId = "gears" });
        var devFinance = db.Insert(new GearsGroup { ProjectId = shopKey, Environment = "development", Name = "Finance", Description = "Pays" });
        var prodFinance = db.Insert(new GearsGroup { ProjectId = shopKey, Environment = "production", Name = "Finance" });
        var legal = db.Insert(new GearsGroup { ProjectId = shopKey, Environment = "development", Name = "Legal" });
        db.Insert(new GearsGroupMember { GroupId = devFinance.Id, UserId = ada });
        db.Insert(new GearsGroupMember { GroupId = legal.Id, UserId = pat, Source = provider.Id.ToString() });
        db.Insert(new GroupMapping { Provider = provider.Id.ToString(), Group = "legal", Target = GroupMappingTarget.UserGroup, UserGroupId = legal.Id.ToString(), ProjectId = shop });
        db.Insert(new GroupMapping { Provider = provider.Id.ToString(), Group = "eng/ops", Target = GroupMappingTarget.ProjectRole, ProjectId = shop, Role = ProjectRole.Builder });
        db.Insert(new GroupMapping { Provider = provider.Id.ToString(), Group = "eng/ops", Target = GroupMappingTarget.ProjectRole, ProjectId = desk, Role = ProjectRole.Viewer });
        db.Insert(new ProjectMember { ProjectId = deskKey, UserId = pat, Role = ProjectRole.Viewer, Source = provider.Id.ToString() });

        var migration = app.Services.GetRequiredService<GroupMigration>();
        var result = migration.Run();
        Assert.Equal((3, 3, 1), (result.Groups, result.Mappings, result.Memberships));
        Assert.False(migration.Run().Any);

        // Finance clashed, so each became its own group, which its environment maps; Legal kept its name.
        var groups = app.Services.GetRequiredService<GroupService>();
        var all = groups.List(app.Services.GetRequiredService<UserService>().FindByEmail("dev@ternary.local")!).ToDictionary(g => g.Name);
        Assert.Equal(["Finance Shop Development", "Finance Shop Production", "Legal", "Pocket ID eng ops"], all.Keys.Order());
        Assert.Equal("Pays", all["Finance Shop Development"].Description);
        // (A user is in their own groups by their own names too, where no map takes the name.)
        Assert.Equal(["Finance", "Finance Shop Development"], groups.GroupsOf(shopKey, new EnvironmentSlug("development"), ada).Order());
        Assert.Equal(["Legal", "Pocket ID eng ops"], groups.GroupsOf(shopKey, new EnvironmentSlug("development"), pat).Order());
        Assert.DoesNotContain("Finance", groups.GroupsOf(shopKey, new EnvironmentSlug("production"), ada));
        Assert.Equal(provider.Id.ToString(), Assert.Single(all["Legal"].Members).Source);

        // The mappings point at groups now; the roles they gave come through "Pocket ID eng ops", with Pat in it for the provider.
        var mappings = db.Find<GroupMapping>(q => q.ToList()).ToList();
        Assert.All(mappings, m => Assert.Equal(GroupMappingTarget.Group, m.Target));
        Assert.Equal(2, mappings.Count);
        Assert.Equal([("Desk", ProjectRole.Viewer), ("Shop", ProjectRole.Builder)], all["Pocket ID eng ops"].Projects.Select(p => (p.Name, p.Role)));
        Assert.Equal((pat.ToString(), provider.Id.ToString()), (Assert.Single(all["Pocket ID eng ops"].Members).UserId, all["Pocket ID eng ops"].Members[0].Source));
        Assert.DoesNotContain(db.Find<ProjectMember>(q => q.ToList()), m => m.UserId == pat);
        Assert.Equal("Builder", (await Ok<JsonElement>(await admin.GetAsync($"/api/projects/{shop}/members"))).EnumerateArray()
            .Single(m => m.GetProperty("email").GetString() == "pat@example.com").GetProperty("role").GetString());
        Assert.Empty(db.Find<GearsGroup>(q => q.ToList()));
        Assert.Empty(db.Find<GearsGroupMember>(q => q.ToList()));
    }
}
