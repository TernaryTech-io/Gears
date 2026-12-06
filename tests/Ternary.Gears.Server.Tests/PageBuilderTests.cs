using System.Net.Http.Json;
using System.Text.Json;
using Ternary.Gears.Licensing;
using static Ternary.Gears.Server.Tests.GearsApp;

namespace Ternary.Gears.Server.Tests;

/// <summary>
/// The Page Builder's storage: the component types; a Builder adds, changes, renames and deletes a
/// page, checked against them; Viewers read but can't save; the menu takes the pages and follows renames and deletes; the runtime has them, and Testing gets
/// them when promoted. Real builds; needs the local package feed.
/// </summary>
[Trait("Category", "Integration")]
public class PageBuilderTests
{
    [Fact]
    public async Task Pages_are_checked_saved_renamed_in_the_menu_and_promoted()
    {
        Assert.SkipUnless(Directory.Exists(Path.Combine(GearsRoot, "artifacts", "packages")), "Run build/pack-local.ps1 first.");
        using var app = new GearsApp(Edition.Enterprise);
        var owner = await app.ActivateAsync();
        var id = (await Ok<JsonElement>(await owner.PostAsJsonAsync("/api/projects", new { name = "Paged", provider = "SqlLite" }, Json))).GetProperty("id").GetString()!;
        await AddEnvironmentsAsync(owner, id, "Testing");
        var pages = $"/api/projects/{id}/pages";

        // The component types, for anyone signed in.
        var catalog = await Ok<JsonElement>(await owner.GetAsync("/api/page-builder/components"));
        Assert.Equal(12, catalog.GetProperty("columns").GetInt32());
        var types = catalog.GetProperty("types").EnumerateArray().ToDictionary(t => t.GetProperty("type").GetString()!);
        Assert.Equal(["page", "sidePanel", "modalPanel", "toast", "splitPanel", "columns", "container", "module", "listView", "gridView", "form", "collapsibleContainer", "steppedContainer", "tabbedContainer", "hero", "fileInput", "recordFiles",
            "textInput", "textArea", "codeEditor", "richTextEditor", "select", "multiSelect", "checkbox", "checkboxGroup", "checkboxTree", "listBox", "radioGroup",
            "segmentedControl", "switch", "switchGroup", "dateInput", "dateRange", "timeInput", "dateTimeInput", "datePicker", "numberInput", "slider", "rating", "tags", "text", "textBlock", "table", "advancedTable", "editableTable", "barChart", "stackedBarChart", "lineChart", "mixedChart", "pieChart", "scatterChart", "bubbleChart",
            "sparkline", "funnelChart", "heatMap", "treemapChart", "sunburstChart", "sankeyChart", "waterfallChart", "customChart",
            "statCard", "trendCard", "imageGrid", "pdfViewer", "image", "circularImage", "icon", "html", "iframe", "divider", "button", "buttonGroup", "splitButton", "link"], types.Keys);
        Assert.Equal(["emailInput", "currencyInput", "percentInput", "phoneInput", "rangeSlider", "urlInput"], catalog.GetProperty("presets").EnumerateArray().Select(p => p.GetProperty("id").GetString()));
        Assert.Equal("display", types["container"].GetProperty("slots")[0].GetProperty("layoutProperty").GetString());
        Assert.Equal("steps", types["steppedContainer"].GetProperty("slots")[0].GetProperty("listProperty").GetString());
        Assert.Equal("Frame", types["sidePanel"].GetProperty("placement").GetString());
        Assert.Equal("Stack", types["sidePanel"].GetProperty("slots")[0].GetProperty("layout").GetString());
        Assert.Equal("25%", types["sidePanel"].GetProperty("properties").EnumerateArray().Single(p => p.GetProperty("key").GetString() == "width").GetProperty("default").GetString());

        // Before the first model save there's nowhere to save a page.
        Assert.Empty((await Ok<JsonElement>(await owner.GetAsync(pages))).GetProperty("pages").EnumerateArray());
        await Problem(await owner.PutAsJsonAsync($"{pages}/Dashboard", new { page = Page("Dashboard") }, Json), 409, "conflict");

        await SaveModelAsync(owner, id, new { models = new[] { new { name = "Note", properties = new[] { new { name = "Text", type = "String", maxLength = 100 } } } } });
        var viewer = await MemberAsync(app, owner, id, "viewer@example.com", "Viewer");

        // Checked against the component types; Builders only.
        var broken = Page("Dashboard");
        broken["frames"] = new object[] { new { id = "p", type = "sidePanel", name = "panel1", props = new { width = "enormous" } } };
        await Problem(await owner.PutAsJsonAsync($"{pages}/Dashboard", new { page = broken }, Json), 400, "validation");
        await Problem(await viewer.PutAsJsonAsync($"{pages}/Dashboard", new { page = Page("Dashboard") }, Json), 403, "forbidden");

        var saved = await Ok<JsonElement>(await owner.PutAsJsonAsync($"{pages}/Dashboard", new { page = Page("Dashboard") }, Json));
        Assert.Equal("Dashboard", saved.GetProperty("pages")[0].GetProperty("name").GetString());
        Assert.Empty(saved.GetProperty("issues").EnumerateArray());
        // Adding it again is refused; saving it as itself changes it.
        await Problem(await owner.PutAsJsonAsync($"{pages}/Dashboard", new { page = Page("Dashboard") }, Json), 409, "conflict");
        var changed = Page("Dashboard", "Welcome back");
        await Ok<JsonElement>(await owner.PutAsJsonAsync($"{pages}/Dashboard", new { page = changed, originalName = "Dashboard" }, Json));
        var read = await Ok<JsonElement>(await viewer.GetAsync($"{pages}/dashboard"));
        var page = read.GetProperty("page");
        Assert.Equal("Welcome back", page.GetProperty("components")[0].GetProperty("props").GetProperty("value").GetString());
        Assert.Equal("show", page.GetProperty("components")[1].GetProperty("events")[0].GetProperty("method").GetString());
        Assert.Equal("Close", page.GetProperty("frames")[0].GetProperty("props").GetProperty("footerButtons")[0].GetProperty("label").GetString());
        var file = Directory.EnumerateFiles(app.DataPath, "Dashboard.json", SearchOption.AllDirectories).Single(f => f.Replace('\\', '/').Contains(".gears/pages/"));
        Assert.DoesNotContain("\"slots\": {}", await File.ReadAllTextAsync(file));

        // The menu takes the page, and follows a rename and a delete.
        await Ok<JsonElement>(await owner.PutAsJsonAsync($"{pages}/Notes", new { page = Page("Notes") }, Json));
        var builder = $"/api/projects/{id}/app-builder";
        await Ok<JsonElement>(await owner.PutAsJsonAsync($"{builder}/navigation",
            new { menu = new[] { new { name = "Dashboard", children = new[] { new { name = "Notes", children = Array.Empty<object>() } } } }, hidden = Array.Empty<string>(), access = new { } }, Json));
        await Ok<JsonElement>(await owner.PutAsJsonAsync($"{pages}/Dashboard", new { page = Page("Home", "Welcome back"), originalName = "Dashboard" }, Json));
        var menu = (await Ok<JsonElement>(await owner.GetAsync(builder))).GetProperty("navigation").GetProperty("menu");
        Assert.Equal("Home", menu[0].GetProperty("name").GetString());
        Assert.Equal(System.Net.HttpStatusCode.NotFound, (await owner.GetAsync($"{pages}/Dashboard")).StatusCode);

        // The runtime has the pages; Testing gets them when promoted.
        var runtime = await Ok<JsonElement>(await viewer.GetAsync($"/api/projects/{id}/environments/development/runtime"));
        Assert.Equal("Home", runtime.GetProperty("pages")[0].GetProperty("name").GetString());
        Assert.Empty((await Ok<JsonElement>(await viewer.GetAsync($"{pages}?environment=testing"))).GetProperty("pages").EnumerateArray());
        var commit = (await Ok<JsonElement>(await owner.GetAsync(builder))).GetProperty("commit").GetString();
        await RunSucceedsAsync(owner, id, await Ok<JsonElement>(await owner.PostAsync($"/api/projects/{id}/environments/testing/promotion/preview", null)));
        await RunSucceedsAsync(owner, id, await Ok<JsonElement>(await owner.PostAsJsonAsync($"/api/projects/{id}/environments/testing/promotion", new { commit, confirmed = true }, Json)));
        var testing = await Ok<JsonElement>(await viewer.GetAsync($"{pages}?environment=testing"));
        Assert.Equal("Home", testing.GetProperty("pages")[0].GetProperty("name").GetString());
        var testingRuntime = await Ok<JsonElement>(await viewer.GetAsync($"/api/projects/{id}/environments/testing/runtime"));
        Assert.Equal("Home", testingRuntime.GetProperty("pages")[0].GetProperty("name").GetString());

        // Deleted, and out of the menu; Notes moves up.
        await Ok<JsonElement>(await owner.DeleteAsync($"{pages}/Home"));
        menu = (await Ok<JsonElement>(await owner.GetAsync(builder))).GetProperty("navigation").GetProperty("menu");
        Assert.Equal("Notes", menu[0].GetProperty("name").GetString());
        Assert.Equal("Notes", Assert.Single((await Ok<JsonElement>(await owner.GetAsync(pages))).GetProperty("pages").EnumerateArray()).GetProperty("name").GetString());
    }

    /// <summary>A heading, a button that shows a side panel, and the side panel with text in it.</summary>
    private static Dictionary<string, object> Page(string name, string heading = "Hello") => new()
    {
        ["name"] = name,
        ["props"] = new { title = name, maxWidth = "1200px" },
        ["components"] = new object[]
        {
            new { id = "heading", type = "text", name = "heading", layout = new { x = 0, y = 0, w = 12, h = 5 }, props = new { value = heading } },
            new
            {
                id = "open", type = "button", name = "openPanel", layout = new { x = 0, y = 5, w = 3, h = 5 }, props = new { label = "More" },
                events = new[] { new { id = "h1", @event = "click", action = "controlComponent", target = "panel1", method = "show" } }
            }
        },
        ["frames"] = new object[]
        {
            new
            {
                id = "panel", type = "sidePanel", name = "panel1",
                props = new { title = "More", footerButtons = new[] { new { id = "close", label = "Close", variant = "outline", color = "secondary" } } },
                slots = new { body = new[] { new { id = "inside", type = "text", name = "inside", props = new { value = "Inside" } } } }
            }
        }
    };
}
