using System.Net;
using Microsoft.Extensions.DependencyInjection;
using Ternary.Data;
using Ternary.Gears.Ai;
using Ternary.Gears.Licensing;
using Ternary.Gears.Modeling;
using Ternary.Gears.Records;
using Ternary.Gears.Workspaces;
using static Ternary.Gears.Core.Tests.FakeAiProvider;

namespace Ternary.Gears.Core.Tests;

/// <summary>
/// AI-Studio-Plan step 3: a chat's turn. The model works through the place's tools (a refusal
/// comes back and it fixes what was wrong), its reply streams as it comes, and what it changed is
/// committed as one commit marked as AI; a provider that fails mid-turn saves nothing. The
/// provider is <see cref="FakeAiProvider"/>, streaming as Anthropic's Messages does.
/// </summary>
public class AiTurnsTests
{
    private const string Customer = """{ "model": { "name": "Customer", "properties": [ { "name": "Name", "type": "String", "required": true, "maxLength": 100 } ] } }""";
    private const string Job = """
        { "model": { "name": "Job", "properties": [ { "name": "Title", "type": "String", "required": true, "maxLength": 200 } ],
          "relations": [ { "name": "Customer", "kind": "HasOne", "target": "Customer" } ] } }
        """;

    private static (AiTurns Turns, GearsAi Ai) Turns(GearsHost host, FakeAiProvider provider)
    {
        var ai = new GearsAi(host.Services.GetRequiredService<IDataSourceProvider<IGearsRecord, Key>>(), host.Services.GetRequiredService<ISecretProtector>(), provider);
        ai.Save(new AiSettingsInput(true, AiProtocols.Messages, null, "sk-ant-test", "claude-opus-5-5"));
        return (new AiTurns(ai, host.Services.GetRequiredService<AiDrafts>(), host.Services.GetRequiredService<AiToolset>(), host.Services.GetRequiredService<AiNotes>(),
            host.Services.GetRequiredService<AiTurnLog>()), ai);
    }

    [Fact]
    public async Task A_turn_works_through_the_tools_fixes_what_was_refused_and_is_one_commit()
    {
        Assert.SkipUnless(Directory.Exists(GearsHost.PackageFeed), "Run build/pack-local.ps1 first.");
        using var host = new GearsHost(Edition.Enterprise);
        var admin = await host.ActivateAsync();
        var project = host.Projects.Create(admin, "Field Desk", null, DataSourceProvider.SqlLite);
        var token = TestContext.Current.CancellationToken;
        // The Job first: refused, its Customer isn't there. Then the Customer, the Job again, and the reply.
        var provider = new FakeAiProvider(
            new Tool("save_model", Job), new Tool("save_model", Customer), new Tool("save_model", Job),
            new Text("I added a Customer and a Job that belongs to one. Build to make the tables."));
        var (turns, ai) = Turns(host, provider);

        List<AiEvent> events = [];
        var outcome = await turns.RunAsync(admin, project,
            new AiTurnRequest(AiReference.Places.ModelBuilder, [new("user", "Hello"), new("assistant", "Hi, what are we building?")], "Jobs for customers, please.", "The Model Builder, with no model open."),
            e => { events.Add(e); return Task.CompletedTask; }, token);

        // It said what it was doing, as it went.
        Assert.Equal(["tool", "result", "tool", "result", "tool", "result"], events.Take(6).Select(e => e.Type));
        Assert.Equal(("save_model", "Job"), (events[0].Tool, events[0].Text));
        Assert.False(events[1].Saved);
        Assert.Contains("There's no model or dataset named Customer", events[1].Text);
        Assert.True(events[3].Saved);
        Assert.Equal("I added a Customer and a Job that belongs to one. Build to make the tables.", string.Concat(events.Where(e => e.Type == "text").Select(e => e.Text)));
        var saved = Assert.Single(events, e => e.Type == "saved");
        Assert.Equal("AI: Add the model Customer, add the model Job", saved.Text);
        Assert.Equal("done", events[^1].Type);

        // One commit, the project's head; what it says is the reply.
        var workspace = host.Services.GetRequiredService<ProjectWorkspace>();
        Assert.Equal(outcome.Commit, await workspace.HeadAsync(project, token));
        Assert.Equal(saved.Text, (await workspace.LogAsync(project, 1, token))[0].Subject);
        Assert.Equal(["Customer", "Job"], (await host.Services.GetRequiredService<ModelService>().ReadAsync(project, token)).Document.Models.Select(m => m.Name));

        // What the model was sent: the instructions, where the builder is, the chat so far, the tools.
        var first = provider.Requests[0].Body;
        Assert.Contains("You never write code", first["system"]!.ToJsonString());
        Assert.Contains("with no model open", first.ToJsonString());
        Assert.Equal(["user", "assistant", "user"], first["messages"]!.AsArray().Select(m => m!["role"]!.GetValue<string>()));
        Assert.Contains(first["tools"]!.AsArray(), t => t!["name"]!.GetValue<string>() == "save_model");
        Assert.DoesNotContain(first["tools"]!.AsArray(), t => t!["name"]!.GetValue<string>() == "save_page");
        // Each request's tokens are the builder's, in the Model Builder.
        Assert.Equal(4, ai.Usage().Requests);

        // The turn log (AI-Build-Quality-Plan step 4): the turn, whole, for administrators.
        var log = host.Services.GetRequiredService<AiTurnLog>();
        var listed = Assert.Single(log.List(project.Id.ToString()));
        Assert.Equal(("Done", "model-builder", "claude-opus-5-5", "Jobs for customers, please.", 3), (listed.Outcome, listed.Where, listed.Model, listed.Prompt, listed.ToolCalls));
        Assert.Equal(("Field Desk", admin.Name), (listed.ProjectName, listed.UserName));
        Assert.True(listed.InputTokens > 0 && listed.Ended is not null);
        var turn = log.Get(listed.Id);
        Assert.Equal(["tool", "result", "tool", "result", "tool", "result", "text"], turn.Steps.Select(s => s.Kind));
        Assert.Equal("save_model", turn.Steps[0].Name);
        Assert.Contains("\"Job\"", turn.Steps[0].Text);
        Assert.Contains("There's no model or dataset named Customer", turn.Steps[1].Text);
        Assert.Equal("I added a Customer and a Job that belongs to one. Build to make the tables.", turn.Steps[^1].Text);
        Assert.Equal((outcome.Commit, turn.Steps[^1].Text), (turn.Commit, turn.Reply));
    }

    [Fact]
    public async Task A_provider_that_fails_mid_turn_saves_nothing()
    {
        using var host = new GearsHost(Edition.Enterprise);
        var admin = await host.ActivateAsync();
        var project = host.Projects.Create(admin, "Field Desk", null, DataSourceProvider.SqlLite);
        var (turns, _) = Turns(host, new FakeAiProvider(new Tool("save_model", Customer),
            // The SDK tries again (twice), so it fails three times.
            new Failure(HttpStatusCode.InternalServerError, "overloaded"), new Failure(HttpStatusCode.InternalServerError, "overloaded"), new Failure(HttpStatusCode.InternalServerError, "overloaded")));

        List<AiEvent> events = [];
        var outcome = await turns.RunAsync(admin, project, new AiTurnRequest(AiReference.Places.ModelBuilder, null, "A customer list."),
            e => { events.Add(e); return Task.CompletedTask; }, TestContext.Current.CancellationToken);

        Assert.Null(outcome.Commit);
        var error = Assert.Single(events, e => e.Type == "error");
        Assert.StartsWith("The provider had a problem.", error.Text);
        Assert.EndsWith("Nothing was saved.", error.Text);
        Assert.DoesNotContain(events, e => e.Type == "saved");
        Assert.False(host.Services.GetRequiredService<ProjectWorkspace>().Exists(project));
        // The log keeps why: the provider's answer, in full, after the step that came before.
        var log = host.Services.GetRequiredService<AiTurnLog>();
        var failed = Assert.Single(log.List(outcome: "failed"));
        Assert.StartsWith("The provider had a problem.", failed.Error);
        Assert.Contains("overloaded", failed.Error);
        Assert.Equal(["tool", "result", "error"], log.Get(failed.Id).Steps.Select(s => s.Kind));
        Assert.Empty(log.List(outcome: "Done"));

        await Assert.ThrowsAsync<GearsException>(() => turns.RunAsync(admin, project, new AiTurnRequest("kitchen", null, "Hi"), _ => Task.CompletedTask));
    }

    [Fact]
    public async Task An_App_Builder_turn_adds_a_page_and_puts_it_in_the_menu_as_one_commit()
    {
        Assert.SkipUnless(Directory.Exists(GearsHost.PackageFeed), "Run build/pack-local.ps1 first.");
        using var host = new GearsHost(Edition.Enterprise);
        var admin = await host.ActivateAsync();
        var project = host.Projects.Create(admin, "Field Desk", null, DataSourceProvider.SqlLite);
        var token = TestContext.Current.CancellationToken;
        // The model is the Model Builder's, saved before.
        var setup = await host.Services.GetRequiredService<AiDrafts>().OpenAsync(project, token);
        AiTools.SaveModel(setup, new AiModel { Name = "Customer", Properties = [new() { Name = "Name", Type = PropertyType.String, Required = true, MaxLength = 100 }] });
        await host.Services.GetRequiredService<AiDrafts>().CommitAsync(setup, admin, token);

        var (turns, _) = Turns(host, new FakeAiProvider(
            new Tool("save_page", """
                { "page": { "name": "Customers", "data": [ { "name": "customers", "model": "Customer", "filters": [] } ],
                  "components": [ { "type": "table", "name": "customersTable", "layout": { "x": 0, "y": 0, "w": 12, "h": 40 }, "props": { "data": { "item": "customers", "pageSize": 25 } } } ] } }
                """),
            new Tool("save_menu", """{ "menu": { "menu": [ { "name": "Customers" } ] } }"""),
            new Text("The Customers page lists them, and it's in the menu.")));
        List<AiEvent> events = [];
        var outcome = await turns.RunAsync(admin, project, new AiTurnRequest(AiReference.Places.AppBuilder, null, "A page of customers in the menu."),
            e => { events.Add(e); return Task.CompletedTask; }, token);

        Assert.Equal([true, true], events.Where(e => e.Type == "result").Select(e => e.Saved));
        Assert.Equal("AI: Add the page Customers, change the menu", Assert.Single(events, e => e.Type == "saved").Text);
        var root = host.Services.GetRequiredService<ProjectWorkspace>().Root(project);
        Assert.True(File.Exists(Path.Combine(root, ".gears", "pages", "Customers.json")));
        Assert.Contains("Customers", File.ReadAllText(Path.Combine(root, ".gears", "navigation.json")));
        Assert.Equal(outcome.Commit, await host.Services.GetRequiredService<ProjectWorkspace>().HeadAsync(project, token));
    }
}
