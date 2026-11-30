using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Ternary.Data;
using Ternary.Gears.Licensing;
using Ternary.Gears.Records;
using Ternary.Gears.Workspaces;
using static Ternary.Gears.Server.Tests.GearsApp;

namespace Ternary.Gears.Server.Tests;

/// <summary>
/// Trigger-Models-Plan step 4: a first step's test data is saved with the flow and committed with
/// it; it's an object or a list of up to 50; a real run starts from what it's given, never from it.
/// </summary>
[Trait("Category", "Integration")]
public class TestDataServerTests
{
    [Fact]
    public async Task Test_data_is_saved_with_the_flow_and_real_runs_never_read_it()
    {
        using var app = new GearsApp(Edition.Enterprise);
        var owner = await app.ActivateAsync();
        var id = (await Ok<JsonElement>(await owner.PostAsJsonAsync("/api/projects", new { name = "Test Data", provider = "SqlLite" }, Json))).GetProperty("id").GetString()!;
        await SaveModelAsync(owner, id, new { models = new[] { new { name = "Note", properties = new object[] { new { name = "Text", type = "String", maxLength = 100 } } } } });
        object Workflow(object? testData) => new
        {
            name = "greet",
            nodes = new object[]
            {
                new { id = "start", type = "ManualTrigger", settings = new { }, testData },
                new { id = "set", type = "SetValues", settings = (object)new { values = new[] { new { name = "greeting", value = "Hello {{ name }}" } } } }
            },
            connections = new[] { new { from = "start", output = "Success", to = "set" } }
        };
        var testData = new[] { new { name = "Ada" }, new { name = "Grace" } };
        await Ok<JsonElement>(await owner.PostAsJsonAsync($"/api/projects/{id}/workflows", new { workflow = Workflow(testData) }, Json));

        // Saved, and committed with the flow.
        var saved = await Ok<JsonElement>(await owner.GetAsync($"/api/projects/{id}/workflows/greet"));
        var start = saved.GetProperty("pipeline").GetProperty("nodes").EnumerateArray().Single(n => n.GetProperty("id").GetString() == "start");
        Assert.Equal(["Ada", "Grace"], start.GetProperty("testData").EnumerateArray().Select(i => i.GetProperty("name").GetString()));
        var project = app.Services.GetRequiredService<IDataSourceProvider<IGearsRecord, Key>>().Find<GearsProject>(q => q.ToList()).Single(p => p.Id.ToString() == id);
        var root = app.Services.GetRequiredService<ProjectWorkspace>().Root(project);
        Assert.Contains("\"Grace\"", File.ReadAllText(Path.Combine(root, ".gears", "workflows", "greet.json")));

        // A real run starts from the values it's given; none, and the test data isn't used.
        var run = await Ok<JsonElement>(await owner.PostAsJsonAsync($"/api/projects/{id}/workflows/run", new { workflow = saved.GetProperty("pipeline"), values = new { name = "Linus" } }, Json));
        Assert.Equal("Completed", run.GetProperty("status").GetString());
        Assert.Equal(1, run.GetProperty("trace")[0].GetProperty("total").GetInt32());
        Assert.DoesNotContain("Ada", run.GetProperty("trace").GetRawText());
        Assert.Contains("Hello Linus", run.GetProperty("trace").GetRawText());

        // An object or a list of up to 50 objects; anything else isn't saved.
        await Problem(await owner.PutAsJsonAsync($"/api/projects/{id}/workflows/greet", new { workflow = Workflow(new[] { 1, 2 }) }, Json), 400, "validation");
        await Problem(await owner.PutAsJsonAsync($"/api/projects/{id}/workflows/greet", new { workflow = Workflow(Enumerable.Range(0, 51).Select(i => new { n = i })) }, Json), 400, "validation");
        await Ok<JsonElement>(await owner.PutAsJsonAsync($"/api/projects/{id}/workflows/greet", new { workflow = Workflow(new { name = "Barbara" }) }, Json));
    }
}
