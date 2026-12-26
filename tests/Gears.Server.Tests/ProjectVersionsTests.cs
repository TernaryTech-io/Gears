using System.Net.Http.Json;
using System.Text.Json;
using Gears.Licensing;
using static Gears.Server.Tests.GearsApp;

namespace Gears.Server.Tests;

/// <summary>
/// Administration › Projects &amp; Plan: the projects the caller can see, each with its environments in
/// promote order and their versions, the newest release's number and commit; none before the first.
/// </summary>
[Trait("Category", "Integration")]
public class ProjectVersionsTests
{
    [Fact]
    public async Task Each_project_lists_its_environments_versions()
    {
        using var app = new GearsApp(Edition.Enterprise);
        var owner = await app.ActivateAsync();
        var id = (await Ok<JsonElement>(await owner.PostAsJsonAsync("/api/projects", new { name = "Release Shop", provider = "Sqlite" }, Json))).GetProperty("id").GetString()!;
        await SaveModelAsync(owner, id, new { models = new[] { new { name = "Order", properties = new object[] { new { name = "Number", type = "String", maxLength = 20 } } } } });

        var listed = await Ok<JsonElement>(await owner.GetAsync("/api/projects/versions"));
        var shop = listed.EnumerateArray().Single(p => p.GetProperty("project").GetProperty("id").GetString() == id);
        Assert.Equal("Release Shop", shop.GetProperty("project").GetProperty("name").GetString());
        var environments = shop.GetProperty("environments").EnumerateArray().ToList();
        Assert.Equal("development", environments[0].GetProperty("slug").GetString());

        // Development's version is its newest release, as its releases list it.
        var releases = await Ok<JsonElement>(await owner.GetAsync($"/api/projects/{id}/environments/development/releases"));
        Assert.Equal(releases[0].GetProperty("number").GetInt32(), environments[0].GetProperty("release").GetInt32());
        Assert.Equal(releases[0].GetProperty("commit").GetString(), environments[0].GetProperty("commit").GetString());
        // An environment nothing was released to has none.
        foreach (var later in environments.Skip(1).Where(e => e.GetProperty("release").ValueKind == JsonValueKind.Null))
            Assert.Equal(JsonValueKind.Null, later.GetProperty("commit").ValueKind);
    }
}
