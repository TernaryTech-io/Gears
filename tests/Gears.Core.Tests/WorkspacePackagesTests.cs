using Microsoft.Extensions.DependencyInjection;
using Gears.Data;
using Gears.Licensing;
using Gears.Workspaces;

namespace Gears.Core.Tests;

/// <summary>Update database moves a project to the current Gears.Data and the server's current package feed.</summary>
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
        var template = Path.Combine(GearsHost.GearsRoot, "src", "Templates", "content", "gears-solution", "nuget.config");
        File.WriteAllText(Path.Combine(root, "nuget.config"), File.ReadAllText(template).Replace("GEARS_PACKAGE_FEED", "D:/old/packages"));
        File.WriteAllText(Path.Combine(root, "Directory.Packages.props"),
            """<Project><ItemGroup><PackageVersion Include="Gears.Data.Core" Version="0.0.1" /></ItemGroup></Project>""");

        var changed = workspace.UpdatePackages(project);

        var feed = Path.GetFullPath(Path.Combine(GearsHost.GearsRoot, "artifacts", "packages")).Replace('\\', '/');
        Assert.NotNull(changed);
        Assert.Contains($"Pointed nuget.config at the package feed {feed}.", changed);
        Assert.Contains("Updated Gears.Data to ", changed);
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
        File.WriteAllText(csproj, """<Project><ItemGroup><PackageReference Include="Gears.Runtime" /></ItemGroup></Project>""");

        Assert.Contains("Moved the Worker onto the renamed Gears packages.", workspace.UpdatePackages(project));
        Assert.Contains("\"Gears.Core\"", File.ReadAllText(csproj));
        Assert.DoesNotContain("Gears.Runtime", File.ReadAllText(csproj));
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
        File.WriteAllText(csproj, """<Project><ItemGroup><PackageReference Include="Gears.Integrations.S3" /></ItemGroup></Project>""");
        // The package versions name both, as a props file the Worker's addition topped up would.
        var props = Path.Combine(root, "Directory.Packages.props");
        File.WriteAllText(props, """
            <Project>
              <ItemGroup>
                <PackageVersion Include="Gears.Integrations.S3" Version="1.0.0" />
                <PackageVersion Include="Gears.Connectors.S3" Version="1.0.0" />
              </ItemGroup>
            </Project>
            """);

        Assert.Contains("Moved the Worker onto the renamed Gears packages.", workspace.UpdatePackages(project));
        Assert.Contains("\"Gears.Connectors.S3\"", File.ReadAllText(csproj));
        Assert.DoesNotContain("Integrations", File.ReadAllText(csproj));
        var versions = File.ReadAllText(props);
        Assert.DoesNotContain("Gears.Integrations.S3", versions);
        Assert.Single(System.Text.RegularExpressions.Regex.Matches(versions, "\"Gears.Connectors.S3\""));
        Assert.Null(workspace.UpdatePackages(project));
    }

    [Fact]
    public async Task UpdatePackages_gives_a_project_from_before_smb_the_shipped_connectors_at_the_engines_version()
    {
        using var host = new GearsHost(Edition.Enterprise);
        var admin = await host.ActivateAsync();
        var project = host.Projects.Create(admin, "Online Shop", null, DataSourceProvider.Sqlite);
        var workspace = host.Services.GetRequiredService<ProjectWorkspace>();
        var root = workspace.Root(project);
        var worker = Path.Combine(root, "src", $"{project.RootNamespace}.Worker");
        Directory.CreateDirectory(worker);
        var props = Path.Combine(root, "Directory.Packages.props");
        File.WriteAllText(props, """
            <Project>
              <ItemGroup>
                <PackageVersion Include="Gears.Core" Version="1.0.0" />
                <PackageVersion Include="Gears.Connectors.S3" Version="1.0.0" />
                <PackageVersion Include="Microsoft.Extensions.Hosting" Version="10.0.15" />
              </ItemGroup>
            </Project>
            """);
        var csproj = Path.Combine(worker, $"{project.RootNamespace}.Worker.csproj");
        File.WriteAllText(csproj, """
            <Project>
              <ItemGroup>
                <PackageReference Include="Gears.Core" />
                <PackageReference Include="Gears.Connectors.S3" />
                <PackageReference Include="Microsoft.Extensions.Hosting" />
              </ItemGroup>
            </Project>
            """);

        Assert.Contains("Added the packages of the connectors shipped with Gears.", workspace.UpdatePackages(project));
        Assert.True(WorkerProject.AddShippedConnectors(root, project.RootNamespace));

        var version = workspace.CoreVersion();
        var versions = File.ReadAllText(props);
        Assert.Contains($"<PackageVersion Include=\"Gears.Connectors.S3\" Version=\"{version}\" />", versions);
        Assert.Contains($"<PackageVersion Include=\"Gears.Connectors.Smb\" Version=\"{version}\" />", versions);
        Assert.Contains($"<PackageVersion Include=\"Gears.Connectors.Sftp\" Version=\"{version}\" />", versions);
        Assert.Contains($"<PackageVersion Include=\"Gears.Connectors.WebDav\" Version=\"{version}\" />", versions);
        Assert.Contains($"<PackageVersion Include=\"Gears.Connectors.OpenSearch\" Version=\"{version}\" />", versions);
        Assert.Contains($"<PackageVersion Include=\"Gears.Connectors.Elasticsearch\" Version=\"{version}\" />", versions);
        Assert.Contains("""
                <PackageReference Include="Gears.Connectors.S3" />
                <PackageReference Include="Gears.Connectors.Smb" />
                <PackageReference Include="Gears.Connectors.Sftp" />
                <PackageReference Include="Gears.Connectors.WebDav" />
                <PackageReference Include="Gears.Connectors.OpenSearch" />
                <PackageReference Include="Gears.Connectors.Elasticsearch" />
                <PackageReference Include="Microsoft.Extensions.Hosting" />
            """, File.ReadAllText(csproj));
        Assert.Null(workspace.UpdatePackages(project));
        Assert.False(WorkerProject.AddShippedConnectors(root, project.RootNamespace));
    }
}
