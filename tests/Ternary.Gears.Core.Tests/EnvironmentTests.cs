using Microsoft.Extensions.DependencyInjection;
using Ternary.Data;
using Ternary.Gears.Records;
using Ternary.Gears.Workspaces;

namespace Ternary.Gears.Core.Tests;

/// <summary>
/// Named environments: a new project has Development; more are added after it, up to five, each
/// promoted from the one before; a project from before environments were named gets its three.
/// </summary>
public class EnvironmentTests
{
    [Fact]
    public async Task Projects_start_with_Development_and_add_environments_in_promote_order()
    {
        using var host = new GearsHost(Ternary.Gears.Licensing.Edition.Enterprise);
        var admin = await host.ActivateAsync();
        var project = host.Projects.Create(admin, "Shop", null, DataSourceProvider.SqlLite);
        var environments = host.Services.GetRequiredService<EnvironmentService>();

        var development = Assert.Single(environments.List(project));
        Assert.Equal((EnvironmentSlug.Development, "Development", 0), (development.Slug, development.Name, development.Order));

        var staging = environments.Create(project, "Staging", "Checked by the client");
        Assert.Equal(("staging", 1, "Checked by the client"), (staging.Slug.Value, staging.Order, staging.Description));
        var uat = environments.Create(project, "User Acceptance", null);
        Assert.Equal("user-acceptance", uat.Slug.Value);
        Assert.Equal(EnvironmentSlug.Development, environments.SourceOf(project, staging.Slug));
        Assert.Equal(staging.Slug, environments.SourceOf(project, uat.Slug));
        Assert.Null(environments.SourceOf(project, EnvironmentSlug.Development));

        // Each has its own file database (SQLite), named by its slug.
        Assert.Contains("/staging.db", environments.ConnectionString(project, staging.Slug));

        Assert.Equal(GearsError.Conflict, Assert.Throws<GearsException>(() => environments.Create(project, "staging", null)).Error);
        environments.Create(project, "Testing", null);
        environments.Create(project, "Production", null);
        Assert.Equal(GearsError.Conflict, Assert.Throws<GearsException>(() => environments.Create(project, "Sixth", null)).Error);
        Assert.Equal(["development", "staging", "user-acceptance", "testing", "production"], environments.List(project).Select(e => e.Slug.Value));
        Assert.Equal(GearsError.NotFound, Assert.Throws<GearsException>(() => environments.Info(project, new EnvironmentSlug("nowhere"))).Error);
    }

    [Fact]
    public async Task Projects_from_before_named_environments_get_their_three()
    {
        using var host = new GearsHost(Ternary.Gears.Licensing.Edition.Enterprise);
        var admin = await host.ActivateAsync();
        var project = host.Projects.Create(admin, "Shop", null, DataSourceProvider.SqlLite);
        var db = host.Services.GetRequiredService<IDataSourceProvider<IGearsRecord, Key>>();

        // As the Gears database had it: no named environments, and Testing's row from before.
        db.Delete<GearsEnvironment>(db.Find<GearsEnvironment>(q => q.ToList()).Where(e => e.ProjectId == project.Id).ToList());
        db.Insert(new ProjectEnvironment { ProjectId = project.Id, Kind = LegacyEnvironmentKind.Testing, AppliedCommit = "abc1234" });

        var environments = host.Services.GetRequiredService<EnvironmentService>();
        var list = environments.List(project);
        Assert.Equal(["Development", "Testing", "Production"], list.Select(e => e.Name));
        Assert.Equal("abc1234", list[1].AppliedCommit);
        Assert.Equal(new EnvironmentSlug("testing"), environments.SourceOf(project, new EnvironmentSlug("production")));
    }

    [Theory]
    [InlineData("Staging", "staging")]
    [InlineData("User Acceptance", "user-acceptance")]
    [InlineData("  QA / 2  ", "qa-2")]
    [InlineData("2026 pilot", "env-2026-pilot")]
    public void Slugs_come_from_names(string name, string slug) => Assert.Equal(slug, EnvironmentSlug.FromName(name));
}
