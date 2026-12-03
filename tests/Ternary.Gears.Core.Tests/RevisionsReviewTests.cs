using System.Text.Json;
using System.Text.Json.Nodes;
using Ternary.Gears.Automation;
using Ternary.Gears.Hosting;
using Ternary.Gears.Pages;
using Ternary.Gears.Views;

namespace Ternary.Gears.Core.Tests;

/// <summary>Revisions Review 1: what file triggers say they send, the inspector's pickers, and breadcrumbs.</summary>
public class RevisionsReviewTests
{
    private static IEnumerable<string> Paths(JsonNode? node, string path = "")
        => node is JsonObject o ? o.SelectMany(p => Paths(p.Value, path.Length == 0 ? p.Key : $"{path}.{p.Key}")) : [path];

    [Theory]
    [InlineData("FileArrivedTrigger", "uploaded")]
    [InlineData("FileChangedTrigger", "replaced")]
    [InlineData("FileMissingTrigger", "missing")]
    public void A_file_trigger_says_what_it_sends_in_the_shape_its_events_have(string trigger, string action)
    {
        var type = NodeHost.Standard.Find(trigger)!;
        var sends = type.Sends;

        Assert.NotNull(sends);
        var item = AutomationEvents.ItemOf(new FileEventInfo(FileEventKind.Arrived, action, "f1", "a.pdf", 10, null, "/a.pdf", null, "Pat", DateTime.UtcNow));
        Assert.Equal(Paths(item).Order(), Paths(sends).Order());
        Assert.Equal(action, sends!["file"]!["event"]!.GetValue<string>());
        // The palette carries it, Worker-built catalogs too (a copy, so changing one changes nothing else).
        var info = NodeTypeInfo.From(type, standard: true);
        Assert.True(JsonNode.DeepEquals(sends, info.Sends));
        Assert.Contains("\"sends\":", JsonSerializer.Serialize(info, new JsonSerializerOptions(JsonSerializerDefaults.Web)));
    }

    [Fact]
    public void A_node_type_that_doesnt_say_sends_nothing()
        => Assert.Null(NodeHost.Standard.Find("ManualTrigger")!.Sends);

    [Theory]
    [InlineData("fileInput")]
    [InlineData("recordFiles")]
    public void Storage_and_file_types_are_picked_and_stay_text(string component)
    {
        var properties = ComponentCatalog.Find(component)!.Properties.ToDictionary(p => p.Key);

        Assert.Equal(PropertyPickers.Storage, properties["storage"].Picker);
        Assert.Equal(PropertyPickers.FileType, properties["fileType"].Picker);
        Assert.Equal(PropertyPickers.FileTypes, properties["fileTypes"].Picker);
        Assert.All(new[] { "storage", "fileType", "fileTypes" }, k => Assert.Equal(PropertyKind.Text, properties[k].Kind));
        // Several file types are still kept as names separated by commas.
        Assert.Null(PageRules.CheckValue(properties["fileTypes"], JsonValue.Create("Contract, Invoice")));
    }

    [Fact]
    public void Breadcrumbs_are_off_until_turned_on_and_saved_in_the_menu()
    {
        var options = new JsonSerializerOptions(JsonSerializerDefaults.Web);
        Assert.False(JsonSerializer.Deserialize<AppNavigation>("""{ "menu": [] }""", options)!.Breadcrumbs);
        var on = JsonSerializer.Deserialize<AppNavigation>("""{ "menu": [], "breadcrumbs": true }""", options)!;
        Assert.True(on.Breadcrumbs);
        Assert.Empty(AppBuilderRules.Validate(on, []));
    }
}
