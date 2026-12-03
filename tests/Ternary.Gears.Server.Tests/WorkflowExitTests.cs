using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Ternary.Data;
using Ternary.Gears.Licensing;
using Ternary.Gears.Pipelines.Standard;
using Ternary.Gears.Projects;
using Ternary.Gears.Records;
using static Ternary.Gears.Server.Tests.GearsApp;

namespace Ternary.Gears.Server.Tests;

/// <summary>
/// Automation A7's exit: a web hook from another system creates a record, calls an API and
/// replies, in under a second, and the run's trace shows every step. On the Gears server, with
/// no Worker.
/// </summary>
public class WorkflowExitTests(ITestOutputHelper output)
{
    /// <summary>The shipping company's API: answers each shipment with a tracking number.</summary>
    private sealed class Shipping : HttpMessageHandler
    {
        public List<(string? Authorization, JsonElement Body)> Seen { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            var body = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(token)).RootElement.Clone();
            lock (Seen)
                Seen.Add((request.Headers.Authorization?.ToString(), body));
            return new HttpResponseMessage(HttpStatusCode.Created) { Content = new StringContent($$"""{"tracking": "TRK-{{Seen.Count}}"}""", Encoding.UTF8, "application/json") };
        }
    }

    [Fact]
    public async Task A_web_hook_creates_a_record_calls_an_api_and_replies_in_under_a_second()
    {
        var shipping = new Shipping();
        using var app = new GearsApp(Edition.Enterprise, services => services.AddHttpClient(HttpRequestNode.ClientName).ConfigurePrimaryHttpMessageHandler(() => shipping));
        var owner = await app.ActivateAsync();
        var id = (await Ok<JsonElement>(await owner.PostAsJsonAsync("/api/projects", new { name = "Shop Exit", provider = "SqlLite" }, Json))).GetProperty("id").GetString()!;
        await SaveModelAsync(owner, id, new
        {
            models = new[]
            {
                new
                {
                    name = "Order",
                    properties = new object[]
                    {
                        new { name = "Number", type = "String", maxLength = 20 },
                        new { name = "Customer", type = "String", maxLength = 100 },
                        new { name = "Total", type = "Decimal" }
                    }
                }
            }
        });
        await Ok<JsonElement>(await owner.PutAsJsonAsync($"/api/projects/{id}/environments/development/vault/ShippingToken", new { value = "shipping-token-for-tests" }, Json));
        var project = app.Services.GetRequiredService<IDataSourceProvider<IGearsRecord, Key>>().Find<GearsProject>(q => q.ToList()).Single(p => p.Id.ToString() == id);
        var stub = app.Services.GetRequiredService<ProjectService>().AppStub(project);

        var nodes = new object[]
        {
            new { id = "hook", type = "WebHookTrigger", settings = (object)new { path = "orders", reply = "respondNode" } },
            new { id = "save", type = "Import", settings = (object)new { model = "Order", mode = "upsert", key = "Number", from = "body" } },
            new
            {
                id = "ship", type = "HttpRequest", settings = (object)new
                {
                    method = "post", url = "https://shipping.example.com/shipments", body = "json",
                    content = """{"order": "{{ record.Id }}", "number": "{{ record.Number }}", "to": "{{ record.Customer }}"}""",
                    auth = "bearer", secret = "ShippingToken", into = "shipment"
                }
            },
            new { id = "reply", type = "Respond", settings = (object)new { status = 201, body = "{{ record.Number }} {{ shipment.body.tracking }}" } }
        };
        var connections = new[]
        {
            new { from = "hook", output = "Success", to = "save" }, new { from = "save", output = "Success", to = "ship" }, new { from = "ship", output = "Success", to = "reply" }
        };
        await Ok<JsonElement>(await owner.PostAsJsonAsync($"/api/projects/{id}/workflows", new { workflow = new { name = "orders", nodes, connections } }, Json));

        // Saving the workflow compiled the models in the background; a caller comes after that.
        var warming = Stopwatch.StartNew();
        await app.Services.GetRequiredService<Ternary.Gears.Automation.ModelLibraries>().GetAsync(project);
        output.WriteLine($"Waited {warming.ElapsedMilliseconds} ms for the models compiled after the save.");

        // The other system calls the hook, twice.
        var caller = app.CreateClient();
        async Task<(HttpStatusCode Status, string Reply, TimeSpan Took)> CallAsync(string order)
        {
            var clock = Stopwatch.StartNew();
            var answer = await caller.PostAsync($"/hooks/development/{stub}/orders", new StringContent(order, Encoding.UTF8, "application/json"));
            var reply = await answer.Content.ReadAsStringAsync();
            clock.Stop();
            return (answer.StatusCode, reply, clock.Elapsed);
        }
        var first = await CallAsync("""{"number": "N-1", "customer": "Ada", "total": 120.5}""");
        var second = await CallAsync("""{"number": "N-2", "customer": "Grace", "total": 80}""");
        output.WriteLine($"First call: {first.Took.TotalMilliseconds:0} ms; second call: {second.Took.TotalMilliseconds:0} ms.");
        Assert.Equal((HttpStatusCode.Created, "N-1 TRK-1"), (first.Status, JsonSerializer.Deserialize<string>(first.Reply)));
        Assert.Equal((HttpStatusCode.Created, "N-2 TRK-2"), (second.Status, JsonSerializer.Deserialize<string>(second.Reply)));
        Assert.True(first.Took < TimeSpan.FromSeconds(1), $"The first call took {first.Took.TotalMilliseconds:0} ms.");
        Assert.True(second.Took < TimeSpan.FromSeconds(1), $"The second call took {second.Took.TotalMilliseconds:0} ms.");

        // The records are in the Project Database, and the API was sent each one's Id with the token.
        var rows = await Ok<JsonElement>(await owner.PostAsJsonAsync($"/api/projects/{id}/query/run",
            new { source = "Order", columns = new[] { "Id", "Number", "Customer", "Total" }, sort = new[] { new { field = "Number" } }, skip = 0, take = 10 }, Json));
        var stored = rows.GetProperty("result").GetProperty("rows").EnumerateArray().ToList();
        // The query gives decimals as text, to keep their precision.
        Assert.Equal([("N-1", "Ada", 120.5m), ("N-2", "Grace", 80m)],
            stored.Select(r => (r[1].GetString(), r[2].GetString(), decimal.Parse(r[3].GetString()!, System.Globalization.CultureInfo.InvariantCulture))));
        Assert.Equal(stored.Select(r => r[0].GetString()), shipping.Seen.Select(s => s.Body.GetProperty("order").GetString()));
        Assert.All(shipping.Seen, s => Assert.Equal("Bearer shipping-token-for-tests", s.Authorization));

        // The run's trace shows every step, with what each did, and no token.
        var runs = await Ok<JsonElement>(await owner.GetAsync($"/api/projects/{id}/workflows/runs?workflow=orders"));
        Assert.Equal(2, runs.GetArrayLength());
        var run = await Ok<JsonElement>(await owner.GetAsync($"/api/projects/{id}/workflows/runs/{runs[0].GetProperty("id").GetString()}"));
        Assert.Equal(("Web hook orders", "Completed"), (run.GetProperty("trigger").GetString(), run.GetProperty("status").GetString()));
        var trace = run.GetProperty("trace").EnumerateArray().ToList();
        Assert.Equal(["hook", "save", "ship", "reply"], trace.Select(s => s.GetProperty("node").GetString()));
        Assert.All(trace, s => Assert.Equal("Success", s.GetProperty("outcomes")[0].GetProperty("output").GetString()));
        Assert.Equal($"Created Order {stored[1][0]}.", trace[1].GetProperty("outcomes")[0].GetProperty("message").GetString());
        Assert.DoesNotContain("shipping-token-for-tests", run.GetRawText());

        // The same order again updates its record rather than adding one.
        var again = await CallAsync("""{"number": "N-1", "customer": "Ada Lovelace", "total": 130}""");
        Assert.Equal("N-1 TRK-3", JsonSerializer.Deserialize<string>(again.Reply));
        rows = await Ok<JsonElement>(await owner.PostAsJsonAsync($"/api/projects/{id}/query/run",
            new { source = "Order", columns = new[] { "Number", "Customer" }, sort = new[] { new { field = "Number" } }, skip = 0, take = 10 }, Json));
        Assert.Equal([("N-1", "Ada Lovelace"), ("N-2", "Grace")], rows.GetProperty("result").GetProperty("rows").EnumerateArray().Select(r => (r[0].GetString(), r[1].GetString())));
    }
}
