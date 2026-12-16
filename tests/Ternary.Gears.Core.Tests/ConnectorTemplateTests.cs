using System.Diagnostics;
using Ternary.Gears.Workspaces;

namespace Ternary.Gears.Core.Tests;

/// <summary>
/// The <c>gears-connector</c> template (<c>gears connectors new</c>, <c>gears nodes new</c>): each
/// set of options gives its parts and only those, and the project it makes builds and passes its
/// own tests against the package feed (build/pack-local.ps1, or GEARS_PACKAGE_FEED).
/// </summary>
[Trait("Category", "Integration")]
public class ConnectorTemplateTests
{
    private static readonly string Templates = Path.Combine(GearsHost.GearsRoot, "src", "Ternary.Gears.Templates", "content");

    /// <summary>The cases: between them, every option and every way of signing in.</summary>
    public static TheoryData<string, string, bool, bool, bool, bool, bool, string[], string[]> Cases => new()
    {
        // Node types only: no connector, the Greeting example, and its test.
        { "Acme.Nodes", "none", false, false, true, true, false,
            ["Acme.Nodes.csproj", "Nodes/GreetingNode.cs", "Acme.Nodes.Tests/ConnectorTests.cs"],
            ["Connector.cs", "Authentication/", "Functions/", "Storage/", "Options/", "Nodes/GetResourceNode.cs"] },
        // An API key, a storage (with its folder picker) and a node.
        { "Acme.Files", "apikey", true, false, true, true, false,
            ["Connector.cs", "Authentication/ServiceCredentials.cs", "Functions/ServiceClient.cs", "Storage/ServiceStorage.cs",
                "Storage/ServiceStorageProvider.cs", "Options/FolderOptions.cs", "Nodes/GetResourceNode.cs", "Acme.Files.Tests/ConnectorTests.cs"],
            ["Nodes/GreetingNode.cs", "Database/"] },
        // A user name and password, and a picker without a storage or nodes.
        { "Acme.Basic", "basic", false, true, false, true, false,
            ["Connector.cs", "Authentication/ServiceCredentials.cs", "Options/FolderOptions.cs", "Acme.Basic.Tests/ConnectorTests.cs"],
            ["Storage/", "Nodes/"] },
        // A token and a node.
        { "Acme.Token", "bearer", false, false, true, true, false,
            ["Connector.cs", "Nodes/GetResourceNode.cs", "Acme.Token.Tests/ConnectorTests.cs"],
            ["Storage/", "Options/"] },
        // Its own fields, everything but tests.
        { "Acme.Dropbox", "custom", true, true, true, false, false,
            ["Connector.cs", "Storage/ServiceStorage.cs", "Options/FolderOptions.cs", "Nodes/GetResourceNode.cs"],
            ["Acme.Dropbox.Tests/"] },
        // OAuth 2 as a client, with a storage, a database kind and a node.
        { "Acme.Client", "oauth2-client", true, false, true, true, true,
            ["Connector.cs", "Authentication/ServiceCredentials.cs", "Storage/ServiceStorage.cs", "Options/FolderOptions.cs", "Nodes/GetResourceNode.cs",
                "Database/ServiceDatabase.cs", "Acme.Client.Tests/ConnectorTests.cs"],
            ["Nodes/GreetingNode.cs"] },
        // OAuth 2 with a person's sign-in, and a node.
        { "Acme.Drive", "oauth2-code", false, false, true, true, false,
            ["Connector.cs", "Authentication/ServiceCredentials.cs", "Nodes/GetResourceNode.cs", "Acme.Drive.Tests/ConnectorTests.cs"],
            ["Storage/", "Options/"] }
    };

    [Theory]
    [MemberData(nameof(Cases))]
    public async Task A_connector_has_the_parts_asked_for_builds_and_passes_its_tests(string name, string auth, bool storage, bool options, bool nodes, bool tests,
        bool database, string[] has, string[] hasNot)
    {
        var feed = GearsHost.PackageFeed;
        var core = Directory.Exists(feed) ? Directory.GetFiles(feed, "Ternary.Gears.Core.*.nupkg").Order().LastOrDefault() : null;
        Assert.SkipWhen(core is null, $"No Ternary.Gears.Core package in {feed}: run build/pack-local.ps1 (or set GEARS_PACKAGE_FEED).");
        var version = Path.GetFileNameWithoutExtension(core!)["Ternary.Gears.Core.".Length..];
        var folder = Directory.CreateTempSubdirectory("gears-connector-").FullName;
        try
        {
            var parameters = new ConnectorTemplateOptions(auth, storage, options, nodes, tests, database).Parameters(name);
            parameters["ternaryDataVersion"] = version;
            parameters["packageFeed"] = feed;
            var files = TemplateEngine.Instantiate(Path.Combine(Templates, ProjectWorkspace.ConnectorTemplate), folder, name, parameters)
                .Select(f => f.Replace('\\', '/')).ToList();

            foreach (var path in has)
                Assert.Contains(files, f => f == path);
            foreach (var path in hasNot)
                Assert.DoesNotContain(files, f => f.StartsWith(path, StringComparison.Ordinal));
            // No template markers or tokens are left behind.
            foreach (var file in files)
            {
                var text = File.ReadAllText(Path.Combine(folder, file));
                Assert.False(text.Contains("#if (") || text.Contains("#endif") && !text.Contains("#if DEBUG"), $"{file} kept a template condition.");
                Assert.DoesNotContain("MyConnector", text);
                Assert.DoesNotContain("my-connector", text);
                Assert.DoesNotContain("GEARS_", text);
            }
            if (has.Contains("Connector.cs"))
                Assert.Contains($"[assembly: GearsConnector(\"{name}\", Key = \"{GearsConnectorAttributeKey(name)}\"", File.ReadAllText(Path.Combine(folder, "Connector.cs")));

            // The connector builds; its tests (when it has them) build it too, and pass.
            var target = tests ? Path.Combine(folder, $"{name}.Tests") : Path.Combine(folder, $"{name}.csproj");
            var (exit, output) = await DotnetAsync(tests ? "test" : "build", target);
            Assert.True(exit == 0, output);
            if (tests)
                Assert.Matches(@"Passed!\s+-\s+Failed:\s+0", output);
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    private static string GearsConnectorAttributeKey(string name) => Ternary.Gears.Connectors.GearsConnectorAttribute.KeyOf(name);

    private static async Task<(int Exit, string Output)> DotnetAsync(string command, string target)
    {
        var process = Process.Start(new ProcessStartInfo("dotnet", $"{command} \"{target}\" -nologo -v q")
        {
            RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false
        })!;
        var output = process.StandardOutput.ReadToEndAsync(TestContext.Current.CancellationToken);
        var error = process.StandardError.ReadToEndAsync(TestContext.Current.CancellationToken);
        await process.WaitForExitAsync(TestContext.Current.CancellationToken);
        return (process.ExitCode, await output + await error);
    }
}
