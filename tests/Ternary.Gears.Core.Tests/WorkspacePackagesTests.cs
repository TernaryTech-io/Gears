using Microsoft.Extensions.DependencyInjection;
using Ternary.Data;
using Ternary.Gears.Licensing;
using Ternary.Gears.Workspaces;

namespace Ternary.Gears.Core.Tests;

/// <summary>Update database moves a project to the current Ternary.Data and the server's current package feed.</summary>
public class WorkspacePackagesTests
{
    [Fact]
    public async Task UpdatePackages_points_nuget_config_at_the_current_feed()
    {
        Assert.SkipUnless(Directory.Exists(Path.Combine(GearsHost.GearsRoot, "artifacts", "packages")), "Run build/pack-local.ps1 first.");
        using var host = new GearsHost(Edition.Enterprise);
        var admin = await host.ActivateAsync();
        var project = host.Projects.Create(admin, "Online Shop", null, DataSourceProvider.Sqlite);
        var workspace = host.Services.GetRequiredService<ProjectWorkspace>();
        var root = workspace.Root(project);
        Directory.CreateDirectory(root);

        // As a project made when the feed was elsewhere (another machine, a moved folder) has them.
        var template = Path.Combine(GearsHost.GearsRoot, "src", "Ternary.Gears.Templates", "content", "gears-solution", "nuget.config");
        File.WriteAllText(Path.Combine(root, "nuget.config"), File.ReadAllText(template).Replace("GEARS_PACKAGE_FEED", "D:/old/packages"));
        File.WriteAllText(Path.Combine(root, "Directory.Packages.props"),
            """<Project><ItemGroup><PackageVersion Include="Ternary.Data.Core" Version="0.0.1" /></ItemGroup></Project>""");

        var changed = workspace.UpdatePackages(project);

        var feed = Path.GetFullPath(Path.Combine(GearsHost.GearsRoot, "artifacts", "packages")).Replace('\\', '/');
        Assert.NotNull(changed);
        Assert.Contains($"Pointed nuget.config at the package feed {feed}.", changed);
        Assert.Contains("Updated Ternary.Data to ", changed);
        var config = File.ReadAllText(Path.Combine(root, "nuget.config"));
        Assert.Contains($"<add key=\"gears\" value=\"{feed}\" />", config);
        Assert.DoesNotContain("D:/old/packages", config);
        // nuget.org stays as it was.
        Assert.Contains("<add key=\"nuget.org\" value=\"https://api.nuget.org/v3/index.json\" protocolVersion=\"3\" />", config);

        // Current: nothing to do.
        Assert.Null(workspace.UpdatePackages(project));
    }

    [Fact]
    public async Task UpdatePackages_moves_a_workers_project_off_the_old_engine_package()
    {
        using var host = new GearsHost(Edition.Enterprise);
        var admin = await host.ActivateAsync();
        var project = host.Projects.Create(admin, "Online Shop", null, DataSourceProvider.Sqlite);
        var workspace = host.Services.GetRequiredService<ProjectWorkspace>();
        // As a project the app's start left half moved: its package versions name Core, its Worker's project still the old package.
        var worker = Path.Combine(workspace.Root(project), "src", $"{project.RootNamespace}.Worker");
        Directory.CreateDirectory(worker);
        var csproj = Path.Combine(worker, $"{project.RootNamespace}.Worker.csproj");
        File.WriteAllText(csproj, """<Project><ItemGroup><PackageReference Include="Ternary.Gears.Runtime" /></ItemGroup></Project>""");

        Assert.Contains("Moved the Worker onto the renamed Gears packages.", workspace.UpdatePackages(project));
        Assert.Contains("\"Ternary.Gears.Core\"", File.ReadAllText(csproj));
        Assert.DoesNotContain("Ternary.Gears.Runtime", File.ReadAllText(csproj));
        Assert.Null(workspace.UpdatePackages(project));
    }

    [Fact]
    public async Task UpdatePackages_moves_a_workers_project_off_the_old_s3_integration_package()
    {
        using var host = new GearsHost(Edition.Enterprise);
        var admin = await host.ActivateAsync();
        var project = host.Projects.Create(admin, "Online Shop", null, DataSourceProvider.Sqlite);
        var workspace = host.Services.GetRequiredService<ProjectWorkspace>();
        var root = workspace.Root(project);
        var worker = Path.Combine(root, "src", $"{project.RootNamespace}.Worker");
        Directory.CreateDirectory(worker);
        var csproj = Path.Combine(worker, $"{project.RootNamespace}.Worker.csproj");
        File.WriteAllText(csproj, """<Project><ItemGroup><PackageReference Include="Ternary.Gears.Integrations.S3" /></ItemGroup></Project>""");
        // The package versions name both, as a props file the Worker's addition topped up would.
        var props = Path.Combine(root, "Directory.Packages.props");
        File.WriteAllText(props, """
            <Project>
              <ItemGroup>
                <PackageVersion Include="Ternary.Gears.Integrations.S3" Version="1.0.0" />
                <PackageVersion Include="Ternary.Gears.Connectors.S3" Version="1.0.0" />
              </ItemGroup>
            </Project>
            """);

        Assert.Contains("Moved the Worker onto the renamed Gears packages.", workspace.UpdatePackages(project));
        Assert.Contains("\"Ternary.Gears.Connectors.S3\"", File.ReadAllText(csproj));
        Assert.DoesNotContain("Integrations", File.ReadAllText(csproj));
        var versions = File.ReadAllText(props);
        Assert.DoesNotContain("Ternary.Gears.Integrations.S3", versions);
        Assert.Single(System.Text.RegularExpressions.Regex.Matches(versions, "\"Ternary.Gears.Connectors.S3\""));
        Assert.Null(workspace.UpdatePackages(project));
    }
}
