using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Ternary.Data;
using Ternary.Gears.Licensing;
using Ternary.Gears.Records;
using Ternary.Gears.Workspaces;
using static Ternary.Gears.Server.Tests.GearsApp;

namespace Ternary.Gears.Server.Tests;

/// <summary>
/// Project-Dashboard-Plan step 4: an environment's versions. Gears' own; the Ternary.Data version the
/// project pins beside the one this Gears ships (an older pin is what Update Development raises);
/// and the parts wanted running that are behind (none while nothing is started). Viewers read it.
/// </summary>
[Trait("Category", "Integration")]
public class VersionsTests
{
    [Fact]
    public async Task An_environment_says_what_it_runs_and_what_is_behind()
    {
        using var app = new GearsApp(Edition.Enterprise);
        var owner = await app.ActivateAsync();
        var id = (await Ok<JsonElement>(await owner.PostAsJsonAsync("/api/projects", new { name = "Versions Shop", provider = "SqlLite" }, Json))).GetProperty("id").GetString()!;
        await SaveModelAsync(owner, id, new { models = new[] { new { name = "Order", properties = new object[] { new { name = "Number", type = "String", maxLength = 20 } } } } });

        var versions = await Ok<JsonElement>(await owner.GetAsync($"/api/projects/{id}/environments/development/versions"));
        Assert.Equal(LicenseService.GearsVersion, versions.GetProperty("gears").GetString());
        var shipped = versions.GetProperty("ternaryData").GetProperty("shipped").GetString();
        Assert.False(string.IsNullOrEmpty(shipped));
        Assert.Equal(shipped, versions.GetProperty("ternaryData").GetProperty("pinned").GetString());
        Assert.Empty(versions.GetProperty("parts").EnumerateArray());

        // An older pin, as a project made by an earlier Gears has: said beside the one shipped.
        var project = app.Services.GetRequiredService<IDataSourceProvider<IGearsRecord, Key>>().Find<GearsProject>(q => q.ToList()).Single(p => p.Id.ToString() == id);
        var props = Path.Combine(app.Services.GetRequiredService<ProjectWorkspace>().Root(project), "Directory.Packages.props");
        File.WriteAllText(props, File.ReadAllText(props).Replace($"Include=\"Ternary.Data.Core\" Version=\"{shipped}\"", "Include=\"Ternary.Data.Core\" Version=\"0.0.1\""));
        versions = await Ok<JsonElement>(await owner.GetAsync($"/api/projects/{id}/environments/development/versions"));
        Assert.Equal(("0.0.1", shipped), (versions.GetProperty("ternaryData").GetProperty("pinned").GetString(), versions.GetProperty("ternaryData").GetProperty("shipped").GetString()));

        await Problem(await owner.GetAsync($"/api/projects/{id}/environments/nowhere/versions"), 404, "not_found");
    }
}
