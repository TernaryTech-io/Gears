using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Ternary.Data;
using Ternary.Gears.Connectors;
using Ternary.Gears.Workspaces;

namespace Ternary.Gears.Core.Tests;

/// <summary>
/// Installed connectors (Connectors C5), without builds: which assembly of a package is a
/// connector (read from its metadata), Gears' own connector packages a project can keep, which of
/// a checkout's kept packages are installed ones (by the file's hash), the app's references to a
/// kept connector, and the Core version a package needs.
/// </summary>
public class InstalledConnectorTests
{
    private const string CoreDependency = """<dependency id="Ternary.Gears.Core" version="[10.0.5, )" exclude="Build,Analyzers" />""";

    /// <summary>A package with these files in <c>lib/net10.0</c>.</summary>
    private static byte[] Nupkg(string id, string version, params (string Name, byte[] Bytes)[] assemblies)
    {
        using var stream = new MemoryStream();
        using (var zip = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true))
        {
            using (var writer = new StreamWriter(zip.CreateEntry($"{id}.nuspec").Open(), Encoding.UTF8))
                writer.Write($"""
                    <?xml version="1.0" encoding="utf-8"?>
                    <package xmlns="http://schemas.microsoft.com/packaging/2013/05/nuspec.xsd">
                      <metadata><id>{id}</id><version>{version}</version><authors>Acme</authors>
                        <dependencies><group targetFramework="net10.0">{CoreDependency}</group></dependencies></metadata>
                    </package>
                    """);
            foreach (var (name, bytes) in assemblies)
                using (var entry = zip.CreateEntry($"lib/net10.0/{name}").Open())
                    entry.Write(bytes);
        }
        return stream.ToArray();
    }

    // This test assembly is a connector ([assembly: GearsConnector("Sample Service")], ConnectorSdkTests); xunit's isn't.
    private static byte[] ConnectorAssembly => File.ReadAllBytes(typeof(InstalledConnectorTests).Assembly.Location);
    private static byte[] PlainAssembly => File.ReadAllBytes(typeof(Assert).Assembly.Location);

    [Fact]
    public void A_packages_connector_is_the_assembly_with_GearsConnector_read_without_loading_it()
    {
        var connector = NodePackageFile.Read(Nupkg("Acme.Shelf", "1.0.0", ("Acme.Helpers.dll", PlainAssembly), ("Acme.Shelf.dll", ConnectorAssembly)), "Shop");
        Assert.Equal("Acme.Shelf", connector.Connector);
        Assert.Equal("[10.0.5, )", connector.CoreVersion);

        // Node types only, or an assembly that isn't .NET at all: no connector.
        Assert.Null(NodePackageFile.Read(Nupkg("Acme.Nodes", "1.0.0", ("Acme.Nodes.dll", PlainAssembly)), "Shop").Connector);
        Assert.Null(NodePackageFile.Read(Nupkg("Acme.Text", "1.0.0", ("Acme.Text.dll", "not an assembly"u8.ToArray())), "Shop").Connector);
    }

    [Fact]
    public void Gears_own_connectors_from_a_feed_can_be_kept_but_not_the_shipped_one_or_its_engine()
    {
        var drive = NodePackageFile.Read(Nupkg("Ternary.Gears.Connectors.GoogleDrive", "1.0.0", ("Ternary.Gears.Connectors.GoogleDrive.dll", ConnectorAssembly)), "Shop");
        Assert.Equal("Ternary.Gears.Connectors.GoogleDrive", drive.Connector);
        foreach (var id in new[] { "Ternary.Gears.Connectors.S3", "Ternary.Gears.Extras", "Ternary.Data.Shelf" })
        {
            var refused = Assert.Throws<GearsException>(() => NodePackageFile.Read(Nupkg(id, "1.0.0", ($"{id}.dll", ConnectorAssembly)), "Shop"));
            Assert.Contains("is a name Gears uses", refused.Message);
        }
    }

    [Fact]
    public void A_checkout_uses_an_installed_connector_when_it_keeps_the_same_file()
    {
        var folder = Directory.CreateTempSubdirectory("gears-installed-").FullName;
        try
        {
            var installedBytes = Nupkg("Acme.Shelf", "1.0.0", ("Acme.Shelf.dll", ConnectorAssembly));
            var other = Nupkg("Acme.Shelf", "1.0.0", ("Acme.Shelf.dll", ConnectorAssembly), ("Acme.Extra.dll", PlainAssembly));
            var connectors = Path.Combine(folder, "connectors");
            Directory.CreateDirectory(connectors);
            var record = new InstalledConnector("Acme.Shelf", "1.0.0", "local", "Acme", null, Convert.ToHexString(SHA256.HashData(installedBytes)),
                "Acme.Shelf", "acme-shelf", "Shelf", DateTime.UtcNow, "admin");
            File.WriteAllText(Path.Combine(connectors, "installed.json"),
                JsonSerializer.Serialize(new InstalledConnectorsFile { Connectors = [record] }, new JsonSerializerOptions(JsonSerializerDefaults.Web)));
            var installed = new InstalledConnectors(Options.Create(new WorkspaceOptions { ConnectorsPath = connectors }), null!, null!,
                NullLogger<InstalledConnectors>.Instance);
            var server = new ServerConnectors(installed, null!, NullLogger<ServerConnectors>.Instance);
            Assert.Equal(["Acme.Shelf"], installed.List().Select(c => c.Id));

            // The same file: the server runs it. The same id and version from another file: the project's own.
            var kept = Path.Combine(folder, "same", ".gears", "nodes");
            Directory.CreateDirectory(kept);
            File.WriteAllBytes(Path.Combine(kept, "Acme.Shelf.nupkg"), installedBytes);
            Assert.Equal(record, Assert.Single(server.InUse(Path.Combine(folder, "same"))));
            Assert.Equal(("Acme.Shelf", "1.0.0"), NodePackageFile.Identify(Path.Combine(kept, "Acme.Shelf.nupkg")));

            var changed = Path.Combine(folder, "changed", ".gears", "nodes");
            Directory.CreateDirectory(changed);
            File.WriteAllBytes(Path.Combine(changed, "Acme.Shelf.nupkg"), other);
            Assert.Empty(server.InUse(Path.Combine(folder, "changed")));
            Assert.Empty(server.InUse(Path.Combine(folder, "none")));
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    [Fact]
    public void The_app_references_a_kept_package_that_is_a_connector_and_names_its_assembly()
    {
        var root = Directory.CreateTempSubdirectory("gears-api-").FullName;
        try
        {
            Directory.CreateDirectory(Path.Combine(root, "src", "Shop.Api"));
            var kept = Path.Combine(root, ".gears", "nodes");
            Directory.CreateDirectory(kept);
            File.WriteAllBytes(Path.Combine(kept, "Acme.Shelf.nupkg"), Nupkg("Acme.Shelf", "1.2.0", ("Acme.Shelf.dll", ConnectorAssembly)));
            File.WriteAllBytes(Path.Combine(kept, "Acme.Nodes.nupkg"), Nupkg("Acme.Nodes", "2.0.0", ("Acme.Nodes.dll", PlainAssembly)));

            Assert.True(ApiProject.WriteTargets(Path.Combine(GearsHost.GearsRoot, "src", "Ternary.Gears.Templates", "content"), root, "Shop", DataSourceProvider.Sqlite));
            var targets = File.ReadAllText(Path.Combine(root, "src", "Shop.Api", ApiProject.TargetsFile));
            Assert.Contains("<PackageReference Include=\"Acme.Shelf\" VersionOverride=\"1.2.0\" />", targets);
            Assert.Contains("<_Parameter2>Acme.Shelf</_Parameter2>", targets);
            // A package of node types only stays the Worker's.
            Assert.DoesNotContain("Acme.Nodes", targets);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Theory]
    [InlineData("10.0.5", "10.0.5")]
    [InlineData("[10.0.5, )", "10.0.5")]
    [InlineData("(10.0.4,11.0.0)", "10.0.4")]
    [InlineData("10.0.6-beta.1", "10.0.6")]
    [InlineData("anything", null)]
    public void A_packages_core_range_gives_the_least_core_it_needs(string range, string? least)
        => Assert.Equal(least is null ? null : System.Version.Parse(least), InstalledConnectors.LowerBound(range));
}
