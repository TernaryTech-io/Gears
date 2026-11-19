using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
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
/// Automation A7, step 4a: another system calls a workflow's Web hook trigger at
/// /hooks/{environment}/{app}/{path}. The trigger checks the call (a secret in a header, or a
/// signature of the body, from the environment's Vault), and the caller is answered by a Respond
/// node, when the run is done, or at once. No Worker.
/// </summary>
public class WebHookTests
{
    [Fact]
    public async Task A_web_hook_starts_its_workflow_and_answers_the_caller()
    {
        using var app = new GearsApp(Edition.Enterprise);
        var owner = await app.ActivateAsync();
        var id = (await Ok<JsonElement>(await owner.PostAsJsonAsync("/api/projects", new { name = "Shop Hooks", provider = "SqlLite" }, Json))).GetProperty("id").GetString()!;
        await SaveModelAsync(owner, id, new { models = new[] { new { name = "Order", properties = new[] { new { name = "Number", type = "String", maxLength = 20 } } } } });
        await Ok<JsonElement>(await owner.PutAsJsonAsync($"/api/projects/{id}/environments/development/vault/HookSecret",
            new { description = "The shop's hook secret", value = "s3cret-for-tests" }, Json));
        var project = app.Services.GetRequiredService<IDataSourceProvider<IGearsRecord, Key>>().Find<GearsProject>(q => q.ToList()).Single(p => p.Id.ToString() == id);
        var stub = app.Services.GetRequiredService<ProjectService>().AppStub(project);
        var caller = app.CreateClient();

        // Orders: a secret header; a Respond node answers with what the rule decides.
        await Ok<JsonElement>(await owner.PostAsJsonAsync($"/api/projects/{id}/workflows", new
        {
            workflow = new
            {
                name = "orders",
                nodes = new object[]
                {
                    new { id = "hook", type = "WebHookTrigger", settings = (object)new { path = "orders", check = "secret", secret = "HookSecret", reply = "respondNode" } },
                    new { id = "big-enough", type = "Rule", settings = (object)new { condition = "{{ body.Amount > 0 }}", otherwise = "fail" } },
                    new { id = "accepted", type = "Respond", settings = (object)new { status = 201, body = "{{ body.Amount * 2 }}" } },
                    new { id = "refused", type = "Respond", settings = (object)new { status = 422, body = "{{ 'too small' }}" } }
                },
                connections = new[]
                {
                    new { from = "hook", output = "Success", to = "big-enough" }, new { from = "big-enough", output = "Success", to = "accepted" },
                    new { from = "big-enough", output = "Failure", to = "refused" }
                }
            }
        }, Json));
        HttpRequestMessage Call(string path, object body, string? secret, HttpMethod? method = null)
        {
            // As another system writes it: the names as they are.
            var request = new HttpRequestMessage(method ?? HttpMethod.Post, $"/hooks/development/{stub}/{path}")
            {
                Content = new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json")
            };
            if (secret is not null) request.Headers.Add("X-Gears-Secret", secret);
            return request;
        }

        var accepted = await caller.SendAsync(Call("orders", new { Amount = 5 }, "s3cret-for-tests"));
        Assert.Equal((HttpStatusCode.Created, "10"), (accepted.StatusCode, await accepted.Content.ReadAsStringAsync()));
        var refused = await caller.SendAsync(Call("orders", new { Amount = -1 }, "s3cret-for-tests"));
        Assert.Equal((HttpStatusCode.UnprocessableEntity, "\"too small\""), (refused.StatusCode, await refused.Content.ReadAsStringAsync()));

        // A call that fails its check, the wrong method, an unknown path.
        await Problem(await caller.SendAsync(Call("orders", new { Amount = 5 }, "wrong")), 401, "unauthorized");
        await Problem(await caller.SendAsync(Call("orders", new { Amount = 5 }, null)), 401, "unauthorized");
        await Problem(await caller.SendAsync(Call("orders", new { Amount = 5 }, "s3cret-for-tests", HttpMethod.Put)), 404, "not_found");
        await Problem(await caller.SendAsync(Call("nowhere", new { }, null)), 404, "not_found");

        // Signed: the HMAC of the body, answered with the last step's item when it's done.
        await Ok<JsonElement>(await owner.PostAsJsonAsync($"/api/projects/{id}/workflows", new
        {
            workflow = new
            {
                name = "signed",
                nodes = new object[] { new { id = "hook", type = "WebHookTrigger", settings = (object)new { path = "github/push", check = "signature", secret = "HookSecret", header = "X-Hub-Signature-256" } } },
                connections = Array.Empty<object>()
            }
        }, Json));
        var payload = """{"ref":"refs/heads/main"}""";
        HttpRequestMessage Signed(string signature)
        {
            var request = new HttpRequestMessage(HttpMethod.Post, $"/hooks/development/{stub}/github/push") { Content = new StringContent(payload, Encoding.UTF8, "application/json") };
            request.Headers.Add("X-Hub-Signature-256", signature);
            return request;
        }
        var signature = "sha256=" + Convert.ToHexStringLower(HMACSHA256.HashData(Encoding.UTF8.GetBytes("s3cret-for-tests"), Encoding.UTF8.GetBytes(payload)));
        var echoed = await Ok<JsonElement>(await caller.SendAsync(Signed(signature)));
        Assert.Equal(("refs/heads/main", "POST"), (echoed.GetProperty("body").GetProperty("ref").GetString(), echoed.GetProperty("method").GetString()));
        Assert.False(echoed.GetProperty("headers").TryGetProperty("authorization", out _));
        await Problem(await caller.SendAsync(Signed("sha256=" + new string('0', 64))), 401, "unauthorized");

        // At once: 202, and the run goes on; each call is kept as a run, by its trigger.
        await Ok<JsonElement>(await owner.PostAsJsonAsync($"/api/projects/{id}/workflows", new
        {
            workflow = new
            {
                name = "later",
                nodes = new object[] { new { id = "hook", type = "WebHookTrigger", settings = (object)new { path = "later", reply = "atOnce" } } },
                connections = Array.Empty<object>()
            }
        }, Json));
        var later = await caller.PostAsJsonAsync($"/hooks/development/{stub}/later", new { });
        Assert.Equal(HttpStatusCode.Accepted, later.StatusCode);
        await WaitForAsync(async () => (await Ok<JsonElement>(await owner.GetAsync($"/api/projects/{id}/workflows/runs?workflow=later"))).GetArrayLength() == 1);
        var runs = await Ok<JsonElement>(await owner.GetAsync($"/api/projects/{id}/workflows/runs?workflow=orders"));
        Assert.Equal(["Web hook orders", "Web hook orders"], runs.EnumerateArray().Select(r => r.GetProperty("trigger").GetString()));
        Assert.All(runs.EnumerateArray(), r => Assert.Equal("development", r.GetProperty("environment").GetString()));
    }
}

/// <summary>
/// Automation A7, step 4a, in another environment: a workflow promoted to Testing answers at
/// Testing's address, with Testing's Vault secret, and its models compiled as they were at
/// Testing's commit. Real builds and migrations (the promotion); needs the package feed.
/// </summary>
[Trait("Category", "Integration")]
public class WebHookEnvironmentTests
{
    [Fact]
    public async Task A_promoted_workflow_answers_in_its_environment()
    {
        Assert.SkipUnless(Directory.Exists(PackageFeed) && Directory.EnumerateFiles(PackageFeed, "Ternary.Data.Core.*.nupkg").Any(),
            "No Ternary.Data packages in the package feed: run build/pack-local.ps1 (or set GEARS_PACKAGE_FEED).");
        using var app = new GearsApp(Edition.Enterprise);
        var owner = await app.ActivateAsync();
        var id = (await Ok<JsonElement>(await owner.PostAsJsonAsync("/api/projects", new { name = "Shop Stages", provider = "SqlLite" }, Json))).GetProperty("id").GetString()!;
        await AddEnvironmentsAsync(owner, id, "Testing");
        await SaveModelAsync(owner, id, new
        {
            models = new[] { new { name = "Order", properties = new[] { new { name = "Number", type = "String", maxLength = 5, required = true } } } }
        });
        await Ok<JsonElement>(await owner.PostAsJsonAsync($"/api/projects/{id}/workflows", new
        {
            workflow = new
            {
                name = "orders",
                nodes = new object[]
                {
                    new { id = "hook", type = "WebHookTrigger", settings = (object)new { path = "orders", check = "secret", secret = "HookSecret", reply = "respondNode" } },
                    new { id = "shape", type = "Map", settings = (object)new { target = "Order", mappings = new object[] { new { target = "Number", expression = "{{ body.Number }}" } } } },
                    new { id = "check", type = "Validate", settings = (object)new { otherwise = "fail" } },
                    new { id = "ok", type = "Respond", settings = (object)new { status = 201, body = "{{ Number }}" } },
                    new { id = "bad", type = "Respond", settings = (object)new { status = 422, body = "{{ 'invalid' }}" } }
                },
                connections = new[]
                {
                    new { from = "hook", output = "Success", to = "shape" }, new { from = "shape", output = "Success", to = "check" },
                    new { from = "check", output = "Success", to = "ok" }, new { from = "check", output = "Failure", to = "bad" }
                }
            }
        }, Json));
        var commit = (await Ok<JsonElement>(await owner.GetAsync($"/api/projects/{id}/environments")))[0].GetProperty("appliedCommit").GetString()!;
        await RunSucceedsAsync(owner, id, await Ok<JsonElement>(await owner.PostAsync($"/api/projects/{id}/environments/testing/promotion/preview", null)));
        await RunSucceedsAsync(owner, id, await Ok<JsonElement>(await owner.PostAsJsonAsync($"/api/projects/{id}/environments/testing/promotion", new { commit, confirmed = true }, Json)));
        await Ok<JsonElement>(await owner.PutAsJsonAsync($"/api/projects/{id}/environments/development/vault/HookSecret", new { description = "Hooks", value = "dev-secret" }, Json));
        await Ok<JsonElement>(await owner.PutAsJsonAsync($"/api/projects/{id}/environments/testing/vault/HookSecret", new { description = "Hooks", value = "testing-secret" }, Json));
        var project = app.Services.GetRequiredService<IDataSourceProvider<IGearsRecord, Key>>().Find<GearsProject>(q => q.ToList()).Single(p => p.Id.ToString() == id);
        var stub = app.Services.GetRequiredService<ProjectService>().AppStub(project);
        var caller = app.CreateClient();
        Task<HttpResponseMessage> Call(string environment, string number, string secret)
        {
            var request = new HttpRequestMessage(HttpMethod.Post, $"/hooks/{environment}/{stub}/orders")
            {
                Content = new StringContent($$"""{"Number":"{{number}}"}""", Encoding.UTF8, "application/json")
            };
            request.Headers.Add("X-Gears-Secret", secret);
            return caller.SendAsync(request);
        }

        // Testing's secret, and Order's rules as compiled at Testing's commit (Number: up to 5).
        var ok = await Call("testing", "A-1", "testing-secret");
        Assert.Equal((HttpStatusCode.Created, "\"A-1\""), (ok.StatusCode, await ok.Content.ReadAsStringAsync()));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await Call("testing", "TOO-LONG", "testing-secret")).StatusCode);
        await Problem(await Call("testing", "A-1", "dev-secret"), 401, "unauthorized");
        var runs = await Ok<JsonElement>(await owner.GetAsync($"/api/projects/{id}/workflows/runs?workflow=orders"));
        Assert.All(runs.EnumerateArray(), r => Assert.Equal("testing", r.GetProperty("environment").GetString()));
    }
}
