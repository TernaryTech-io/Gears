using System.Net.Http.Json;
using System.Text.Json;
using Ternary.Gears.Licensing;
using static Ternary.Gears.Server.Tests.GearsApp;

namespace Ternary.Gears.Server.Tests;

/// <summary>
/// File-Storage-Plan S6a step 1: User Groups, each environment with its own. Owners make, rename
/// and delete them and say who's in them (the project's members); anyone on the project sees
/// them; a member taken off the project leaves its groups.
/// </summary>
public class GroupTests
{
    [Fact]
    public async Task Groups_are_kept_per_environment_and_hold_the_projects_members()
    {
        using var app = new GearsApp(Edition.Enterprise);
        var owner = await app.ActivateAsync();
        var id = (await Ok<JsonElement>(await owner.PostAsJsonAsync("/api/projects", new { name = "Grouped", provider = "SqlLite" }, Json))).GetProperty("id").GetString()!;
        await AddEnvironmentsAsync(owner, id, "Production");
        var ada = await MemberAsync(app, owner, id, "ada@example.com", "Editor");
        var bo = await MemberAsync(app, owner, id, "bo@example.com", "Viewer");
        await MemberAsync(app, owner, null, "outsider@example.com", null);
        var members = (await Ok<JsonElement>(await owner.GetAsync($"/api/projects/{id}/members"))).EnumerateArray()
            .ToDictionary(m => m.GetProperty("email").GetString()!, m => m.GetProperty("userId").GetString()!);
        var outsider = (await Ok<JsonElement>(await owner.GetAsync("/api/users"))).EnumerateArray()
            .Single(u => u.GetProperty("email").GetString() == "outsider@example.com").GetProperty("id").GetString()!;
        string Groups(string env) => $"/api/projects/{id}/environments/{env}/groups";

        // Made in Development, and in Production apart: the same name in each.
        var finance = await Ok<JsonElement>(await owner.PostAsJsonAsync(Groups("development"), new { name = "Finance", description = " Pays the bills " }, Json));
        var financeId = finance.GetProperty("id").GetString()!;
        Assert.Equal(("Finance", "Pays the bills"), (finance.GetProperty("name").GetString(), finance.GetProperty("description").GetString()));
        await Ok<JsonElement>(await owner.PostAsJsonAsync(Groups("production"), new { name = "Finance" }, Json));
        var legal = (await Ok<JsonElement>(await owner.PostAsJsonAsync(Groups("development"), new { name = "Legal" }, Json))).GetProperty("id").GetString()!;
        await Problem(await owner.PostAsJsonAsync(Groups("development"), new { name = "finance" }, Json), 409, "conflict");
        await Problem(await owner.PostAsJsonAsync(Groups("development"), new { name = "  " }, Json), 400, "validation");
        await Problem(await owner.PostAsJsonAsync(Groups("staging"), new { name = "Ops" }, Json), 404, "not_found");

        // Members: the project's, not just anyone; each environment's groups their own.
        await Ok<JsonElement>(await owner.PutAsync($"{Groups("development")}/{financeId}/members/{members["ada@example.com"]}", null));
        var two = await Ok<JsonElement>(await owner.PutAsync($"{Groups("development")}/{financeId}/members/{members["bo@example.com"]}", null));
        Assert.Equal(2, two.GetProperty("members").GetArrayLength());
        await Problem(await owner.PutAsync($"{Groups("development")}/{financeId}/members/{outsider}", null), 400, "validation");
        var production = await Ok<JsonElement>(await ada.GetAsync(Groups("production")));
        Assert.Equal(0, Assert.Single(production.EnumerateArray()).GetProperty("members").GetArrayLength());
        // Anyone on the project sees them; only Owners change them.
        var seen = await Ok<JsonElement>(await bo.GetAsync(Groups("development")));
        Assert.Equal(["Finance", "Legal"], seen.EnumerateArray().Select(g => g.GetProperty("name").GetString()));
        await Problem(await ada.PostAsJsonAsync(Groups("development"), new { name = "Mine" }, Json), 403, "forbidden");
        await Problem(await ada.DeleteAsync($"{Groups("development")}/{financeId}/members/{members["bo@example.com"]}"), 403, "forbidden");

        // Renamed; a member out; deleted.
        var renamed = await Ok<JsonElement>(await owner.PutAsJsonAsync($"{Groups("development")}/{financeId}", new { name = "Accounts", description = (string?)null }, Json));
        Assert.Equal(("Accounts", JsonValueKind.Null), (renamed.GetProperty("name").GetString(), renamed.GetProperty("description").ValueKind));
        var one = await Ok<JsonElement>(await owner.DeleteAsync($"{Groups("development")}/{financeId}/members/{members["bo@example.com"]}"));
        Assert.Equal([members["ada@example.com"]], one.GetProperty("members").EnumerateArray().Select(m => m.GetString()));
        Assert.True((await owner.DeleteAsync($"{Groups("development")}/{legal}")).IsSuccessStatusCode);

        // A member taken off the project leaves its groups.
        Assert.True((await owner.DeleteAsync($"/api/projects/{id}/members/{members["ada@example.com"]}")).IsSuccessStatusCode);
        var left = Assert.Single((await Ok<JsonElement>(await owner.GetAsync(Groups("development")))).EnumerateArray());
        Assert.Equal(0, left.GetProperty("members").GetArrayLength());
    }
}
