using System.Net;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using Ternary.Data;
using Ternary.Gears.Ai;
using Ternary.Gears.Records;
using Ternary.Gears.Workspaces;
using static Ternary.Gears.Core.Tests.FakeAiProvider;

namespace Ternary.Gears.Core.Tests;

/// <summary>
/// AI-Studio-Plan step 1: the install's AI provider (its key protected and never shown again),
/// the connection test (a tool call and a sentence) over both protocols through the official SDKs,
/// streaming, each request's tokens recorded as its caller's, who may use it, and the monthly limit.
/// The provider is <see cref="FakeAiProvider"/>: no key, no cost.
/// </summary>
public class GearsAiTests
{
    private static readonly GearsUser Admin = new() { Id = Key.NewKey(), Name = "Pat Admin", Email = "pat@example.com", IsAdmin = true };
    private static readonly GearsUser Builder = new() { Id = Key.NewKey(), Name = "Sam Builder", Email = "sam@example.com" };

    private static GearsAi Ai(GearsHost host, FakeAiProvider provider)
        => new(host.Services.GetRequiredService<IDataSourceProvider<IGearsRecord, Key>>(), host.Services.GetRequiredService<ISecretProtector>(), provider);

    private static AiSettingsInput Anthropic(string? key = "sk-ant-test", bool enabled = true, string? address = null)
        => new(enabled, AiProtocols.Messages, address, key, "claude-opus-5-5");

    private static AiSettingsInput OpenAi(string? key = "sk-test", bool enabled = true, string? address = "https://llm.example/v1")
        => new(enabled, AiProtocols.ChatCompletions, address, key, "gpt-test");

    [Fact]
    public void Settings_keep_the_key_protected_and_never_show_it()
    {
        using var host = new GearsHost();
        var ai = Ai(host, new FakeAiProvider());
        Assert.Equal(new AiSettingsView(false, AiProtocols.Messages, null, false, "", null, AiAccess.Builders, null), ai.View());

        Assert.True(ai.Save(Anthropic()).HasKey);
        var stored = host.Services.GetRequiredService<IDataSourceProvider<IGearsRecord, Key>>().Find<GearsAiSettings>(q => q.ToList()).Single();
        Assert.NotEqual("sk-ant-test", stored.ApiKey);
        Assert.DoesNotContain("sk-ant-test", System.Text.Json.JsonSerializer.Serialize(ai.View()));

        // Saved again without a key, the key stays; cleared (and off), it goes.
        Assert.True(ai.Save(Anthropic(key: null) with { Model = "claude-sonnet-5-5" }).HasKey);
        Assert.Equal("claude-sonnet-5-5", ai.View().Model);
        Assert.False(ai.Save(Anthropic(key: null, enabled: false) with { ClearKey = true }).HasKey);
        Assert.Single(host.Services.GetRequiredService<IDataSourceProvider<IGearsRecord, Key>>().Find<GearsAiSettings>(q => q.ToList()));
    }

    [Fact]
    public void Settings_say_what_is_missing()
    {
        using var host = new GearsHost();
        var ai = Ai(host, new FakeAiProvider());
        string Problem(AiSettingsInput input) => Assert.Throws<GearsException>(() => ai.Save(input)).Message;

        Assert.Contains("Name the model", Problem(Anthropic() with { Model = " " }));
        Assert.Contains("Enter the API key", Problem(Anthropic(key: null)));
        Assert.Contains("Enter the API key", Problem(OpenAi(key: null, address: null)));
        Assert.Contains("http(s) address", Problem(Anthropic() with { BaseAddress = "llm.example" }));
        Assert.Contains("Builders or Administrators", Problem(Anthropic() with { Access = "Everyone" }));
        Assert.Contains("Messages (Anthropic) or Chat Completions", Problem(Anthropic() with { Protocol = "Responses" }));
        Assert.Contains("more than 0 tokens", Problem(Anthropic() with { MonthlyTokenLimit = 0 }));
        // Off, it needs no model or key yet; a local Chat Completions endpoint needs no key.
        ai.Save(Anthropic(key: null, enabled: false) with { Model = "" });
        Assert.False(ai.Save(OpenAi(key: null, address: "http://localhost:11434/v1")).HasKey);
    }

    [Fact]
    public async Task The_connection_test_calls_a_tool_over_Messages()
    {
        using var host = new GearsHost();
        var provider = new FakeAiProvider(new Tool("gears_ping", """{"word":"gears"}"""), new Text("The connection works.") { Input = 60, Output = 8 });
        var ai = Ai(host, provider);
        // Unsaved, and off: the form is tested as it is.
        var result = await ai.TestAsync(Admin, Anthropic(enabled: false, address: "https://llm.example/anthropic"), CancellationToken.None);

        Assert.Null(result.Problem);
        Assert.True(result.Answered);
        Assert.True(result.CalledTool);
        Assert.Equal("The connection works.", result.Reply);
        Assert.Equal((100, 18), (result.InputTokens, result.OutputTokens));

        // Sent to the address, with the key; the tool, then its result.
        Assert.Equal(2, provider.Requests.Count);
        var first = provider.Requests[0];
        Assert.Equal("/anthropic/v1/messages", first.Path);
        // The SDK sends the key as a bearer token, with the API version it speaks.
        Assert.Equal("Bearer sk-ant-test", first.Headers["authorization"]);
        Assert.True(first.Headers.ContainsKey("anthropic-version"));
        Assert.Equal("claude-opus-5-5", first.Body["model"]!.GetValue<string>());
        Assert.Equal("gears_ping", first.Body["tools"]![0]!["name"]!.GetValue<string>());
        Assert.Contains("tool_result", provider.Requests[1].Body["messages"]!.ToJsonString());

        // What it used is the tester's, as a test.
        var usage = ai.Usage();
        Assert.Equal((2, 100L, 18L), (usage.Requests, usage.InputTokens, usage.OutputTokens));
        Assert.Equal("Pat Admin", Assert.Single(usage.Users).UserName);
    }

    [Fact]
    public async Task The_connection_test_calls_a_tool_over_Chat_Completions()
    {
        using var host = new GearsHost();
        var provider = new FakeAiProvider(new Tool("gears_ping", """{"word":"gears"}"""), new Text("Works."));
        var ai = Ai(host, provider);
        ai.Save(OpenAi());
        // None given: the saved settings, with the saved key.
        var result = await ai.TestAsync(Admin, null, CancellationToken.None);

        Assert.True(result.CalledTool, result.Problem);
        Assert.Equal("Works.", result.Reply);
        Assert.Equal("/v1/chat/completions", provider.Requests[0].Path);
        Assert.Equal("Bearer sk-test", provider.Requests[0].Headers["authorization"]);
        Assert.Equal("gears_ping", provider.Requests[0].Body["tools"]![0]!["function"]!["name"]!.GetValue<string>());
    }

    [Fact]
    public async Task The_connection_test_says_what_went_wrong()
    {
        using var host = new GearsHost();
        var ai = Ai(host, new FakeAiProvider(new Text("Hello there.")));
        var silent = await ai.TestAsync(Admin, Anthropic(), CancellationToken.None);
        Assert.True(silent.Answered);
        Assert.False(silent.CalledTool);
        Assert.Contains("didn't call the tool", silent.Problem);

        var refused = await Ai(host, new FakeAiProvider(new Failure(HttpStatusCode.Unauthorized, "invalid x-api-key"))).TestAsync(Admin, Anthropic(), CancellationToken.None);
        Assert.False(refused.Answered);
        Assert.StartsWith("The provider refused the key.", refused.Problem);
        var openAi = await Ai(host, new FakeAiProvider(new Failure(HttpStatusCode.Unauthorized, "Incorrect API key provided"))).TestAsync(Admin, OpenAi(), CancellationToken.None);
        Assert.StartsWith("The provider refused the key.", openAi.Problem);
        Assert.Contains("Incorrect API key provided", openAi.Problem);
        // OpenAI says why after its first line ("HTTP 400 (invalid_request_error: )"): that's shown too.
        var rejected = await Ai(host, new FakeAiProvider(new Failure(HttpStatusCode.BadRequest, "Unsupported value: 'temperature'."))).TestAsync(Admin, OpenAi(), CancellationToken.None);
        Assert.Contains("HTTP 400", rejected.Problem);
        Assert.Contains("Unsupported value: 'temperature'.", rejected.Problem);

        Assert.Contains("Enter the API key", (await ai.TestAsync(Admin, Anthropic(key: null), CancellationToken.None)).Problem);
    }

    [Fact]
    public async Task A_stream_is_recorded_as_its_callers_over_both_protocols()
    {
        foreach (var settings in new[] { Anthropic(), OpenAi() })
        {
            using var host = new GearsHost();
            var ai = Ai(host, new FakeAiProvider(new Text("A field desk, with jobs and customers.") { Input = 120, Output = 30 }));
            ai.Save(settings);
            var client = ai.Client(new AiCaller(Builder, "p1", "model-builder"));
            List<string> parts = [];
            await foreach (var update in client.GetStreamingResponseAsync([new ChatMessage(ChatRole.User, "What should I build?")]))
                if (!string.IsNullOrEmpty(update.Text))
                    parts.Add(update.Text);

            Assert.True(parts.Count > 1, settings.Protocol);
            Assert.Equal("A field desk, with jobs and customers.", string.Concat(parts));
            var row = host.Services.GetRequiredService<IDataSourceProvider<IGearsRecord, Key>>().Find<GearsAiUsage>(q => q.ToList()).Single();
            Assert.Equal(("p1", "model-builder", "Sam Builder", 120L, 30L), (row.ProjectId, row.Where, row.UserName, row.InputTokens, row.OutputTokens));
        }
    }

    [Fact]
    public async Task Who_can_use_it_and_the_monthly_limit()
    {
        using var host = new GearsHost();
        var ai = Ai(host, new FakeAiProvider(new Text("Hi.") { Input = 600, Output = 500 }));
        Assert.Contains("AI is off", ai.Status(Admin).Reason);
        Assert.Equal(GearsError.Forbidden, Assert.Throws<GearsException>(() => ai.Client(new AiCaller(Admin, null, "scaffold"))).Error);

        ai.Save(Anthropic() with { Access = AiAccess.Administrators, MonthlyTokenLimit = 1000 });
        Assert.True(ai.Status(Admin).Available);
        Assert.Equal("Only administrators can use AI.", ai.Status(Builder).Reason);

        await ai.Client(new AiCaller(Admin, null, "scaffold")).GetResponseAsync("Hello");
        Assert.Equal("This month's AI tokens are used up.", ai.Status(Admin).Reason);
        Assert.Contains("used up", Assert.Throws<GearsException>(() => ai.Client(new AiCaller(Admin, null, "scaffold"))).Message);
        Assert.Equal(1000, ai.Usage().Limit);
    }
}
