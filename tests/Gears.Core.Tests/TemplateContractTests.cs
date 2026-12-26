using System.IO.Compression;
using Microsoft.Extensions.Options;
using Gears.Workspaces;

namespace Gears.Core.Tests;

/// <summary>
/// Project-Build-Plan step 4b, the feed-age check: a Gears.Core package carries the
/// template contract it meets, read without loading it, and Gears refuses to write its files into a
/// project against a feed whose Core is older (or carries none), saying to pack again.
/// </summary>
public class TemplateContractTests
{
    private static string CoreAssembly => typeof(TemplateContract).Assembly.Location;

    // A package with this assembly as its Gears.Core.dll.
    private static void Package(string file, string assembly)
    {
        using var zip = ZipFile.Open(file, ZipArchiveMode.Create);
        zip.CreateEntryFromFile(assembly, "lib/net10.0/Gears.Core.dll");
    }

    [Fact]
    public void Core_carries_the_current_contract_and_other_assemblies_none()
    {
        using (var core = File.OpenRead(CoreAssembly))
            Assert.Equal(TemplateContract.Current, TemplateContract.OfAssembly(core));
        using (var data = File.OpenRead(typeof(Gears.Data.DataSourceProvider).Assembly.Location))
            Assert.Null(TemplateContract.OfAssembly(data));
    }

    [Fact]
    public void A_feed_whose_core_is_older_is_refused_and_a_current_one_passes()
    {
        var feed = Directory.CreateTempSubdirectory("gears-feed-").FullName;
        try
        {
            // The version this Gears was built with (Directory.Packages.props), not the feed's newest.
            var version = ProjectWorkspace.BuiltGearsDataVersion;
            Assert.False(string.IsNullOrEmpty(version));
            var workspace = new ProjectWorkspace(Options.Create(new WorkspaceOptions { PackageFeed = feed }));
            File.WriteAllBytes(Path.Combine(feed, "Gears.Data.Core.0.0.1.nupkg"), []);

            // No Gears.Data at that version.
            var noData = Assert.Throws<GearsException>(workspace.CheckFeed);
            Assert.Contains($"no Gears.Data.Core {version}", noData.Message);

            // As NuGet downloads it: in lower case.
            File.WriteAllBytes(Path.Combine(feed, $"gears.data.core.{version}.nupkg"), []);

            // No Core at Gears.Data's version.
            var missing = Assert.Throws<GearsException>(workspace.CheckFeed);
            Assert.Contains("no Gears.Core at that version", missing.Message);

            // One packed before contracts (an assembly without one, here Gears.Data's).
            var core = Path.Combine(feed, $"Gears.Core.{version}.nupkg");
            Package(core, typeof(Gears.Data.DataSourceProvider).Assembly.Location);
            var old = Assert.Throws<GearsException>(workspace.CheckFeed);
            Assert.Contains($"contract {TemplateContract.Current}, and the package has 0", old.Message);
            Assert.Contains("build/pack-local.ps1", old.Message);

            // Packed again: it passes.
            File.Delete(core);
            Package(core, CoreAssembly);
            Assert.Equal(TemplateContract.Current, TemplateContract.Of(core));
            workspace.CheckFeed();
        }
        finally
        {
            Directory.Delete(feed, recursive: true);
        }
    }
}
