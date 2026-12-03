using System.Net.Http.Json;
using System.Text.Json;
using Ternary.Gears.Licensing;
using static Ternary.Gears.Server.Tests.GearsApp;

namespace Ternary.Gears.Server.Tests;

/// <summary>
/// File-Storage-Plan S6b step 3: File Category grants per environment, kept in its Project
/// Database (<c>gears_file_grants</c>). Owners give them to groups and to Viewer or Editor; each
/// environment has its own; a renamed category's grants follow in Development; a recreated
/// database keeps them. Real builds; needs the local package feed.
/// </summary>
[Trait("Category", "Integration")]
public class FileGrantTests
{
    [Fact]
    public async Task Each_environment_keeps_its_own_category_grants()
    {
        Assert.SkipUnless(Directory.Exists(Path.Combine(GearsRoot, "artifacts", "packages")), "Run build/pack-local.ps1 first.");
        using var app = new GearsApp(Edition.Enterprise);
        var owner = await app.ActivateAsync();
        var id = (await Ok<JsonElement>(await owner.PostAsJsonAsync("/api/projects", new { name = "Granted files", provider = "SqlLite" }, Json))).GetProperty("id").GetString()!;
        await AddEnvironmentsAsync(owner, id, "Testing");
        await SaveFileCategoriesAsync(owner, id, "Legal");
        await SaveModelAsync(owner, id, new
        {
            models = new object[] { new { name = "Contract", fileType = true, fileCategory = "Legal", properties = new object[] { new { name = "Counterparty", type = "String", maxLength = 100, nullable = true } } } }
        });
        var builder = await MemberAsync(app, owner, id, "builder@example.com", "Builder");
        var viewer = await MemberAsync(app, owner, id, "viewer@example.com", "Viewer");
        string Grants(string env) => $"/api/projects/{id}/environments/{env}/file-grants";
        object Grant(string grantee, string kind, bool see = true, bool add = false)
            => new { grantee, kind, permissions = new { see, add, change = false, move = false, delete = false, manageHolds = false } };
        object Save(params object[] grants) => new { grants };
        static JsonElement Entry(JsonElement state, string category)
            => state.GetProperty("categories").EnumerateArray().Single(c => c.GetProperty("category").GetString() == category);
        static string?[] Grantees(JsonElement entry) => [.. entry.GetProperty("grants").EnumerateArray().Select(g => $"{g.GetProperty("kind").GetString()}:{g.GetProperty("grantee").GetString()}")];

        // Development lists the reserved categories and the project's, each by roles alone; Testing has no database yet.
        var state = await Ok<JsonElement>(await viewer.GetAsync(Grants("development")));
        Assert.True(state.GetProperty("available").GetBoolean());
        Assert.Equal(["Unclassified", "Data Sources", "Legal"], state.GetProperty("categories").EnumerateArray().Select(c => c.GetProperty("category").GetString()));
        Assert.Empty(Entry(state, "Legal").GetProperty("grants").EnumerateArray());
        Assert.False((await Ok<JsonElement>(await owner.GetAsync(Grants("testing")))).GetProperty("available").GetBoolean());

        // Owners give them, to groups and to Viewer or Editor (any case); a grant that allows nothing is dropped.
        await Problem(await builder.PutAsJsonAsync($"{Grants("development")}/Legal", Save(Grant("Finance", "Group")), Json), 403, "forbidden");
        await Problem(await owner.PutAsJsonAsync($"{Grants("development")}/Legal", Save(Grant("Builder", "Role")), Json), 400, "validation");
        await Problem(await owner.PutAsJsonAsync($"{Grants("development")}/Legal", Save(Grant("Fin,ance", "Group")), Json), 400, "validation");
        await Problem(await owner.PutAsJsonAsync($"{Grants("development")}/Legal", Save(Grant("Finance", "Group"), Grant("finance", "Group")), Json), 400, "validation");
        await Problem(await owner.PutAsJsonAsync($"{Grants("development")}/Gone", Save(Grant("Finance", "Group")), Json), 404, "not_found");
        var legal = await Ok<JsonElement>(await owner.PutAsJsonAsync($"{Grants("development")}/legal",
            Save(Grant("Finance", "Group", add: true), Grant("editor", "Role"), Grant("Audit", "Group", see: false)), Json));
        Assert.Equal("Legal", legal.GetProperty("category").GetString());
        Assert.Equal(["Group:Finance", "Role:Editor"], Grantees(legal));
        Assert.True(legal.GetProperty("grants")[0].GetProperty("permissions").GetProperty("add").GetBoolean());
        await Ok<JsonElement>(await owner.PutAsJsonAsync($"{Grants("development")}/Unclassified", Save(Grant("Viewer", "Role", see: false, add: true)), Json));
        Assert.Equal(["Role:Viewer"], Grantees(Entry(await Ok<JsonElement>(await viewer.GetAsync(Grants("development"))), "Unclassified")));

        // A renamed category's grants follow it in Development.
        await Ok<JsonElement>(await owner.PutAsJsonAsync($"/api/projects/{id}/file-categories", new { categories = new[] { new { name = "Agreements", originalName = "Legal" } } }, Json));
        Assert.Equal(["Group:Finance", "Role:Editor"], Grantees(Entry(await Ok<JsonElement>(await owner.GetAsync(Grants("development"))), "Agreements")));

        // Testing, once it has a database, has its own: none.
        var commit = (await Ok<JsonElement>(await owner.GetAsync($"/api/projects/{id}/environments/development"))).GetProperty("appliedCommit").GetString();
        await RunSucceedsAsync(owner, id, await Ok<JsonElement>(await owner.PostAsync($"/api/projects/{id}/environments/testing/promotion/preview", null)));
        await RunSucceedsAsync(owner, id, await Ok<JsonElement>(await owner.PostAsJsonAsync($"/api/projects/{id}/environments/testing/promotion", new { commit, confirmed = true }, Json)));
        var testing = await Ok<JsonElement>(await owner.GetAsync(Grants("testing")));
        Assert.True(testing.GetProperty("available").GetBoolean());
        Assert.Empty(Entry(testing, "Agreements").GetProperty("grants").EnumerateArray());
        await Ok<JsonElement>(await owner.PutAsJsonAsync($"{Grants("testing")}/Agreements", Save(Grant("Audit", "Group")), Json));
        Assert.Equal(["Group:Finance", "Role:Editor"], Grantees(Entry(await Ok<JsonElement>(await owner.GetAsync(Grants("development"))), "Agreements")));

        // Recreating Development's database keeps its grants.
        var run = await RunSucceedsAsync(owner, id, await Ok<JsonElement>(await owner.PostAsJsonAsync($"/api/projects/{id}/environments/development/database/recreate",
            new { confirmed = true }, Json)));
        Assert.Contains("File Category grants", run.GetProperty("log").GetString());
        Assert.Equal(["Group:Finance", "Role:Editor"], Grantees(Entry(await Ok<JsonElement>(await owner.GetAsync(Grants("development"))), "Agreements")));

        // Cleared, the category is left to roles alone.
        Assert.Empty((await Ok<JsonElement>(await owner.PutAsJsonAsync($"{Grants("development")}/Agreements", Save(), Json))).GetProperty("grants").EnumerateArray());
    }
}
