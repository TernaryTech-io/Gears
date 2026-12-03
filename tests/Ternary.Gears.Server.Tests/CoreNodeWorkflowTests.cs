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
/// Automation A7, step 4c-1: the core nodes in a workflow on the server, without a Worker. A web
/// hook's order is given a total (Set values), sent by its size (Branch), tagged (Script) and posted
/// to another system with a token from the Vault (HTTP request), whose answer is the reply.
/// Execute step doesn't send a POST.
/// </summary>
public class CoreNodeWorkflowTests
{
    /// <summary>The other system: answers each order with an id, and keeps what it was sent.</summary>
    private sealed class Crm : HttpMessageHandler
    {
        public List<(string Line, string? Authorization, string Body)> Seen { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            Seen.Add(($"{request.Method} {request.RequestUri}", request.Headers.Authorization?.ToString(), request.Content is null ? "" : await request.Content.ReadAsStringAsync(token)));
            return new HttpResponseMessage(HttpStatusCode.Created) { Content = new StringContent($$"""{"id": "CRM-{{Seen.Count}}"}""", Encoding.UTF8, "application/json") };
        }
    }

    [Fact]
    public async Task A_workflow_sets_branches_scripts_and_calls_another_system()
    {
        var crm = new Crm();
        using var app = new GearsApp(Edition.Enterprise, services => services.AddHttpClient(HttpRequestNode.ClientName).ConfigurePrimaryHttpMessageHandler(() => crm));
        var owner = await app.ActivateAsync();
        var id = (await Ok<JsonElement>(await owner.PostAsJsonAsync("/api/projects", new { name = "Shop Core", provider = "SqlLite" }, Json))).GetProperty("id").GetString()!;
        await SaveModelAsync(owner, id, new { models = new[] { new { name = "Order", properties = new[] { new { name = "Number", type = "String", maxLength = 20 } } } } });
        await Ok<JsonElement>(await owner.PutAsJsonAsync($"/api/projects/{id}/environments/development/vault/CrmToken", new { description = "The CRM's token", value = "crm-token-for-tests" }, Json));
        var project = app.Services.GetRequiredService<IDataSourceProvider<IGearsRecord, Key>>().Find<GearsProject>(q => q.ToList()).Single(p => p.Id.ToString() == id);
        var stub = app.Services.GetRequiredService<ProjectService>().AppStub(project);

        var nodes = new object[]
        {
            new { id = "hook", type = "WebHookTrigger", settings = (object)new { path = "orders", reply = "respondNode" } },
            new { id = "total", type = "SetValues", settings = (object)new { values = new[] { new { name = "total", value = "{{ body.qty * body.price }}" }, new { name = "number", value = "{{ body.number }}" } }, keepOthers = false } },
            new { id = "size", type = "Branch", settings = (object)new { cases = new[] { new { name = "Large", condition = "{{ total >= 100 }}" } } } },
            new { id = "tag", type = "Script", settings = (object)new { code = "item.tags = item.total >= 100 ? ['large'] : ['small']; gears.log('tagged', item.number);" } },
            new
            {
                id = "post", type = "HttpRequest", settings = (object)new
                {
                    method = "post", url = "https://crm.example.com/orders", body = "json", auth = "bearer", secret = "CrmToken", into = "crm"
                }
            },
            new { id = "reply", type = "Respond", settings = (object)new { status = 201, body = "{{ crm.body.id }} {{ tags }}" } }
        };
        var connections = new[]
        {
            new { from = "hook", output = "Success", to = "total" }, new { from = "total", output = "Success", to = "size" },
            new { from = "size", output = "Large", to = "tag" }, new { from = "size", output = "Otherwise", to = "tag" },
            new { from = "tag", output = "Success", to = "post" }, new { from = "post", output = "Success", to = "reply" }
        };
        var workflow = new { name = "orders", nodes, connections };
        await Ok<JsonElement>(await owner.PostAsJsonAsync($"/api/projects/{id}/workflows", new { workflow }, Json));

        // The hook's order, through every node, and the CRM's answer as the reply.
        var caller = app.CreateClient();
        var answer = await caller.PostAsync($"/hooks/development/{stub}/orders", new StringContent("""{"number": "N-1", "qty": 4, "price": 30}""", Encoding.UTF8, "application/json"));
        Assert.Equal((HttpStatusCode.Created, """CRM-1 ["large"]"""), (answer.StatusCode, JsonSerializer.Deserialize<string>(await answer.Content.ReadAsStringAsync())));
        var (line, authorization, body) = Assert.Single(crm.Seen);
        Assert.Equal(("POST https://crm.example.com/orders", "Bearer crm-token-for-tests"), (line, authorization));
        Assert.Equal(("N-1", 120, "large"), (JsonDocument.Parse(body).RootElement.GetProperty("number").GetString(),
            JsonDocument.Parse(body).RootElement.GetProperty("total").GetInt32(), JsonDocument.Parse(body).RootElement.GetProperty("tags")[0].GetString()));

        // The run's trace: Branch's output, the script's log, and no token anywhere in it.
        var runs = await Ok<JsonElement>(await owner.GetAsync($"/api/projects/{id}/workflows/runs?workflow=orders"));
        var run = await Ok<JsonElement>(await owner.GetAsync($"/api/projects/{id}/workflows/runs/{runs[0].GetProperty("id").GetString()}"));
        var trace = run.GetProperty("trace").EnumerateArray().ToList();
        Assert.Equal(["hook", "total", "size", "tag", "post", "reply"], trace.Select(s => s.GetProperty("node").GetString()));
        Assert.Equal("Large", trace[2].GetProperty("outcomes")[0].GetProperty("output").GetString());
        Assert.Equal("tagged N-1", trace[3].GetProperty("outcomes")[0].GetProperty("message").GetString());
        Assert.DoesNotContain("crm-token-for-tests", run.GetRawText());

        // Execute step on the POST: a dry run, so the CRM isn't called, and the request is shown.
        var step = await Ok<JsonElement>(await owner.PostAsJsonAsync($"/api/projects/{id}/pipelines/step", new
        {
            pipeline = workflow, node = "post", inputs = new[] { new { values = new { number = "N-2", total = 5 } } }
        }, Json));
        Assert.Single(crm.Seen);
        var shown = step.GetProperty("items")[0].GetProperty("state").GetProperty("values").GetProperty("crm");
        Assert.Equal((false, "POST"), (shown.GetProperty("sent").GetBoolean(), shown.GetProperty("request").GetProperty("method").GetString()));
        Assert.DoesNotContain("crm-token-for-tests", step.GetRawText());
    }
}
