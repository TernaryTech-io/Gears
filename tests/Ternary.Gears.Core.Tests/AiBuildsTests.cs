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
/// AI-Build-Quality-Plan step 6: the staged build. A plan becomes steps in a fixed order; each step
/// is its own turn and change; a step that fails pauses the build with the steps before it saved,
/// and it carries on once the step is retried, skipped or changed.
/// </summary>
public class AiBuildsTests
{
    private static AiPlan Plan(bool samples = false, params string[] pages) => new()
    {
        Name = "Field Desk", Description = "Jobs for customers.",
        Models = [new() { Name = "Customer", Details = ["Name, text, required"] }],
        PickLists = [],
        Pages = [.. pages.Select(p => new AiPlanItem { Name = p, Description = p == "Dashboard" ? "Totals at a glance" : "Every customer" })],
        Workflows = [new() { Name = "Welcome email", Description = "Emails a new customer." }],
        SampleData = samples
    };

    [Fact]
    public void A_plan_is_built_in_steps_in_order_the_dashboards_after_the_pages()
    {
        var steps = AiBuilds.StepsOf(Plan(true, "Dashboard", "Customers"));
        Assert.Equal(["models", "samples", "page", "dashboard", "menu", "workflow", "check"], steps.Select(s => s.Kind));
        Assert.Equal(["The pick lists and models", "The sample data", "The page Customers", "The dashboard Dashboard", "The menu", "The workflow Welcome email", "A last check"],
            steps.Select(s => s.Title));
        Assert.All(steps, s => Assert.Equal("Pending", s.State));
        Assert.Contains("describe design", steps[3].Instructions);

        // A step is told the plan, where the build is, and what's done so far.
        steps[0].State = "Done";
        steps[0].Summary = "Made Customer.\nIt has a name.";
        steps[1].State = "Skipped";
        var prompt = AiBuilds.Prompt(Plan(true, "Dashboard", "Customers"), steps, steps[2]);
        Assert.Contains("This is step 3 of 7: The page Customers.", prompt);
        Assert.Contains("- The pick lists and models: Made Customer.", prompt);
        Assert.Contains("- The sample data: skipped by the builder", prompt);
        Assert.Contains("Do only this step", prompt);
        Assert.Contains("Customer (Name, text, required)", prompt);
    }

    [Fact]
    public async Task A_failed_step_pauses_the_build_and_it_carries_on_once_changed()
    {
        Assert.SkipUnless(Directory.Exists(GearsHost.PackageFeed), "Run build/pack-local.ps1 first.");
        using var host = new GearsHost(Edition.Enterprise);
        var admin = await host.ActivateAsync();
        var project = host.Projects.Create(admin, "Field Desk", null, DataSourceProvider.SqlLite);
        var token = TestContext.Current.CancellationToken;
        // Step 1 saves the model; step 2's provider fails (the SDK tries three times).
        var provider = new FakeAiProvider(
            new Tool("save_model", """{ "model": { "name": "Customer", "properties": [ { "name": "Name", "type": "String", "required": true, "maxLength": 100 } ] } }"""),
            new Text("Made the Customer model."),
            new Failure(HttpStatusCode.InternalServerError, "overloaded"), new Failure(HttpStatusCode.InternalServerError, "overloaded"), new Failure(HttpStatusCode.InternalServerError, "overloaded"));
        var ai = new GearsAi(host.Services.GetRequiredService<IDataSourceProvider<IGearsRecord, Key>>(), host.Services.GetRequiredService<ISecretProtector>(), provider);
        ai.Save(new AiSettingsInput(true, AiProtocols.Messages, null, "sk-ant-test", "claude-opus-5-5"));
        var turns = new AiTurns(ai, host.Services.GetRequiredService<AiDrafts>(), host.Services.GetRequiredService<AiToolset>(), host.Services.GetRequiredService<AiNotes>(),
            host.Services.GetRequiredService<AiTurnLog>());
        var notes = host.Services.GetRequiredService<AiNotes>();
        var builds = new AiBuilds(host.Services.GetRequiredService<IDataSourceProvider<IGearsRecord, Key>>(), turns, notes, host.Services.GetRequiredService<ModelService>());

        var started = builds.Start(admin, project, Plan(false, "Customers"));
        Assert.Equal(["models", "page", "menu", "workflow", "check"], started.Steps.Select(s => s.Kind));
        Assert.Contains(notes.Of(project), n => n.Text.Contains("Jobs for customers.", StringComparison.Ordinal));

        List<AiEvent> events = [];
        Task Emit(AiEvent e) { events.Add(e); return Task.CompletedTask; }
        var paused = await builds.RunAsync(admin, project, started.Id, null, Emit, build: false, token);

        // Step 1 is its own change; step 2 failed, and the build waits.
        Assert.Equal("Paused", paused.State);
        Assert.Equal(["Done", "Failed", "Pending", "Pending", "Pending"], paused.Steps.Select(s => s.State));
        var workspace = host.Services.GetRequiredService<ProjectWorkspace>();
        Assert.Equal(paused.Steps[0].Commit, await workspace.HeadAsync(project, token));
        Assert.Equal("Made the Customer model.", paused.Steps[0].Summary);
        Assert.StartsWith("The provider had a problem.", paused.Steps[1].Error);
        Assert.NotNull(paused.Steps[1].TurnId);
        Assert.Equal(["Running", "Done", "Running", "Failed"],
            events.Where(e => e.Type == "step").Select(e => System.Text.Json.JsonSerializer.Deserialize<AiBuildStep>(e.Text!, AiSpecs.Json)!.State));
        Assert.Contains("step 1 of 5: The pick lists and models", provider.Requests[0].Body.ToJsonString());
        Assert.Equal("Paused", builds.Latest(project)!.State);

        // Changed, step 2 runs with its new instructions; the rest follow, and it's done.
        provider.Then(new Text("Made a plain list of customers."), new Text("Put Customers in the menu."), new Text("Nothing to automate yet."), new Text("All checked."));
        var done = await builds.RunAsync(admin, project, started.Id, new AiBuildAction("change", started.Steps[1].Id, "Make a plain list of customers."), Emit, build: false, token);
        Assert.Equal("Done", done.State);
        Assert.Equal(["Done", "Done", "Done", "Done", "Done"], done.Steps.Select(s => s.State));
        Assert.Equal("Make a plain list of customers.", done.Steps[1].Instructions);
        var stepTwo = provider.Requests.Select(r => r.Body.ToJsonString()).Last(b => b.Contains("step 2 of 5", StringComparison.Ordinal));
        Assert.Contains("Make a plain list of customers.", stepTwo);
        Assert.Contains("- The pick lists and models: Made the Customer model.", stepTwo);

        // Nothing left: carrying on changes nothing; a step that's done can't be skipped.
        await Assert.ThrowsAsync<GearsException>(() => builds.RunAsync(admin, project, started.Id, new AiBuildAction("skip", started.Steps[0].Id), Emit, build: false, token));
        await Assert.ThrowsAsync<GearsException>(() => builds.RunAsync(admin, project, "nothing", null, Emit, build: false, token));
    }
}
