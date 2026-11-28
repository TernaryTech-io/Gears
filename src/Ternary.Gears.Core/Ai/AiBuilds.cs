using System.Collections.Concurrent;
using System.Text;
using System.Text.Json;
using Ternary.Data;
using Ternary.Gears.Modeling;
using Ternary.Gears.Records;

namespace Ternary.Gears.Ai;

/// <summary>
/// A step of a staged build: what it makes, what the AI is told to do, and how it went.
/// <see cref="State"/> is Pending, Running, Done, Failed, Stopped (cut short) or Skipped.
/// </summary>
public sealed class AiBuildStep
{
    public string Id { get; set; } = "";
    /// <summary>models, samples, page, dashboard, menu, workflow or check.</summary>
    public string Kind { get; set; } = "";
    public string Title { get; set; } = "";
    public string Instructions { get; set; } = "";
    public string State { get; set; } = "Pending";
    /// <summary>What the AI said it did.</summary>
    public string? Summary { get; set; }
    public string? Error { get; set; }
    public string? Commit { get; set; }
    /// <summary>Its turn in the turn log.</summary>
    public string? TurnId { get; set; }
}

/// <summary>A staged build, as the Studio shows it: its steps, and where it is (Running, Paused, Building, Done).</summary>
public sealed record AiBuildView(string Id, string ProjectId, string Name, string State, IReadOnlyList<AiBuildStep> Steps, DateTime Created, string? BuildRun);

/// <summary>What to do with a paused build: carry on, run a step again, skip it, or run it with new instructions.</summary>
public sealed record AiBuildAction(string Action, string? Step = null, string? Instructions = null);

/// <summary>
/// The staged build (AI-Build-Quality-Plan step 6): a new project's approved plan, kept in the Gears
/// database (<c>gears_ai_builds</c>) and built step by step, in a fixed order: the pick lists and
/// models, the sample data, each page (the dashboards last), the menu, each workflow, and a last
/// check. Each step is its own AI turn (with the plan, the project as it is, and its own
/// instructions) and its own change. A step that fails (or is cut short) pauses the build, the
/// steps before it saved; it can be run again, skipped, or run with changed instructions, and the
/// build carries on, now or later. When every step is through, Gears builds the project.
/// </summary>
public sealed class AiBuilds(IDataSourceProvider<IGearsRecord, Key> db, AiTurns turns, AiNotes notes, ModelService models)
{
    /// <summary>The most tool calls a step makes.</summary>
    public const int StepRounds = 60;

    private static readonly ConcurrentDictionary<string, byte> Running = new();

    /// <summary>The steps a plan is built in.</summary>
    public static List<AiBuildStep> StepsOf(AiPlan plan)
    {
        List<AiBuildStep> steps = [];
        void Add(string kind, string title, string instructions) => steps.Add(new() { Id = $"s{steps.Count + 1}", Kind = kind, Title = title, Instructions = instructions });
        static string Said(AiPlanItem item) => item.Name.Trim() + (string.IsNullOrWhiteSpace(item.Description) ? "" : $": {item.Description.Trim()}")
            + (item.Details.Count > 0 ? $" ({string.Join("; ", item.Details.Where(d => !string.IsNullOrWhiteSpace(d)).Select(d => d.Trim()))})" : "");
        static bool Named(AiPlanItem item) => !string.IsNullOrWhiteSpace(item.Name);

        var modelNames = plan.Models.Where(Named).Select(m => m.Name.Trim()).ToList();
        if (plan.Models.Any(Named) || plan.PickLists.Any(Named))
            Add("models", "The pick lists and models",
                "Make the pick lists (datasets) and the models, with their fields and relations as planned: the ones others link to first. "
                + "Use describe models, relations and datasets first.");
        if (plan.SampleData && modelNames.Count > 0)
            Add("samples", "The sample data",
                $"Add realistic sample data for each model ({string.Join(", ", modelNames)}): a handful to a couple of dozen records each, linked, "
                + "varied, with dates around today; the models others link to first. Use describe samples first.");
        static bool Dashboard(AiPlanItem page) => page.Name.Contains("dashboard", StringComparison.OrdinalIgnoreCase)
            || (page.Description ?? "").Contains("dashboard", StringComparison.OrdinalIgnoreCase);
        foreach (var page in plan.Pages.Where(p => Named(p) && !Dashboard(p)))
            Add("page", $"The page {page.Name.Trim()}",
                $"Make the page {Said(page)}. Follow describe design: a list page lists its records in a titled container and opens a record's page "
                + "(with goTo, once that page is there); a record's page places its model's details module, with its related records in tabs. "
                + "Fix every design warning save_page gives back.");
        foreach (var page in plan.Pages.Where(p => Named(p) && Dashboard(p)))
            Add("dashboard", $"The dashboard {page.Name.Trim()}",
                $"Make the dashboard {Said(page)}, following describe design's dashboard recipe and example: a row of cards, rows of titled charts, "
                + "a table of what needs attention. Filter datasets by their values. Fix every design warning save_page gives back.");
        if (plan.Pages.Any(Named))
            Add("menu", "The menu",
                "Make the menu: every page in it, in the plan's order (a dashboard first), and the pages that show one record hidden. "
                + "Then make sure each list page opens its records' page where there is one.");
        foreach (var workflow in plan.Workflows.Where(Named))
            Add("workflow", $"The workflow {workflow.Name.Trim()}",
                $"Make the workflow {Said(workflow)}. Use describe workflows and the nodes it needs first; a page's button that starts it uses runAutomation.");
        Add("check", "A last check",
            "Run check_project and fix what it finds. Then read each page (get_page) and fix what's plain or wrong: charts and lists in titled containers, "
            + "relations shown by name, record pages with their model's modules. Say in a few lines what the project has.");
        return steps;
    }

    /// <summary>What the AI is told for a step: the plan, where the build is, and the step itself.</summary>
    public static string Prompt(AiPlan plan, IReadOnlyList<AiBuildStep> steps, AiBuildStep step)
    {
        var text = new StringBuilder();
        var at = steps.ToList().IndexOf(step) + 1;
        text.Append("You're building the new project ").Append(plan.Name.Trim()).Append(" step by step, from the plan the builder approved (below). ")
            .Append("This is step ").Append(at).Append(" of ").Append(steps.Count).Append(": ").Append(step.Title).AppendLine(".");
        text.AppendLine(step.Instructions);
        text.AppendLine("Do only this step, with Gears' tools: read the project first (gears_overview), as the steps before have made it; the later steps come after. "
            + "When it's done, say in a sentence or two what you made.");
        var before = steps.TakeWhile(s => s != step).Where(s => s.State is "Done" or "Skipped").ToList();
        if (before.Count > 0)
        {
            text.AppendLine().AppendLine("Done so far:");
            foreach (var done in before)
                text.Append("- ").Append(done.Title).Append(done.State == "Skipped" ? ": skipped by the builder" : done.Summary is { Length: > 0 } s ? $": {First(s)}" : "").AppendLine();
        }
        text.AppendLine().AppendLine("The plan:").Append(AiPlans.Describe(plan));
        return text.ToString();
    }

    private static string First(string summary)
    {
        var line = summary.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).FirstOrDefault() ?? "";
        return line.Length > 200 ? line[..200] + "…" : line;
    }

    /// <summary>Keeps a new project's plan as a staged build, its steps pending, and notes what the project is for.</summary>
    public AiBuildView Start(GearsUser user, GearsProject project, AiPlan plan)
    {
        var record = db.Insert(new GearsAiBuild
        {
            ProjectId = project.Id.ToString(), UserId = user.Id.ToString(), Name = plan.Name.Trim(), Plan = JsonSerializer.Serialize(plan, AiSpecs.Json),
            Steps = JsonSerializer.Serialize(StepsOf(plan), AiSpecs.Json), State = "Running", Created = DateTime.UtcNow, Updated = DateTime.UtcNow
        });
        // Later chats know what the project is for.
        if (!string.IsNullOrWhiteSpace(plan.Description))
            notes.Add(user, project, $"What {plan.Name.Trim()} is for, as planned: {plan.Description.Trim()}");
        return View(record);
    }

    /// <summary>The project's latest staged build, if it has one.</summary>
    public AiBuildView? Latest(GearsProject project)
    {
        var id = project.Id.ToString();
        return db.Find<GearsAiBuild>(q => q.Where(b => b.ProjectId == id).ToList()).OrderByDescending(b => b.Created).Select(View).FirstOrDefault();
    }

    /// <summary>
    /// Runs the build's pending steps in order, after <paramref name="action"/> (none to start or
    /// carry on), telling <paramref name="emit"/> each step's state (<c>step</c>) and its turn's
    /// events as they come; then, with every step through, Gears builds the project (<c>build</c>)
    /// when <paramref name="build"/>. A failed step pauses it.
    /// </summary>
    /// <exception cref="GearsException">There's no such build, a step isn't one of it, or it's running already.</exception>
    public async Task<AiBuildView> RunAsync(GearsUser user, GearsProject project, string buildId, AiBuildAction? action, Func<AiEvent, Task> emit, bool build = true,
        CancellationToken token = default)
    {
        var record = Find(project, buildId);
        if (!Running.TryAdd(record.Id.ToString(), 0))
            throw new GearsException(GearsError.Conflict, "This build is running already.");
        try
        {
            var plan = JsonSerializer.Deserialize<AiPlan>(record.Plan, AiSpecs.Json)!;
            var steps = JsonSerializer.Deserialize<List<AiBuildStep>>(record.Steps, AiSpecs.Json)!;
            Apply(steps, action);
            record.State = "Running";
            Save(record, steps);
            Task Tell(AiBuildStep step) => emit(new AiEvent("step", JsonSerializer.Serialize(step, AiSpecs.Json)));

            foreach (var step in steps.Where(s => s.State is "Pending"))
            {
                step.State = "Running";
                step.Error = null;
                Save(record, steps);
                await Tell(step);
                AiTurnOutcome outcome;
                try
                {
                    outcome = await turns.RunAsync(user, project, new AiTurnRequest(AiReference.Places.Scaffold, null, Prompt(plan, steps, step),
                        $"A staged build of the new project, step {steps.IndexOf(step) + 1} of {steps.Count}.", StepRounds),
                        e => e.Type == "done" ? Task.CompletedTask : emit(e), token);
                }
                catch (OperationCanceledException)
                {
                    // Cut short (the page went away): it's run again on carrying on.
                    step.State = "Stopped";
                    step.Error = "It was stopped before it finished; nothing of this step was saved.";
                    record.State = "Paused";
                    Save(record, steps);
                    throw;
                }
                catch (GearsException e)
                {
                    outcome = new("", null, [], e.Message);
                }
                step.TurnId = outcome.TurnId;
                step.Summary = outcome.Reply.Trim() is { Length: > 0 } reply ? AiTurnLog.Cut(reply, 2000) : null;
                step.Commit = outcome.Commit ?? step.Commit;
                if (outcome.Error is { } error)
                {
                    step.State = "Failed";
                    step.Error = error;
                    record.State = "Paused";
                    Save(record, steps);
                    await Tell(step);
                    return View(record);
                }
                step.State = "Done";
                Save(record, steps);
                await Tell(step);
            }

            // Every step through: Gears builds it (its tables and sample data), as asked.
            if (build && steps.Any(s => s.Commit is not null))
            {
                record.State = "Building";
                Save(record, steps);
                var built = await models.BuildDevelopmentAsync(project, user, confirmed: true, token);
                if (built.Run is { } run)
                {
                    record.BuildRun = run.Id.ToString();
                    await emit(new AiEvent("build", record.BuildRun));
                }
            }
            record.State = "Done";
            Save(record, steps);
            return View(record);
        }
        finally
        {
            Running.TryRemove(record.Id.ToString(), out _);
        }
    }

    /// <summary>A paused build's next move: retry, skip, or change a failed (or stopped) step; continue runs what's pending (a stopped step again).</summary>
    private static void Apply(List<AiBuildStep> steps, AiBuildAction? action)
    {
        foreach (var stopped in steps.Where(s => s.State is "Running" or "Stopped"))
            stopped.State = "Pending";
        if (action is null or { Action: "continue" })
            return;
        var step = steps.FirstOrDefault(s => s.Id == action.Step) ?? throw new GearsException(GearsError.NotFound, "There's no such step in this build.");
        if (step.State is "Done" && action.Action != "change")
            throw new GearsException(GearsError.Validation, $"{step.Title} is done already.");
        switch (action.Action)
        {
            case "retry":
                step.State = "Pending";
                break;
            case "skip":
                step.State = "Skipped";
                step.Error = null;
                break;
            case "change":
                if (string.IsNullOrWhiteSpace(action.Instructions))
                    throw new GearsException(GearsError.Validation, "Say what the step should do.");
                step.Instructions = action.Instructions.Trim();
                step.State = "Pending";
                break;
            default:
                throw new GearsException(GearsError.Validation, $"There's no action {action.Action}: continue, retry, skip or change.");
        }
    }

    private GearsAiBuild Find(GearsProject project, string id)
    {
        var projectId = project.Id.ToString();
        return db.Find<GearsAiBuild>(q => q.Where(b => b.ProjectId == projectId).ToList()).FirstOrDefault(b => b.Id.ToString() == id)
            ?? throw new GearsException(GearsError.NotFound, "There's no such build.");
    }

    private void Save(GearsAiBuild record, List<AiBuildStep> steps)
    {
        record.Steps = JsonSerializer.Serialize(steps, AiSpecs.Json);
        record.Updated = DateTime.UtcNow;
        db.Update(record);
    }

    private static AiBuildView View(GearsAiBuild record)
        => new(record.Id.ToString(), record.ProjectId, record.Name, record.State, JsonSerializer.Deserialize<List<AiBuildStep>>(record.Steps, AiSpecs.Json) ?? [],
            record.Created, record.BuildRun);
}
