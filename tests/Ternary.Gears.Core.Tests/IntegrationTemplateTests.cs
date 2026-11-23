using System.Diagnostics;
using Ternary.Gears.Workspaces;

namespace Ternary.Gears.Core.Tests;

/// <summary>
/// The <c>gears-node</c> template as an integration (<c>gears nodes new --integration</c>): its
/// <c>Integration/</c> folder is there only for an integration, and the project it makes builds
/// against the package feed (build/pack-local.ps1, or GEARS_PACKAGE_FEED).
/// </summary>
[Trait("Category", "Integration")]
public class IntegrationTemplateTests
{
    private static readonly string Templates = Path.Combine(GearsHost.GearsRoot, "src", "Ternary.Gears.Templates", "content");

    [Fact]
    public async Task An_integration_project_has_its_parts_and_builds()
    {
        var feed = GearsHost.PackageFeed;
        var core = Directory.Exists(feed) ? Directory.GetFiles(feed, "Ternary.Gears.Core.*.nupkg").Order().LastOrDefault() : null;
        Assert.SkipWhen(core is null, $"No Ternary.Gears.Core package in {feed}: run build/pack-local.ps1 (or set GEARS_PACKAGE_FEED).");
        var version = Path.GetFileNameWithoutExtension(core!)["Ternary.Gears.Core.".Length..];
        var plain = Directory.CreateTempSubdirectory("gears-node-").FullName;
        var integration = Directory.CreateTempSubdirectory("gears-integration-").FullName;
        try
        {
            var parameters = new Dictionary<string, string> { ["ternaryDataVersion"] = version, ["packageFeed"] = feed };
            var nodes = TemplateEngine.Instantiate(Path.Combine(Templates, "gears-node"), plain, "Acme.Nodes", parameters,
                path => !path.StartsWith(ProjectWorkspace.IntegrationFolder, StringComparison.Ordinal));
            var files = TemplateEngine.Instantiate(Path.Combine(Templates, "gears-node"), integration, "Acme.Dropbox", parameters);

            Assert.DoesNotContain(nodes, f => f.Replace('\\', '/').StartsWith(ProjectWorkspace.IntegrationFolder, StringComparison.Ordinal));
            var paths = files.Select(f => f.Replace('\\', '/')).ToList();
            Assert.Contains("Integration/GearsIntegration.cs", paths);
            Assert.Contains("Integration/Authentication/ServiceCredentials.cs", paths);
            Assert.Contains("Integration/Functions/ServiceClient.cs", paths);
            Assert.Contains("Integration/Nodes/GetResourceNode.cs", paths);
            Assert.Contains("[assembly: GearsIntegration(\"Acme.Dropbox\"", File.ReadAllText(Path.Combine(integration, "Integration", "GearsIntegration.cs")));
            Assert.Contains("namespace Acme.Dropbox.Integration.Nodes;", File.ReadAllText(Path.Combine(integration, "Integration", "Nodes", "GetResourceNode.cs")));

            var csproj = Directory.GetFiles(integration, "*.csproj").Single();
            var build = Process.Start(new ProcessStartInfo("dotnet", $"build \"{csproj}\" -nologo -v q")
            {
                RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false
            })!;
            var output = await build.StandardOutput.ReadToEndAsync(TestContext.Current.CancellationToken);
            await build.WaitForExitAsync(TestContext.Current.CancellationToken);
            Assert.True(build.ExitCode == 0, output);
        }
        finally
        {
            Directory.Delete(plain, recursive: true);
            Directory.Delete(integration, recursive: true);
        }
    }
}
