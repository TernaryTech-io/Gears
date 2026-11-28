using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Ternary.Data;
using Ternary.Gears.Ai;
using Ternary.Gears.Licensing;
using Ternary.Gears.Records;
using Ternary.Gears.Workspaces;
using static Ternary.Gears.Core.Tests.FakeAiProvider;

namespace Ternary.Gears.Core.Tests;

/// <summary>
/// AI-Studio-Plan step 6: planning a new project by chat. The AI proposes a plan with a tool, which
/// comes back as a <c>plan</c> event for the Studio to show; nothing is saved. A plan is told to the
/// scaffold turn as what to build, in the order to build it.
/// </summary>
public class AiPlansTests
{
    private const string Plan = """
        { "plan": { "name": "Field Desk", "description": "Jobs for customers.",
          "models": [ { "name": "Customer", "details": [ "Name, text, required", "Email" ] }, { "name": "Job", "details": [ "Title", "Customer, one Customer", "Status, one JobStatus" ] } ],
          "pickLists": [ { "name": "JobStatus", "details": [ "open", "done" ] } ],
          "pages": [ { "name": "Jobs", "description": "Every job" } ], "workflows": [], "sampleData": true } }
        """;

    [Fact]
    public async Task The_AI_proposes_a_plan_and_nothing_is_saved()
    {
        using var host = new GearsHost(Edition.Enterprise);
        var admin = await host.ActivateAsync();
        var provider = new FakeAiProvider(new Tool("propose_plan", Plan), new Text("Here's a first version: change it here, or tell me."));
        var ai = new GearsAi(host.Services.GetRequiredService<IDataSourceProvider<IGearsRecord, Key>>(), host.Services.GetRequiredService<ISecretProtector>(), provider);
        ai.Save(new AiSettingsInput(true, AiProtocols.Messages, null, "sk-ant-test", "claude-opus-5-5"));

        List<AiEvent> events = [];
        var plan = await new AiPlans(ai, host.Services.GetRequiredService<AiNotes>(), host.Services.GetRequiredService<AiTurnLog>()).TurnAsync(admin, null, "A field desk for jobs and customers.", e => { events.Add(e); return Task.CompletedTask; },
            TestContext.Current.CancellationToken);

        Assert.Equal("Field Desk", plan!.Name);
        Assert.Equal(["Customer", "Job"], plan.Models.Select(m => m.Name));
        var shown = JsonSerializer.Deserialize<AiPlan>(Assert.Single(events, e => e.Type == "plan").Text!, AiSpecs.Json)!;
        Assert.Equal(["open", "done"], shown.PickLists.Single().Details);
        Assert.Equal("Here's a first version: change it here, or tell me.", string.Concat(events.Where(e => e.Type == "text").Select(e => e.Text)));
        Assert.Equal("done", events[^1].Type);
        // The turn log has it, as planning, with its tool call (AI-Build-Quality-Plan step 4); and a turn older than 30 days goes at the next.
        var log = host.Services.GetRequiredService<AiTurnLog>();
        var logged = Assert.Single(log.List());
        Assert.Equal(("plan", "Done", null), (logged.Where, logged.Outcome, logged.ProjectId));
        Assert.Contains(log.Get(logged.Id).Steps, s => s.Kind == "tool" && s.Name == "propose_plan");
        var db = host.Services.GetRequiredService<IDataSourceProvider<IGearsRecord, Key>>();
        db.Insert(new GearsAiTurn { At = DateTime.UtcNow.AddDays(-31), UserId = admin.Id.ToString(), UserName = admin.Name, Where = "plan", Prompt = "Old", Outcome = "Done" });
        Assert.Equal(2, log.List().Count);
        log.Start(admin, null, "plan", null, "New").Finish("Done");
        Assert.DoesNotContain(log.List(), t => t.Prompt == "Old");
        // It plans, with no project: nothing made; its tokens are the builder's, as a scaffold's.
        Assert.Empty(host.Projects.List(admin));
        Assert.Contains("propose_plan", provider.Requests[0].Body["tools"]!.ToJsonString());
        Assert.Contains("with ask_builder", provider.Requests[0].Body["system"]!.ToJsonString());
        Assert.Equal(2, ai.Usage().Requests);
    }

    private const string Questions = """
        { "questions": [
          { "question": "Who approves the reports?", "header": "Approvals", "multiple": false,
            "options": [ { "label": "Each report's manager", "description": "An email field on the report.", "recommended": true }, { "label": "A finance team" } ] },
          { "question": "What should the dashboard show?", "header": "Dashboard", "multiple": true,
            "options": [ { "label": "Totals by status", "recommended": true }, { "label": "Spending by category" }, { "label": "Top submitters" } ] } ] }
        """;

    [Fact]
    public async Task The_planner_asks_as_cards_and_waits_knowing_the_database()
    {
        using var host = new GearsHost(Edition.Enterprise);
        var admin = await host.ActivateAsync();
        // A question with one choice is sent back to fix; then the questions, and the turn stops for the answers.
        var provider = new FakeAiProvider(new Tool("ask_builder", """{ "questions": [ { "question": "Who?", "options": [ { "label": "Me" } ] } ] }"""),
            new Tool("ask_builder", Questions), new Text("This text is never asked for."));
        var ai = new GearsAi(host.Services.GetRequiredService<IDataSourceProvider<IGearsRecord, Key>>(), host.Services.GetRequiredService<ISecretProtector>(), provider);
        ai.Save(new AiSettingsInput(true, AiProtocols.Messages, null, "sk-ant-test", "claude-opus-5-5"));
        var plans = new AiPlans(ai, host.Services.GetRequiredService<AiNotes>(), host.Services.GetRequiredService<AiTurnLog>());

        List<AiEvent> events = [];
        var plan = await plans.TurnAsync(admin, null, "An expense tracker.", e => { events.Add(e); return Task.CompletedTask; }, TestContext.Current.CancellationToken,
            DataSourceProvider.LiteDb);

        Assert.Null(plan);
        var asked = JsonSerializer.Deserialize<List<AiQuestion>>(Assert.Single(events, e => e.Type == "questions").Text!, AiSpecs.Json)!;
        Assert.Equal(["Who approves the reports?", "What should the dashboard show?"], asked.Select(q => q.Question));
        Assert.True(asked[0].Options[0].Recommended);
        Assert.True(asked[1].Multiple);
        // It stopped at the questions: two requests (the refused ask, then the asking), none after.
        Assert.Equal(2, provider.Requests.Count);
        Assert.Contains("2 to 4 choices", provider.Requests[1].Body.ToJsonString());
        // The planner knew the database, and what it can't store.
        var system = provider.Requests[0].Body["system"]!.ToJsonString();
        Assert.Contains("database is LiteDB", system);
        Assert.Contains("not many-to-many", system);
        Assert.Contains("ask_builder", system);
    }

    [Fact]
    public void Each_database_is_told_with_what_it_cant_store()
    {
        Assert.Contains("It stores everything", AiReference.Database(DataSourceProvider.SqlLite));
        Assert.StartsWith("The project's database is PostgreSQL.", AiReference.Database(DataSourceProvider.PgSql));
        Assert.Contains("not many-to-many", AiReference.Database(DataSourceProvider.LiteDb));
        Assert.Contains("can't store relations between records", AiReference.Database(DataSourceProvider.MongoDb));
    }

    [Fact]
    public void A_plan_is_told_as_what_to_build_in_order()
    {
        var plan = JsonSerializer.Deserialize<AiPlan>(JsonDocument.Parse(Plan).RootElement.GetProperty("plan").GetRawText(), AiSpecs.Json)!;
        plan.Models.Add(new AiPlanItem { Name = " " });
        var message = AiPlans.Message(plan);

        Assert.StartsWith("Build this new project, Field Desk, as planned and approved by the builder.", message);
        Assert.Contains("- Job (Title; Customer, one Customer; Status, one JobStatus)", message);
        Assert.Contains("- JobStatus (open; done)", message);
        Assert.Contains("- Jobs: Every job", message);
        Assert.DoesNotContain("Workflows:", message);
        Assert.Contains("Sample data: yes.", message);
        Assert.True(message.IndexOf("Pick lists", StringComparison.Ordinal) < message.IndexOf("Models:", StringComparison.Ordinal));
        Assert.Contains("Run check_project at the end", message);
        plan.SampleData = false;
        Assert.Contains("Sample data: no.", AiPlans.Message(plan));
    }
}
