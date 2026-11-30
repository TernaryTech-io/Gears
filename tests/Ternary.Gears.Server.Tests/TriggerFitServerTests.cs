using System.Net.Http.Json;
using System.Text.Json;
using Ternary.Gears.Licensing;
using static Ternary.Gears.Server.Tests.GearsApp;

namespace Ternary.Gears.Server.Tests;

/// <summary>
/// Trigger-Models-Plan step 9: a run whose values don't fit its trigger's model fails at the trigger,
/// saying why: by hand (Manual), and from a page once per row, where the page hears which rows failed.
/// Values that fit run on.
/// </summary>
[Trait("Category", "Integration")]
public class TriggerFitServerTests
{
    [Fact]
    public async Task A_run_whose_values_dont_fit_its_model_fails_at_its_trigger()
    {
        using var app = new GearsApp(Edition.Enterprise);
        var owner = await app.ActivateAsync();
        var id = (await Ok<JsonElement>(await owner.PostAsJsonAsync("/api/projects", new { name = "Fit", provider = "SqlLite" }, Json))).GetProperty("id").GetString()!;
        await SaveModelAsync(owner, id, new
        {
            models = new[] { new { name = "Customer", properties = new object[] { new { name = "Name", type = "String", maxLength = 20, required = true }, new { name = "Balance", type = "Decimal", nullable = true } } } }
        });
        object Workflow(string name, string trigger) => new
        {
            name,
            nodes = new object[]
            {
                new { id = "start", type = trigger, settings = new { model = "Customer" } },
                new { id = "set", type = "SetValues", settings = (object)new { values = new[] { new { name = "greeting", value = "Hello {{ Name }}" } } } }
            },
            connections = new[] { new { from = "start", output = "Success", to = "set" } }
        };

        // By hand: values that don't fit fail at the trigger; values that fit run on.
        var manual = Workflow("by-hand", "ManualTrigger");
        var refused = await Ok<JsonElement>(await owner.PostAsJsonAsync($"/api/projects/{id}/workflows/run", new { workflow = manual, values = new { balance = "lots" } }, Json));

        Assert.Equal("Failed", refused.GetProperty("status").GetString());
        Assert.Equal("The values don't fit Customer: Name is required; Balance can't hold \"lots\": it takes a number.", refused.GetProperty("error").GetString());
        var ran = await Ok<JsonElement>(await owner.PostAsJsonAsync($"/api/projects/{id}/workflows/run", new { workflow = manual, values = new { name = "Ada", balance = 3.5 } }, Json));
        Assert.Equal("Completed", ran.GetProperty("status").GetString());
        Assert.Contains("Hello Ada", ran.GetProperty("trace").GetRawText());

        // From a page, once per row: the row that doesn't fit fails, and the page hears which.
        await Ok<JsonElement>(await owner.PostAsJsonAsync($"/api/projects/{id}/workflows", new { workflow = Workflow("each", "PageActionTrigger") }, Json));
        var env = $"/api/projects/{id}/environments/development";
        var page = await Ok<JsonElement>(await owner.PostAsJsonAsync($"{env}/page-actions/run",
            new { kind = "workflow", name = "each", rows = new object[] { new { name = "Ada" }, new { balance = 1 } } }, Json));
        Assert.Equal("Failed", page.GetProperty("status").GetString());
        Assert.StartsWith("1 of 2 runs failed. Row 2:", page.GetProperty("error").GetString());
        Assert.Contains("Name is required", page.GetProperty("error").GetString());
        Assert.Equal("Ada", page.GetProperty("result")[0].GetProperty("name").GetString());
    }
}
