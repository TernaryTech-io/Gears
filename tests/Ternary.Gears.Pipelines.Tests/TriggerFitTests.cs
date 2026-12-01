using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using Ternary.Gears.Pipelines.Data;
using Ternary.Gears.Pipelines.Standard;

namespace Ternary.Gears.Pipelines.Tests;

/// <summary>
/// Trigger-Models-Plan step 9: a Manual or Page action run's values must fit its model. A required
/// value missing, a value its type can't hold, text too long: each said, by name. Names match
/// ignoring case, other values are let be, and a dataset's value given as text isn't refused here.
/// Once for all rows, each row is checked and the failure says which.
/// </summary>
public sealed class TriggerFitTests
{
    private static readonly GearsModels Models = new(new ServiceCollection().BuildServiceProvider(), [typeof(ITestShop)], [typeof(TestStatement)]);

    [Fact]
    public void Values_fit_their_model_or_say_why()
    {
        var customer = Models.Get("TestCustomer");
        Assert.Empty(GearsModels.Misfits(customer, new JsonObject { ["NAME"] = "Ada", ["balance"] = 12.5, ["somethingElse"] = true }));
        Assert.Equal(["Name is required"], GearsModels.Misfits(customer, new JsonObject { ["name"] = "" }));
        Assert.Equal(["Balance can't hold \"lots\": it takes a number"], GearsModels.Misfits(customer, new JsonObject { ["name"] = "Ada", ["balance"] = "lots" }));
        Assert.Equal(["Name is 101 characters long, more than its 100"], GearsModels.Misfits(customer, new JsonObject { ["name"] = new string('a', 101) }));
        // A dataset's value, as a page or a person gives it: read against the dataset later, not refused here.
        Assert.Empty(GearsModels.Misfits(Models.Get("TestTicket"), new JsonObject { ["Title"] = "Roof", ["StatusId"] = "approved" }));
        // A relation's record, as a page's data item includes it (Related-Records-Plan step 1): let be, and not set; its key is.
        var ticket = Models.Get("TestTicket");
        var withStatus = new JsonObject
        {
            ["Title"] = "Roof", ["StatusId"] = "approved",
            ["Status"] = new JsonObject { ["Id"] = "6650f0c2a1b2c3d4e5f60718", ["Value"] = "Approved", ["Somewhere"] = 1 }
        };
        Assert.Empty(GearsModels.Misfits(ticket, withStatus));
        Assert.Equal(["Status can't hold \"open\": it takes a record"], GearsModels.Misfits(ticket, new JsonObject { ["Title"] = "Roof", ["Status"] = "open" }));
        var made = (TestTicket)Activator.CreateInstance(typeof(TestTicket))!;
        GearsModels.Set(ticket, made, new JsonObject { ["Title"] = "Roof", ["Status"] = withStatus["Status"]!.DeepClone() });
        Assert.Equal(("Roof", null), (made.Title, made.Status));
        // A shape is checked as a model is.
        Assert.Equal(["PlanNumber is required"], GearsModels.Misfits(Models.Get("TestStatement"), []));
    }

    [Fact]
    public void A_trigger_checks_its_values_or_each_row_and_lets_any_values_through_without_a_model()
    {
        Assert.Null(TriggerFit.Problem(Models, null, [], rows: false));
        Assert.Null(TriggerFit.Problem(null, "TestCustomer", [], rows: false));
        Assert.Equal("The values don't fit TestCustomer: Name is required; Balance can't hold \"lots\": it takes a number.",
            TriggerFit.Problem(Models, "testcustomer", new JsonObject { ["balance"] = "lots" }, rows: false));
        Assert.Equal("There's no model, file type or shape Gone any more: choose its model again.", TriggerFit.Problem(Models, "Gone", [], rows: false));

        var rows = new JsonObject { ["rows"] = new JsonArray(new JsonObject { ["name"] = "Ada" }, new JsonObject(), "text") };
        Assert.Equal("2 rows don't fit TestCustomer: Row 2: Name is required. Row 3: it isn't an object of values.",
            TriggerFit.Problem(Models, "TestCustomer", rows, rows: true));
        Assert.Null(TriggerFit.Problem(Models, "TestCustomer", new JsonObject { ["rows"] = new JsonArray(new JsonObject { ["name"] = "Ada" }) }, rows: true));
    }
}
