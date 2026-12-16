using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using Ternary.Gears.Connectors;
using Ternary.Gears.Pipelines;
using Ternary.Gears.Pipelines.Data;
using Ternary.Gears.Pipelines.Standard;

namespace Ternary.Gears.Pipelines.Tests;

/// <summary>
/// Automation A7, step 4c-1: the core nodes. Set values sets values from expressions; Branch sends
/// items along the case that holds; Script runs sandboxed JavaScript over the item; HTTP request
/// calls an API with a Vault secret and keeps its response (and sends only GET in a dry run).
/// Step 4c-2: Email sends through the environment's mail server, Notify posts to a chat web hook;
/// neither sends in a dry run.
/// </summary>
public sealed class CoreNodeTests
{
    private static readonly NodeTypeRegistry Types = NodeTypeRegistry.FromAssemblies(typeof(ScriptNode).Assembly, typeof(KeepStates).Assembly);

    private sealed record Ran(IReadOnlyList<WorkItem> Items, List<(string Model, JsonObject Values, JsonObject? Fields, SourceRef? Source)> Kept)
    {
        public JsonObject Values(string model) => Assert.Single(Kept, k => k.Model == model).Values;
        public WorkItem At(string node) => Assert.Single(Items, i => i.NodeId == node);
    }

    /// <summary>Runs <paramref name="node"/> over the rows; each output goes to a Keep states node named after it.</summary>
    private static async Task<Ran> RunAsync(NodeDefinition node, IEnumerable<string> outputs, Action<IServiceCollection>? services = null, params JsonObject[] rows)
    {
        var list = outputs.ToList();
        var pipeline = new PipelineDefinition
        {
            Name = $"core-{Guid.NewGuid():N}"[..16],
            Nodes = [node, .. list.Select(o => new NodeDefinition { Id = $"to-{o}", Type = "KeepStates", Settings = new JsonObject { ["model"] = o } })],
            Connections = [.. list.Select(o => new NodeConnection { From = node.Id, Output = o, To = $"to-{o}" })]
        };
        Assert.Empty(PipelineChecks.Check(pipeline, Types));
        var kept = new KeptStates();
        var collection = new ServiceCollection().AddSingleton(new GearsDefinitions()).AddSingleton(kept);
        services?.Invoke(collection);
        var runtime = new PipelineRuntime(new InMemoryWorkStore(), Types, [pipeline], collection.BuildServiceProvider());
        var run = await runtime.StartAsync(pipeline.Name, [.. rows.Select(r => new WorkSeed(WorkState.Of(r), null))]);
        var worker = runtime.Worker(new WorkerSettings { BatchSize = 10 });
        while (await worker.RunOnceAsync() > 0) { }
        return new Ran(await runtime.Store.GetRunItemsAsync(run.Id), [.. kept.States]);
    }

    private static NodeDefinition Node(string type, JsonObject settings) => new() { Id = "node", Type = type, Settings = settings };

    // ---- Set values ----

    [Fact]
    public async Task Set_values_sets_values_from_expressions_and_keeps_or_drops_the_rest()
    {
        JsonObject Settings(bool keep) => new()
        {
            ["values"] = new JsonArray(
                new JsonObject { ["name"] = "Total", ["value"] = "{{ Amount * 2 }}" },
                new JsonObject { ["name"] = "customer.name", ["value"] = "{{ upper(Name) }}" },
                new JsonObject { ["name"] = "Note", ["value"] = "Order {{ Amount }}" },
                new JsonObject { ["name"] = "name", ["value"] = "ada lovelace" }),
            ["keepOthers"] = keep
        };
        var kept = await RunAsync(Node("SetValues", Settings(true)), ["Success"], null, new JsonObject { ["Amount"] = 21, ["Name"] = "ada" });
        var values = kept.Values("Success");
        Assert.Equal((42L, "ADA", "Order 21", "ada lovelace", 21), ((long)values["Total"]!, (string?)values["customer"]!["name"], (string?)values["Note"], (string?)values["Name"], (int)values["Amount"]!));
        Assert.False(values.ContainsKey("name")); // Name was set, not a second name

        var only = (await RunAsync(Node("SetValues", Settings(false)), ["Success"], null, new JsonObject { ["Amount"] = 21, ["Name"] = "ada" })).Values("Success");
        Assert.Equal(["Total", "customer", "Note", "name"], only.Select(p => p.Key));
    }

    // ---- Branch ----

    [Fact]
    public async Task Branch_sends_items_along_the_first_case_that_holds_or_otherwise()
    {
        JsonObject Settings(string mode) => new()
        {
            ["cases"] = new JsonArray(
                new JsonObject { ["name"] = "Big", ["condition"] = "{{ Amount > 100 }}" },
                new JsonObject { ["name"] = "Positive", ["condition"] = "{{ Amount > 0 }}" }),
            ["mode"] = mode
        };
        var first = await RunAsync(Node("Branch", Settings("first")), ["Big", "Positive", "Otherwise"], null,
            new JsonObject { ["Id"] = "a", ["Amount"] = 500 }, new JsonObject { ["Id"] = "b", ["Amount"] = 5 }, new JsonObject { ["Id"] = "c", ["Amount"] = -1 });
        Assert.Equal([("Big", "a"), ("Otherwise", "c"), ("Positive", "b")], first.Kept.Select(k => (k.Model, (string)k.Values["Id"]!)).Order());

        var all = await RunAsync(Node("Branch", Settings("all")), ["Big", "Positive", "Otherwise"], null, new JsonObject { ["Id"] = "a", ["Amount"] = 500 });
        Assert.Equal(["Big", "Positive"], all.Kept.Select(k => k.Model).Order());
    }

    [Fact]
    public void A_branchs_cases_are_its_outputs()
    {
        var node = Node("Branch", new JsonObject { ["cases"] = new JsonArray(new JsonObject { ["name"] = "Big", ["condition"] = "{{ true }}" }) });
        Assert.Equal(["Big"], PipelineChecks.SettingOutputs(node, Types.Find("Branch")!.OutputsFrom));
        var pipeline = new PipelineDefinition { Name = "branch", Nodes = [node, new NodeDefinition { Id = "next", Type = "KeepStates" }], Connections = [new NodeConnection { From = "node", Output = "Small", To = "next" }] };
        Assert.Contains(PipelineChecks.Check(pipeline, Types), i => i.Message.Contains("Small"));
    }

    // ---- Script ----

    private static NodeDefinition Script(string code, int seconds = 5, params string[] outputs) => Node("Script", new JsonObject
    {
        ["code"] = code, ["seconds"] = seconds, ["outputs"] = new JsonArray([.. outputs.Select(o => (JsonNode?)o)])
    });

    [Fact]
    public async Task A_script_changes_the_item_routes_it_and_emits_more()
    {
        var changed = await RunAsync(Script("item.total = item.amount * 2; item.tags = ['a', 'b']; gears.log('total', item.total);"), ["Success"], null,
            new JsonObject { ["amount"] = 21 });
        Assert.Equal((42, 2), ((int)changed.Values("Success")["total"]!, changed.Values("Success")["tags"]!.AsArray().Count));
        Assert.Equal("total 42", changed.At("node").Message);

        var replaced = await RunAsync(Script("return { id: item.id.toUpperCase() };"), ["Success"], null, new JsonObject { ["id"] = "a-1", ["other"] = 1 });
        Assert.Equal("""{"id":"A-1"}""", replaced.Values("Success").ToJsonString());

        var routed = await RunAsync(Script("""
            for (const line of item.lines) gears.emit({ sku: line }, 'Lines');
            if (item.late) gears.output('Late');
            """, 5, "Lines", "Late"), ["Success", "Lines", "Late"], null,
            new JsonObject { ["lines"] = new JsonArray("x", "y"), ["late"] = true });
        Assert.Equal(["Late", "Lines", "Lines"], routed.Kept.Select(k => k.Model).Order());
        Assert.Equal(["x", "y"], routed.Kept.Where(k => k.Model == "Lines").Select(k => (string)k.Values["sku"]!).Order());
    }

    [Theory]
    [InlineData("gears.fail('No account: ' + item.id);", "No account: a-1")]
    [InlineData("try { gears.fail('Kept anyway'); } catch (e) { }", "Kept anyway")]
    [InlineData("item.x = ;", "Line 1: ")]
    [InlineData("\nnotThere();", "Line 2: notThere is not defined")]
    [InlineData("gears.output('Nowhere');", "The node has no output Nowhere")]
    [InlineData("return 5;", "returned something other than an object")]
    [InlineData("System.IO.File.Delete('x');", "System is not defined")]
    [InlineData("const f = () => f(); f();", "too deeply")]
    [InlineData("while (true) { }", "ran")]
    [InlineData("const a = []; while (true) a.push('x'.repeat(1000));", "")]
    public async Task A_script_fails_with_a_reason_and_stays_in_its_sandbox(string code, string reason)
    {
        var ran = await RunAsync(Script(code, seconds: 1), ["Failure"], null, new JsonObject { ["id"] = "a-1" });
        Assert.Equal(WorkStatus.Failed, ran.At("node").Status);
        Assert.Equal("Failure", ran.At("node").Output);
        Assert.Contains(reason, ran.At("node").Message);
    }

    // ---- HTTP request ----

    private sealed class Calls : HttpMessageHandler
    {
        public List<(HttpRequestMessage Request, string? Body)> Seen { get; } = [];
        public Func<HttpRequestMessage, HttpResponseMessage> Answer { get; set; } = _ => new HttpResponseMessage(HttpStatusCode.OK);

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            Seen.Add((request, request.Content is null ? null : await request.Content.ReadAsStringAsync(token)));
            return Answer(request);
        }
    }

    private sealed class Clients(Calls calls) : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new(calls, disposeHandler: false);
    }

    private sealed class Secrets : IGearsSecrets
    {
        public string? Reveal(string name) => name switch
        {
            "crm-token" => "s3cret",
            "chat-hook" => "https://hooks.example.com/T1/s3cret-path",
            "empty" => null,
            "crm-key" => CredentialJson.Write(new ApiKeyCredentials { Key = "k3y", Name = "X-Api-Key" }),
            "crm-signin" => CredentialJson.Write(new OAuth2CodeCredentials
            {
                ClientId = "gears", AuthorizeUrl = "https://auth.example.com/authorize", TokenUrl = "https://auth.example.com/token",
                Token = new OAuth2Token("signed-in", "Bearer", DateTimeOffset.UtcNow.AddHours(1), "refresh", null, DateTimeOffset.UtcNow)
            }),
            "crm-unconnected" => CredentialJson.Write(new OAuth2CodeCredentials
            {
                ClientId = "gears", AuthorizeUrl = "https://auth.example.com/authorize", TokenUrl = "https://auth.example.com/token"
            }),
            _ => throw new GearsException(GearsError.NotFound, $"The vault has no secret named {name}.")
        };
    }

    private static Action<IServiceCollection> Http(Calls calls, bool dryRun = false) => services => services
        .AddSingleton<IHttpClientFactory>(new Clients(calls)).AddSingleton<IGearsSecrets>(new Secrets()).AddSingleton(new NodeRunOptions { DryRun = dryRun });

    [Fact]
    public async Task An_http_request_calls_with_a_vault_secret_and_keeps_the_response()
    {
        var calls = new Calls
        {
            Answer = _ => new HttpResponseMessage(HttpStatusCode.Created)
            {
                Content = new StringContent("""{"id": 7, "status": "open"}""", Encoding.UTF8, "application/json")
            }
        };
        var node = Node("HttpRequest", new JsonObject
        {
            ["method"] = "post", ["url"] = "https://crm.example.com/accounts/{{ account }}/orders",
            ["query"] = new JsonArray(new JsonObject { ["name"] = "source", ["value"] = "gears {{ account }}" }),
            ["headers"] = new JsonArray(new JsonObject { ["name"] = "X-Request", ["value"] = "{{ id }}" }),
            ["body"] = "json", ["content"] = """{"amount": {{ amount }}, "note": "{{ note }}"}""",
            ["auth"] = "bearer", ["secret"] = "crm-token", ["into"] = "crm"
        });
        var ran = await RunAsync(node, ["Success"], Http(calls), new JsonObject { ["id"] = "r-1", ["account"] = "A 1", ["amount"] = 12.5, ["note"] = "rush" });

        var (request, body) = Assert.Single(calls.Seen);
        Assert.Equal("POST https://crm.example.com/accounts/A%201/orders?source=gears%20A%201", $"{request.Method} {request.RequestUri!.AbsoluteUri}");
        Assert.Equal(("Bearer s3cret", "r-1"), (request.Headers.Authorization!.ToString(), request.Headers.GetValues("X-Request").Single()));
        Assert.Equal("""{"amount": 12.5, "note": "rush"}""", body);
        var crm = ran.Values("Success")["crm"]!;
        Assert.Equal((201, true, 7, "application/json; charset=utf-8"), ((int)crm["status"]!, (bool)crm["ok"]!, (int)crm["body"]!["id"]!, (string?)crm["headers"]!["content-type"]));
    }

    [Fact]
    public async Task An_error_status_fails_with_the_response_kept_unless_its_allowed()
    {
        var calls = new Calls { Answer = _ => new HttpResponseMessage(HttpStatusCode.NotFound) { Content = new StringContent("no such order") } };
        JsonObject Settings(bool fail) => new() { ["url"] = "https://crm.example.com/orders/{{ id }}", ["failOnError"] = fail };
        var failed = await RunAsync(Node("HttpRequest", Settings(true)), ["Success", "Failure"], Http(calls), new JsonObject { ["id"] = 9 });
        Assert.Equal("GET https://crm.example.com/orders/9 answered 404 Not Found.", failed.At("node").Message);
        Assert.Equal((404, "no such order"), ((int)failed.Values("Failure")["response"]!["status"]!, (string?)failed.Values("Failure")["response"]!["body"]));

        var allowed = await RunAsync(Node("HttpRequest", Settings(false)), ["Success", "Failure"], Http(calls), new JsonObject { ["id"] = 9 });
        Assert.False((bool)allowed.Values("Success")["response"]!["ok"]!);
    }

    [Theory]
    [InlineData("ftp://files.example.com/x", null, "isn't an http or https address")]
    [InlineData("https://crm.example.com/x", "missing", "no secret named missing")]
    public async Task A_request_that_cant_be_made_fails_and_sends_nothing(string url, string? secret, string reason)
    {
        var calls = new Calls();
        var settings = new JsonObject { ["url"] = url };
        if (secret is not null)
        {
            settings["auth"] = "header";
            settings["header"] = "X-Api-Key";
            settings["secret"] = secret;
        }
        var ran = await RunAsync(Node("HttpRequest", settings), ["Failure"], Http(calls), new JsonObject());
        Assert.Contains(reason, ran.At("node").Message);
        Assert.Empty(calls.Seen);
    }

    [Theory]
    [InlineData("crm-key", "X-Api-Key", "k3y")]
    [InlineData("crm-signin", "Authorization", "Bearer signed-in")]
    public async Task An_http_request_signs_in_with_a_vault_credential(string credential, string header, string value)
    {
        var calls = new Calls();
        var node = Node("HttpRequest", new JsonObject { ["url"] = "https://crm.example.com/me", ["auth"] = "credential", ["credential"] = credential });

        await RunAsync(node, ["Success"], Http(calls), new JsonObject());

        var (request, _) = Assert.Single(calls.Seen);
        Assert.Equal(value, string.Join(",", request.Headers.GetValues(header)));
    }

    [Theory]
    [InlineData("crm-token", "isn't a credential of one of Gears' own shapes")]
    [InlineData("crm-unconnected", "crm-unconnected isn't connected")]
    [InlineData("missing", "no secret named missing")]
    public async Task A_credential_that_cant_sign_in_fails_and_sends_nothing(string credential, string reason)
    {
        var calls = new Calls();
        var node = Node("HttpRequest", new JsonObject { ["url"] = "https://crm.example.com/me", ["auth"] = "credential", ["credential"] = credential });

        var ran = await RunAsync(node, ["Failure"], Http(calls), new JsonObject());

        Assert.Contains(reason, ran.At("node").Message);
        Assert.Empty(calls.Seen);
    }

    [Fact]
    public async Task A_dry_run_sends_only_gets_and_shows_the_rest_without_the_secret()
    {
        var calls = new Calls();
        var post = Node("HttpRequest", new JsonObject
        {
            ["method"] = "post", ["url"] = "https://crm.example.com/orders", ["body"] = "json", ["auth"] = "header", ["header"] = "X-Api-Key", ["secret"] = "crm-token"
        });
        var ran = await RunAsync(post, ["Success"], Http(calls, dryRun: true), new JsonObject { ["id"] = 3 });
        Assert.Empty(calls.Seen);
        var response = ran.Values("Success")["response"]!;
        Assert.Equal((false, "POST", """{"id":3}"""), ((bool)response["sent"]!, (string?)response["request"]!["method"], (string?)response["request"]!["body"]));
        Assert.DoesNotContain("s3cret", response.ToJsonString());
        Assert.StartsWith("Not sent", ran.At("node").Message);

        await RunAsync(Node("HttpRequest", new JsonObject { ["url"] = "https://crm.example.com/orders" }), ["Success"], Http(calls, dryRun: true), new JsonObject());
        Assert.Single(calls.Seen);
    }

    // ---- Email ----

    private sealed class Mailbox : IGearsMail
    {
        public List<GearsMailMessage> Sent { get; } = [];
        public string? Refuse { get; set; }

        public Task<GearsMailSent> SendAsync(GearsMailMessage message, CancellationToken token)
        {
            if (Refuse is not null)
                throw new GearsException(GearsError.Conflict, Refuse);
            Sent.Add(message);
            return Task.FromResult(new GearsMailSent("shop@example.com", [.. message.To, .. message.Cc, .. message.Bcc], "smtp.example.com:587", "<m-1@example.com>"));
        }
    }

    private static Action<IServiceCollection> Mail(Mailbox mailbox, bool dryRun = false) => services => services
        .AddSingleton<IGearsMail>(mailbox).AddSingleton(new NodeRunOptions { DryRun = dryRun });

    private static JsonObject Order() => new()
    {
        ["number"] = "N-7",
        ["name"] = "<b>Ada</b> & co",
        ["customer"] = new JsonObject { ["email"] = "ada@example.com" },
        ["managers"] = new JsonArray("lead@example.com", "boss@example.com")
    };

    [Fact]
    public async Task Email_is_composed_from_the_items_values_and_sent()
    {
        var mailbox = new Mailbox();
        var filler = new string('.', 3000);
        var node = Node("Email", new JsonObject
        {
            ["to"] = "{{ customer.email }}, sales@example.com", ["cc"] = "{{ managers }}", ["replyTo"] = "help@example.com",
            ["subject"] = "Order {{ number }} for {{ name }}", ["format"] = "html",
            ["body"] = "<p>Hello {{ name }}</p><p>" + filler + "</p><p>{{ number }}</p>"
        });
        var ran = await RunAsync(node, ["Success"], Mail(mailbox), Order());

        var sent = Assert.Single(mailbox.Sent);
        Assert.Equal(["ada@example.com", "sales@example.com"], sent.To);
        Assert.Equal(["lead@example.com", "boss@example.com"], sent.Cc);
        Assert.Equal(("help@example.com", "Order N-7 for <b>Ada</b> & co", true), (sent.ReplyTo, sent.Subject, sent.Html));
        // A message can be longer than an expression, and its values are encoded in HTML.
        Assert.Equal("<p>Hello &lt;b&gt;Ada&lt;/b&gt; &amp; co</p><p>" + filler + "</p><p>N-7</p>", sent.Body);
        var email = ran.Values("Success")["email"]!;
        Assert.Equal((true, "<m-1@example.com>", 4), ((bool)email["sent"]!, (string?)email["messageId"], email["to"]!.AsArray().Count));
        Assert.StartsWith("Sent to ada@example.com, sales@example.com and 2 more", ran.At("node").Message);
    }

    [Fact]
    public async Task An_execute_step_shows_the_email_without_sending_it()
    {
        var mailbox = new Mailbox();
        var node = Node("Email", new JsonObject { ["to"] = "{{ customer.email }}", ["subject"] = "Order {{ number }}", ["body"] = "Hi {{ name }}" });
        var ran = await RunAsync(node, ["Success"], Mail(mailbox, dryRun: true), Order());
        Assert.Empty(mailbox.Sent);
        var email = ran.Values("Success")["email"]!;
        Assert.Equal((false, "Order N-7", "Hi <b>Ada</b> & co"), ((bool)email["sent"]!, (string?)email["subject"], (string?)email["body"]));
        Assert.Equal("Not sent: an Execute step doesn't send email. A run sends it to ada@example.com.", ran.At("node").Message);
    }

    [Theory]
    [InlineData("{{ missing }}", null, "no one to go to")]
    [InlineData("{{ customer.email }}", "smtp.example.com:587 refused the email (550): no such mailbox", "refused the email (550)")]
    public async Task An_email_that_cant_go_fails(string to, string? refuse, string reason)
    {
        var mailbox = new Mailbox { Refuse = refuse };
        var ran = await RunAsync(Node("Email", new JsonObject { ["to"] = to, ["subject"] = "Hello" }), ["Failure"], Mail(mailbox), Order());
        Assert.Contains(reason, ran.At("node").Message);
        Assert.Empty(mailbox.Sent);
    }

    // ---- Notify ----

    [Theory]
    [InlineData("slack", "text", "*Order N-7*\nFor <b>Ada</b> & co")]
    [InlineData("googleChat", "text", "*Order N-7*\nFor <b>Ada</b> & co")]
    [InlineData("discord", "content", "**Order N-7**\nFor <b>Ada</b> & co")]
    public async Task Notify_posts_to_the_chat_web_hook_from_the_vault(string service, string field, string text)
    {
        var calls = new Calls();
        var node = Node("Notify", new JsonObject { ["service"] = service, ["address"] = "chat-hook", ["title"] = "Order {{ number }}", ["message"] = "For {{ name }}" });
        var ran = await RunAsync(node, ["Success"], Http(calls), Order());
        var (request, body) = Assert.Single(calls.Seen);
        Assert.Equal("POST https://hooks.example.com/T1/s3cret-path", $"{request.Method} {request.RequestUri}");
        Assert.Equal(text, (string?)JsonNode.Parse(body!)![field]);
        Assert.DoesNotContain("s3cret", ran.At("node").Message);
    }

    [Fact]
    public async Task Notify_posts_an_adaptive_card_to_teams()
    {
        var calls = new Calls { Answer = _ => new HttpResponseMessage(HttpStatusCode.Accepted) };
        var node = Node("Notify", new JsonObject { ["service"] = "teams", ["address"] = "chat-hook", ["title"] = "Order {{ number }}", ["message"] = "For {{ name }}" });
        var ran = await RunAsync(node, ["Success"], Http(calls), Order());
        var card = JsonNode.Parse(Assert.Single(calls.Seen).Body!)!;
        Assert.Equal("message", (string?)card["type"]);
        var content = card["attachments"]![0]!["content"]!;
        Assert.Equal(("AdaptiveCard", "Order N-7", "For <b>Ada</b> & co"), ((string?)content["type"], (string?)content["body"]![0]!["text"], (string?)content["body"]![1]!["text"]));
        Assert.Equal("Posted to Teams.", ran.At("node").Message);
    }

    [Theory]
    [InlineData("chat-hook", 404, "Slack answered 404 Not Found.")]
    [InlineData("empty", 200, "The Vault secret empty has no value in this environment.")]
    [InlineData("crm-token", 200, "The Vault secret crm-token isn't an https address.")]
    public async Task A_notification_that_cant_go_fails_without_showing_the_address(string secret, int status, string reason)
    {
        var calls = new Calls { Answer = _ => new HttpResponseMessage((HttpStatusCode)status) };
        var node = Node("Notify", new JsonObject { ["service"] = "slack", ["address"] = secret, ["message"] = "Hello" });
        var ran = await RunAsync(node, ["Failure"], Http(calls), new JsonObject());
        Assert.Equal(reason, ran.At("node").Message);
        Assert.DoesNotContain("s3cret", ran.At("node").Message);
    }

    [Fact]
    public async Task An_execute_step_doesnt_post_a_notification()
    {
        var calls = new Calls();
        var node = Node("Notify", new JsonObject { ["service"] = "slack", ["address"] = "chat-hook", ["message"] = "Order {{ number }} is in" });
        var ran = await RunAsync(node, ["Success"], Http(calls, dryRun: true), Order());
        Assert.Empty(calls.Seen);
        Assert.Equal("Not sent: an Execute step doesn't post. A run posts this to Slack: Order N-7 is in", ran.At("node").Message);
    }
}
