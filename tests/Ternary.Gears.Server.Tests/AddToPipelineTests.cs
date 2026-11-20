using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Ternary.Data;
using Ternary.Gears.Licensing;
using Ternary.Gears.Projects;
using Ternary.Gears.Records;
using static Ternary.Gears.Server.Tests.GearsApp;

namespace Ternary.Gears.Server.Tests;

/// <summary>
/// Node projects step 4: a workflow's web hook adds its order to a pipeline with Add to pipeline,
/// and replies at once with the run it joined; the Worker takes the order with its next batch and
/// saves it. With the Worker stopped, the node fails and says to start it (decision 32). Real
/// builds and processes; needs a package feed with Ternary.Gears.Core (build/pack-local.ps1, or
/// GEARS_PACKAGE_FEED). A few minutes.
/// </summary>
[Trait("Category", "Integration")]
public class AddToPipelineTests
{
    [Fact]
    public async Task A_web_hook_adds_its_order_to_a_pipeline_which_the_worker_takes_with_its_next_batch()
    {
        Assert.SkipUnless(Directory.Exists(PackageFeed) && Directory.EnumerateFiles(PackageFeed, "Ternary.Gears.Core.*.nupkg").Any(),
            "No Ternary.Gears.Core in the package feed: run build/pack-local.ps1 (or set GEARS_PACKAGE_FEED).");
        using var app = new GearsApp(Edition.Enterprise);
        var owner = await app.ActivateAsync();
        var id = (await Ok<JsonElement>(await owner.PostAsJsonAsync("/api/projects", new { name = "Queue Shop", provider = "SqlLite" }, Json))).GetProperty("id").GetString()!;
        await SaveModelAsync(owner, id, new
        {
            models = new[] { new { name = "Order", properties = new object[] { new { name = "Number", type = "String", maxLength = 20 }, new { name = "Customer", type = "String", maxLength = 100 } } } }
        });
        // The pipeline that saves orders, and the workflow that adds them to it.
        await Ok<JsonElement>(await owner.PostAsJsonAsync($"/api/projects/{id}/pipelines", new
        {
            pipeline = new { name = "shipping", nodes = new[] { new { id = "save", type = "Import", settings = (object)new { model = "Order" } } }, connections = Array.Empty<object>() }
        }, Json));
        await Ok<JsonElement>(await owner.PostAsJsonAsync($"/api/projects/{id}/workflows", new
        {
            workflow = new
            {
                name = "orders",
                nodes = new object[]
                {
                    new { id = "hook", type = "WebHookTrigger", settings = (object)new { path = "orders", reply = "respondNode" } },
                    new { id = "add", type = "AddToPipeline", settings = (object)new { pipeline = "shipping", from = "body" } },
                    new { id = "reply", type = "Respond", settings = (object)new { status = 202, body = "{{ added.run }}" } }
                },
                connections = new[] { new { from = "hook", output = "Success", to = "add" }, new { from = "add", output = "Success", to = "reply" } }
            }
        }, Json));
        var project = app.Services.GetRequiredService<IDataSourceProvider<IGearsRecord, Key>>().Find<GearsProject>(q => q.ToList()).Single(p => p.Id.ToString() == id);
        var stub = app.Services.GetRequiredService<ProjectService>().AppStub(project);
        var caller = app.CreateClient();
        Task<HttpResponseMessage> Call(string number) => caller.PostAsync($"/hooks/development/{stub}/orders",
            new StringContent($$"""{"number": "{{number}}", "customer": "Ada"}""", Encoding.UTF8, "application/json"));

        // The Worker isn't running: the node fails and says so.
        var refused = await Call("N-0");
        Assert.NotEqual(HttpStatusCode.Accepted, refused.StatusCode);
        var runs = await Ok<JsonElement>(await owner.GetAsync($"/api/projects/{id}/workflows/runs?workflow=orders"));
        var failed = await Ok<JsonElement>(await owner.GetAsync($"/api/projects/{id}/workflows/runs/{runs[0].GetProperty("id").GetString()}"));
        var add = failed.GetProperty("trace").EnumerateArray().Single(s => s.GetProperty("node").GetString() == "add").GetProperty("outcomes")[0];
        Assert.Equal("Failure", add.GetProperty("output").GetString());
        Assert.Contains("Worker isn't running", add.GetProperty("message").GetString());

        // Started, it takes the orders the hook adds: the hook replies at once with the run they joined.
        await RunSucceedsAsync(owner, id, await Ok<JsonElement>(await owner.PostAsync($"/api/projects/{id}/environments/development/worker/start", null)));
        var first = await Call("N-1");
        Assert.Equal(HttpStatusCode.Accepted, first.StatusCode);
        var run = JsonSerializer.Deserialize<string>(await first.Content.ReadAsStringAsync())!;
        Assert.True(Guid.TryParse(run, out _), run);
        Assert.Equal(HttpStatusCode.Accepted, (await Call("N-2")).StatusCode);

        // The Worker saved both, with its next batches.
        JsonElement rows = default;
        await WaitForAsync(async () =>
        {
            rows = await Ok<JsonElement>(await owner.PostAsJsonAsync($"/api/projects/{id}/query/run",
                new { source = "Order", columns = new[] { "Number" }, sort = new[] { new { field = "Number" } }, skip = 0, take = 10 }, Json));
            return rows.GetProperty("result").GetProperty("rows").GetArrayLength() == 2;
        });
        Assert.Equal(["N-1", "N-2"], rows.GetProperty("result").GetProperty("rows").EnumerateArray().Select(r => r[0].GetString()));
        var status = await Ok<JsonElement>(await owner.GetAsync($"/api/projects/{id}/environments/development/runs/{run}"));
        Assert.Equal("shipping", status.GetProperty("pipeline").GetString());

        await Ok<JsonElement>(await owner.PostAsync($"/api/projects/{id}/environments/development/worker/stop", null));
    }
}
