using System.Text.Json.Nodes;
using Ternary.Gears.Pages;

namespace Ternary.Gears.Core.Tests;

/// <summary>
/// A module's data inputs (Page-Data-Plan Phase 5): a Record or Model item the page placing it gives
/// it, one of the page's items of the same kind and model (the Module component's <c>dataInputs</c>).
/// </summary>
public class ModuleDataInputsTests
{
    private static DataItem Input(string name = "record", string kind = DataItemKinds.Record, string model = "Customer")
        => new() { Id = $"in-{name}", Name = name, Kind = kind, Model = model, Input = true };

    private static ModuleDocument Module(params DataItem[] data) => new()
    {
        Name = "Customer card", Data = [.. data],
        Components = [new() { Id = "f", Type = ComponentCatalog.Form, Name = "customerForm", Layout = new() { W = 12, H = 20 }, Props = { ["data"] = new JsonObject { ["item"] = "record" }, ["mode"] = "edit" } }]
    };

    private static List<string> Issues(ModuleDocument module) => [.. ModuleRules.Validate(module).Select(i => $"{i.Path}: {i.Message}")];

    private static PageDocument Placing(JsonObject? dataInputs, params DataItem[] items) => new()
    {
        Name = "Customer", Params = [new() { Name = "id", Type = "text" }], Data = [.. items],
        Components = [new() { Id = "m", Type = ComponentCatalog.Module, Name = "card", Layout = new() { W = 12, H = 20 },
            Props = { ["module"] = "Customer card", ["dataInputs"] = dataInputs } }]
    };

    private static DataItem Customer(string name = "customer", string model = "Customer", string kind = DataItemKinds.Record)
        => new() { Id = $"d-{name}", Name = name, Kind = kind, Model = model, RecordId = kind == DataItemKinds.Record ? "{{ page.params.id }}" : null };

    [Fact]
    public void A_module_takes_a_record_or_a_models_rows_from_the_page()
    {
        // A Record input needs no Record id; a form reads it; a child item can follow it.
        var tasks = new DataItem { Id = "t", Name = "recordTasks", Kind = DataItemKinds.Model, Model = "Task", Parent = "in-record", Relation = "Task.Customer" };
        Assert.Empty(Issues(Module(Input(), tasks)));
        Assert.Empty(Issues(Module(Input(), Input("orders", DataItemKinds.Model, "Order"))));

        // What an input isn't: a saved query, without a model, a child, with its own Record id, includes, refresh or events.
        Assert.Contains(Issues(Module(Input(), new DataItem { Id = "q", Name = "mine", Kind = DataItemKinds.Query, Query = "q1", Input = true })),
            i => i.Contains("A data input is a Record or Model item"));
        Assert.Contains(Issues(Module(Input(model: ""))), i => i.Contains("Say which model the page gives it"));
        var withId = Input();
        withId.RecordId = "{{ page.params.id }}";
        Assert.Contains(Issues(Module(withId)), i => i.Contains("has no Record id or Found by"));
        var refreshing = Input();
        refreshing.RefreshSeconds = 30;
        Assert.Contains(Issues(Module(refreshing)), i => i.Contains("reads as the page's item"));
    }

    [Fact]
    public void A_page_item_is_never_an_input()
    {
        var page = Placing(null, Customer());
        page.Data[0].Input = true;
        Assert.Contains(PageRules.Validate(page), i => i.Message.Contains("Only a module's data items are inputs"));
    }

    [Fact]
    public void Each_data_input_is_given_a_page_item_of_its_kind_and_model()
    {
        var modules = new[] { Module(Input()) };
        List<string> Check(PageDocument page) => [.. PageRules.CheckModules(page, modules).Select(i => $"{i.Path}: {i.Message}")];

        Assert.Empty(Check(Placing(new JsonObject { ["record"] = "customer" }, Customer())));
        // None given: it reads nothing, which isn't wrong.
        Assert.Empty(Check(Placing(null, Customer())));
        Assert.Contains(Check(Placing(new JsonObject { ["record"] = "gone" }, Customer())), i => i == "card.dataInputs: Its data input record reads gone, but the page has no data item gone.");
        Assert.Contains(Check(Placing(new JsonObject { ["record"] = "customers" }, Customer("customers", kind: DataItemKinds.Model))),
            i => i == "card.dataInputs: Its data input record is a Record of Customer: customers is Customer rows.");
        Assert.Contains(Check(Placing(new JsonObject { ["record"] = "order" }, Customer("order", "Order"))),
            i => i.EndsWith("record is a Record of Customer: order is a Record of Order."));
        Assert.Contains(Check(Placing(new JsonObject { ["nope"] = "customer" }, Customer())), i => i == "card.dataInputs: Customer card has no data input nope.");
    }
}
