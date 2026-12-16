using System.Text.Json.Nodes;
using Ternary.Gears.Pages;

namespace Ternary.Gears.Core.Tests;

public class FooterRulesTests
{
    private static PageComponent Component(string type, string name, Dictionary<string, JsonNode?>? props = null) =>
        new() { Id = name, Type = type, Name = name, Props = props ?? [] };

    private static PageDocument Footer(params PageComponent[] components) => new() { Name = "anything", Components = [.. components] };

    [Fact]
    public void A_footer_holds_text_pictures_links_and_containers()
    {
        var footer = Footer(
            Component("text", "copyright", new() { ["value"] = "© Online Shop" }),
            Component("link", "privacy", new() { ["text"] = "Privacy", ["target"] = new JsonObject { ["to"] = "url", ["url"] = "https://example.com/privacy" } }),
            Component("divider", "rule"));
        footer.Props["padding"] = "none";
        Assert.Empty(FooterRules.Validate(footer));
        // It's named the footer, whatever it was sent as.
        Assert.Equal(FooterRules.Name, footer.Name);
        Assert.All(FooterRules.Types, t => Assert.NotNull(ComponentCatalog.Find(t)));
    }

    [Fact]
    public void A_footer_refuses_what_needs_data_or_handlers_and_a_pages_own_settings()
    {
        static List<string> Issues(PageDocument footer) => [.. FooterRules.Validate(footer).Select(i => i.Message)];

        Assert.Contains(Issues(Footer(Component("table", "orders"))), m => m.StartsWith("A footer can't hold a table", StringComparison.Ordinal));
        Assert.Contains(Issues(Footer(Component("textInput", "search"))), m => m.StartsWith("A footer can't hold a text input", StringComparison.Ordinal));

        var titled = Footer();
        titled.Props["title"] = "Footer";
        Assert.Contains("The footer has no title: it's a page's own.", Issues(titled));

        var withData = Footer();
        withData.Data.Add(new DataItem { Id = "d1", Name = "orders", Model = "Order" });
        Assert.Contains("The footer holds components only, not data items.", Issues(withData));

        var withVariable = Footer();
        withVariable.Variables.Add(new PageVariable { Id = "v1", Name = "count", Type = "number" });
        Assert.Contains("The footer holds components only, not variables.", Issues(withVariable));

        var withParam = Footer();
        withParam.Params.Add(new PageParam { Name = "ticket" });
        Assert.Contains("The footer has no address, so no address values.", Issues(withParam));

        var withFrame = Footer();
        withFrame.Frames.Add(Component("sidePanel", "details"));
        Assert.Contains("The footer holds components only, not side, modal or split panels.", Issues(withFrame));

        // Its containers read no data, so they filter none (Page-Data-Plan A3, Q2).
        var filtered = Component("container", "links", new() { ["filters"] = new JsonArray(new JsonObject { ["model"] = "Order", ["field"] = "Id", ["operator"] = "Equals", ["value"] = "1" }) });
        Assert.Contains("The footer reads no data, so its containers have no filters.", Issues(Footer(filtered)));

        var clicked = Component("link", "help", new() { ["text"] = "Help" });
        clicked.Events.Add(new ComponentEventHandler { Id = "h1", Event = "click", Action = ComponentCatalog.ShowNotification, Params = new() { ["message"] = "Hi" } });
        Assert.Contains(Issues(Footer(clicked)), m => m.StartsWith("The footer holds components only, not event handlers.", StringComparison.Ordinal));
    }
}
