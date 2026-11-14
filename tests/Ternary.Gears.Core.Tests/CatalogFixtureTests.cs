using System.Text.Json;
using System.Text.Json.Serialization;
using Ternary.Gears.Pages;

namespace Ternary.Gears.Core.Tests;

/// <summary>
/// The Studio's kitchen-sink page (web/studio/src/kitchen-sink) draws every component type from a
/// copy of the catalog, so its density tests run without a server. The copy must be the catalog
/// as the server sends it; set GEARS_UPDATE_FIXTURES=1 to write it again after changing the catalog.
/// </summary>
public class CatalogFixtureTests
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() }
    };

    [Fact]
    public void The_kitchen_sinks_catalog_is_the_servers()
    {
        var path = Path.Combine(GearsHost.GearsRoot, "web", "studio", "src", "kitchen-sink", "catalog.json");
        var catalog = JsonSerializer.Serialize(ComponentCatalog.Dto, Json).ReplaceLineEndings("\n") + "\n";
        if (Environment.GetEnvironmentVariable("GEARS_UPDATE_FIXTURES") == "1")
        {
            File.WriteAllText(path, catalog);
            return;
        }
        Assert.True(File.Exists(path), $"{path} is missing: run this test with GEARS_UPDATE_FIXTURES=1.");
        Assert.True(File.ReadAllText(path).ReplaceLineEndings("\n") == catalog,
            "The kitchen sink's catalog.json is out of date: run this test with GEARS_UPDATE_FIXTURES=1.");
    }
}
