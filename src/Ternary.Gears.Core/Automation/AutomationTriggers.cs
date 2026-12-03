using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Logging;
using Ternary.Data;
using Ternary.Gears.Hosting;
using Ternary.Gears.Pipelines;
using Ternary.Gears.Pipelines.Standard;
using Ternary.Gears.Records;
using Ternary.Gears.Workspaces;

namespace Ternary.Gears.Automation;

/// <summary>A Schedule trigger in an environment: what it says, when it fires next, and how it went last.</summary>
public sealed record ScheduleInfo(string Kind, string Automation, string NodeId, string? NodeName, string Description, string? Problem,
    IReadOnlyList<DateTime> Next, DateTime? LastFired, string? LastResult, bool Missed);

/// <summary>An environment's schedules, and whether they fire there (decision 41).</summary>
public sealed record ScheduleSet(bool On, IReadOnlyList<ScheduleInfo> Schedules);

/// <summary>An automation a page can run (decision 42): its kind, name, Page action trigger, and who may run it (decision 43).</summary>
public sealed record PageActionInfo(string Kind, string Automation, string NodeId, ProjectRole Role);

/// <summary>A page's "Run automation" action: the automation, the rows it passes, other values, and the rows' model.</summary>
public sealed record PageActionRequest(string Kind, string Name, JsonArray? Rows, JsonObject? Values, string? Model);

/// <summary>
/// What a page action started: a workflow's run with its result (a Respond node's body, or the
/// last step's first item), or a pipeline's run with an item per row.
/// </summary>
public sealed record PageActionResult(string Kind, string? RunId, string Status, JsonNode? Result, string? Error, int Items);

/// <summary>
/// An automation the File Explorer can run (File-Storage-Plan S8 step 5): its kind, name and
/// Explorer action trigger, what the menu calls it, who may run it, and what it takes.
/// </summary>
public sealed record ExplorerActionInfo(string Kind, string Automation, string NodeId, string Label, ProjectRole Role, ExplorerActionTakes Takes,
    IReadOnlyList<string> FileTypes);

/// <summary>One run an Explorer action started: a workflow's (one per item) or a pipeline's (one for them all).</summary>
public sealed record ExplorerActionRun(string? RunId, string Status, string? Error, int Items, string? Item);

/// <summary>What an Explorer action started.</summary>
public sealed record ExplorerActionResult(string Kind, string Automation, IReadOnlyList<ExplorerActionRun> Runs);

/// <summary>
/// The triggers the Gears server fires (A5 step 5): Schedule triggers in every environment whose
/// Schedules are on (decisions 36, 41), and Page action triggers, from an app's "Run automation"
/// action (decisions 42, 43). A workflow runs on the server; a pipeline starts in the environment's
/// running Worker, and when it isn't running a schedule misses its time, which is kept.
/// </summary>
public sealed class AutomationTriggers(PipelineService pipelines, WorkflowService workflows, WorkflowRunner runner, AppHostManager hosts,
    EnvironmentService environments, PipelineRuns runs, IDataSourceProvider<IGearsRecord, Key> db, ILogger<AutomationTriggers> log)
{
    /// <summary>A time missed by longer than this (the server was stopped) isn't made up: it's kept as missed.</summary>
    public static readonly TimeSpan Grace = TimeSpan.FromMinutes(5);

    private const string Pipeline = "pipeline", Workflow = "workflow";
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private readonly Lock _states = new();

    private sealed record Trigger(string Kind, PipelineDefinition Definition, NodeDefinition Node);

    /// <summary>The environment's pipelines' and workflows' trigger nodes of a type; none when it has none yet.</summary>
    private async Task<IReadOnlyList<Trigger>> TriggersAsync(GearsProject project, EnvironmentSlug environment, string type, CancellationToken token)
    {
        List<Trigger> found = [];
        foreach (var (kind, files) in new (string, AutomationFiles)[] { (Pipeline, pipelines), (Workflow, workflows) })
        {
            IReadOnlyList<PipelineDefinition> definitions;
            try
            {
                // Read from git, without the project's lock: the scheduler runs every 20 seconds, and mustn't hold up a build or a Worker's start.
                definitions = await files.CommittedDefinitionsAsync(project, environment, token);
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                // Not built there yet, no repository, or no commit yet.
                continue;
            }
            found.AddRange(definitions.SelectMany(d => d.Nodes.Where(n => string.Equals(n.Type, type, StringComparison.OrdinalIgnoreCase))
                .Select(n => new Trigger(kind, d, n))));
        }
        return found;
    }

    private static ScheduleSettings ScheduleOf(NodeDefinition node)
        => (ScheduleSettings)NodeTypeRegistry.ReadSettings(NodeHost.Standard.Find("ScheduleTrigger")!, node.Settings)!;

    // ---- Schedules ----

    /// <summary>The environment's schedules: each one's next times and last result.</summary>
    public async Task<ScheduleSet> SchedulesAsync(GearsProject project, EnvironmentSlug environment, CancellationToken token = default)
    {
        var states = States(project, environment);
        var now = DateTime.UtcNow;
        List<ScheduleInfo> list = [];
        foreach (var t in await TriggersAsync(project, environment, "ScheduleTrigger", token))
        {
            var settings = ScheduleOf(t.Node);
            List<DateTime> next = [];
            for (var at = Schedules.Next(settings, now); at is { } a && next.Count < 3; at = Schedules.Next(settings, a))
                next.Add(a);
            var state = states.FirstOrDefault(s => Same(s, t));
            list.Add(new ScheduleInfo(t.Kind, t.Definition.Name, t.Node.Id, t.Node.Name, Schedules.Describe(settings), Schedules.Problem(settings), next,
                Utc(state?.LastFired), state?.LastResult, state?.Missed == true));
        }
        return new ScheduleSet(environments.SchedulesOn(project, environment),
            [.. list.OrderBy(s => s.Kind).ThenBy(s => s.Automation, StringComparer.OrdinalIgnoreCase).ThenBy(s => s.NodeId, StringComparer.Ordinal)]);
    }

    /// <summary>
    /// Fires every schedule that's due, in every project and environment whose Schedules are on.
    /// A schedule seen for the first time starts counting from now. Each firing runs apart, so one
    /// slow workflow doesn't hold the rest.
    /// </summary>
    public async Task TickAsync(DateTime now, CancellationToken token = default)
    {
        foreach (var project in db.Find<GearsProject>(q => q.ToList()))
            foreach (var info in environments.List(project))
            {
                if (token.IsCancellationRequested)
                    return;
                if (!info.SchedulesOn || (!info.Slug.IsDevelopment && info.AppliedCommit is null))
                    continue;
                try
                {
                    await TickAsync(project, info.Slug, now, token);
                }
                catch (Exception e) when (e is not OperationCanceledException)
                {
                    log.LogWarning(e, "The schedules of {Project} ({Environment}) couldn't be checked.", project.Slug, info.Slug.Value);
                }
            }
    }

    private async Task TickAsync(GearsProject project, EnvironmentSlug environment, DateTime now, CancellationToken token)
    {
        var triggers = await TriggersAsync(project, environment, "ScheduleTrigger", token);
        if (triggers.Count == 0)
            return;
        var states = States(project, environment);
        foreach (var t in triggers)
        {
            var state = states.FirstOrDefault(s => Same(s, t));
            if (state is null)
            {
                // New: it counts from now.
                db.Insert(new GearsScheduleState
                {
                    ProjectId = project.Id, Environment = environment.Value, Kind = t.Kind, Automation = t.Definition.Name, NodeId = t.Node.Id, LastDue = now
                });
                continue;
            }
            var settings = ScheduleOf(t.Node);
            if (Schedules.Next(settings, Utc(state.LastDue)) is not { } due || due > now)
                continue;
            state.LastDue = now;
            if (now - due > Grace)
            {
                Missed(state, $"Missed {due:yyyy-MM-dd HH:mm} UTC: the Gears server wasn't running.");
                continue;
            }
            Save(state);
            _ = Task.Run(async () =>
            {
                var (_, result, missed) = await FireAsync(project, environment, t, due, null, CancellationToken.None);
                lock (_states)
                {
                    state.LastFired = missed ? state.LastFired : DateTime.UtcNow;
                    state.LastResult = result;
                    state.Missed = missed;
                    db.Update(state);
                }
            }, CancellationToken.None);
        }
    }

    /// <summary>Runs a scheduled automation now, by hand, as its schedule would.</summary>
    /// <exception cref="GearsException">There's no such schedule there.</exception>
    public async Task<string> RunNowAsync(GearsProject project, EnvironmentSlug environment, string kind, string automation, string nodeId, GearsUser user,
        CancellationToken token = default)
    {
        var t = (await TriggersAsync(project, environment, "ScheduleTrigger", token))
            .FirstOrDefault(x => x.Kind == kind && string.Equals(x.Definition.Name, automation, StringComparison.OrdinalIgnoreCase) && x.Node.Id == nodeId)
            ?? throw new GearsException(GearsError.NotFound, $"There's no schedule {nodeId} in the {kind} {automation} here.");
        var now = DateTime.UtcNow;
        var (_, result, missed) = await FireAsync(project, environment, t, now, user, token);
        if (missed)
            throw new GearsException(GearsError.Conflict, result);
        // Its last run, as the Schedules list shows it; its schedule still counts from its own last time.
        lock (_states)
        {
            if (States(project, environment).FirstOrDefault(s => Same(s, t)) is { } state)
            {
                state.LastFired = now;
                state.LastResult = $"{result} By hand.";
                state.Missed = false;
                db.Update(state);
            }
            else
                db.Insert(new GearsScheduleState
                {
                    ProjectId = project.Id, Environment = environment.Value, Kind = t.Kind, Automation = t.Definition.Name, NodeId = t.Node.Id,
                    LastDue = now, LastFired = now, LastResult = $"{result} By hand."
                });
        }
        return result;
    }

    /// <summary>Starts a scheduled run: the run's id, what to show, and whether it missed (the Worker wasn't running).</summary>
    private async Task<(string? RunId, string Result, bool Missed)> FireAsync(GearsProject project, EnvironmentSlug environment, Trigger t, DateTime due,
        GearsUser? user, CancellationToken token)
    {
        var values = new JsonObject { ["scheduledFor"] = due.ToString("O") };
        var by = user is null ? "Schedule" : string.IsNullOrWhiteSpace(user.Name) ? user.Email : user.Name;
        try
        {
            if (t.Kind == Workflow)
            {
                var run = await runner.RunAsync(project, environment, user, t.Definition, values, "Schedule", t.Node.Id, null, token);
                return (run.Id, run.Status == "Failed" ? $"Run {Short(run.Id)} failed: {run.Error}" : $"Run {Short(run.Id)} {run.Status.ToLowerInvariant()}.", false);
            }
            var started = await hosts.WorkerCommandAsync(project, environment,
                ["start", t.Definition.Name, "--node", t.Node.Id, "--values", values.ToJsonString(), "--by", user?.Id.ToString() ?? "schedule"], token);
            if (started.TryGetProperty("runId", out var id) && Guid.TryParse(id.GetString(), out var runId))
            {
                runs.Record(project, environment, runId, t.Definition.Name, "Started", t.Node.Id, 1, user is null ? "By its schedule" : "By hand, as its schedule would", by);
                return (runId.ToString(), $"Started run {Short(runId.ToString())}.", false);
            }
            var error = started.TryGetProperty("error", out var e) ? e.GetString() : null;
            return (null, $"Missed {due:yyyy-MM-dd HH:mm} UTC: {error ?? "the Worker didn't start it."}", true);
        }
        catch (GearsException e)
        {
            log.LogWarning("The schedule {Node} of the {Kind} {Automation} in {Project} ({Environment}) missed {Due}: {Reason}", t.Node.Id, t.Kind,
                t.Definition.Name, project.Slug, environment.Value, due, e.Message);
            return (null, $"Missed {due:yyyy-MM-dd HH:mm} UTC: {e.Message}", true);
        }
    }

    private void Missed(GearsScheduleState state, string why)
    {
        state.LastResult = why;
        state.Missed = true;
        Save(state);
        log.LogWarning("{Why} ({Kind} {Automation}, {Node})", why, state.Kind, state.Automation, state.NodeId);
    }

    private void Save(GearsScheduleState state)
    {
        lock (_states)
            db.Update(state);
    }

    private List<GearsScheduleState> States(GearsProject project, EnvironmentSlug environment)
        => [.. db.Find<GearsScheduleState>(q => q.ToList()).Where(s => s.ProjectId == project.Id && s.Environment == environment.Value)];

    private static bool Same(GearsScheduleState s, Trigger t)
        => s.Kind == t.Kind && string.Equals(s.Automation, t.Definition.Name, StringComparison.OrdinalIgnoreCase) && s.NodeId == t.Node.Id;

    private static DateTime Utc(DateTime value) => DateTime.SpecifyKind(value, DateTimeKind.Utc);
    private static DateTime? Utc(DateTime? value) => value is { } v ? Utc(v) : null;
    private static string Short(string id) => id.Length > 8 ? id[..8] : id;

    // ---- Explorer actions (File-Storage-Plan S8 step 5) ----

    /// <summary>The most items one Explorer action runs a workflow on (a run each).</summary>
    public const int MaxExplorerItems = 100;

    /// <summary>The environment's automations the File Explorer can run, those the role may.</summary>
    public async Task<IReadOnlyList<ExplorerActionInfo>> ExplorerActionsAsync(GearsProject project, EnvironmentSlug environment, ProjectRole role,
        CancellationToken token = default)
        => [.. (await TriggersAsync(project, environment, "ExplorerActionTrigger", token))
            .GroupBy(t => (t.Kind, t.Definition.Name)).Select(g => g.First())
            .Select(t => (t, s: ExplorerSettings(t.Node)))
            .Where(x => role >= x.s.Role)
            .Select(x => new ExplorerActionInfo(x.t.Kind, x.t.Definition.Name, x.t.Node.Id, string.IsNullOrWhiteSpace(x.s.Label) ? x.t.Definition.Name : x.s.Label.Trim(),
                x.s.Role, x.s.Taking, x.s.Type is { } type ? [type] : []))
            .OrderBy(a => a.Label, StringComparer.OrdinalIgnoreCase)];

    private static ExplorerActionSettings ExplorerSettings(NodeDefinition node)
        => (ExplorerActionSettings)NodeTypeRegistry.ReadSettings(NodeHost.Standard.Find("ExplorerActionTrigger")!, node.Settings)!;

    /// <summary>
    /// Runs an automation from the File Explorer on the items chosen (each a <c>file</c> or a
    /// <c>folder</c>, as the caller may see it), if the caller's role is at least its trigger's and
    /// the items are what it takes: a workflow once per item, on the server; a pipeline in the
    /// running Worker, an item per one.
    /// </summary>
    /// <exception cref="GearsException">There's no such automation with an Explorer action trigger, the caller may not run it, an item isn't what it takes, or it can't start.</exception>
    public async Task<ExplorerActionResult> RunExplorerActionAsync(GearsProject project, EnvironmentSlug environment, ProjectRole role, GearsUser user,
        string? kind, string? name, IReadOnlyList<JsonObject> items, CancellationToken token = default)
    {
        kind = kind?.Trim().ToLowerInvariant();
        if (kind is not (Pipeline or Workflow))
            throw new GearsException(GearsError.Validation, "Say whether it's a pipeline or a workflow.");
        var t = (await TriggersAsync(project, environment, "ExplorerActionTrigger", token))
            .FirstOrDefault(x => x.Kind == kind && string.Equals(x.Definition.Name, name, StringComparison.OrdinalIgnoreCase))
            ?? throw new GearsException(GearsError.NotFound, $"There's no {kind} {name} with an Explorer action trigger in {environments.Info(project, environment).Name}.");
        var settings = ExplorerSettings(t.Node);
        if (role < settings.Role)
            throw new GearsException(GearsError.Forbidden, $"Only a {settings.Role} or above may run {t.Definition.Name}.");
        if (items.Count == 0)
            throw new GearsException(GearsError.Validation, "Choose the files or folders to run it on.");
        if (kind == Workflow && items.Count > MaxExplorerItems)
            throw new GearsException(GearsError.Validation, $"A workflow runs on at most {MaxExplorerItems} items at once.");
        // Either and a list of types, from before Trigger-Models-Plan step 2, are Files and the first type.
        var types = settings.Type is { } only ? new List<string> { only } : [];
        foreach (var item in items)
        {
            var file = item["file"] as JsonObject;
            var label = (file ?? item["folder"] as JsonObject)?["name"]?.GetValue<string>() ?? "An item";
            if (file is null && settings.Taking == ExplorerActionTakes.Files)
                throw new GearsException(GearsError.Validation, $"{t.Definition.Name} runs on files, and {label} is a folder.");
            if (file is not null && settings.Taking == ExplorerActionTakes.Folders)
                throw new GearsException(GearsError.Validation, $"{t.Definition.Name} runs on folders, and {label} is a file.");
            var type = file?["fileType"]?.GetValue<string>();
            if (file is not null && types.Count > 0 && !types.Any(x => string.Equals(x, type ?? Ternary.Data.DbFileTypeAttribute.Unclassified, StringComparison.OrdinalIgnoreCase)))
                throw new GearsException(GearsError.Validation, $"{t.Definition.Name} runs on {string.Join(", ", types)} files, and {label} is {(type is null ? "Unclassified" : $"a {type}")}.");
        }
        var by = string.IsNullOrWhiteSpace(user.Name) ? user.Email : user.Name;

        if (kind == Workflow)
        {
            List<ExplorerActionRun> started = [];
            foreach (var item in items)
            {
                var run = await runner.RunAsync(project, environment, user, t.Definition, (JsonObject)item.DeepClone(), "Explorer action", t.Node.Id, null, token);
                var named = (item["file"] ?? item["folder"])?["name"]?.GetValue<string>();
                started.Add(new ExplorerActionRun(run.Id, run.Status, run.Error, 1, named));
            }
            return new ExplorerActionResult(Workflow, t.Definition.Name, started);
        }

        // A pipeline: an item per file or folder, from a file, so many fit.
        var rowsFile = Path.Combine(Path.GetTempPath(), $"gears-items-{Guid.NewGuid():N}.json");
        try
        {
            await File.WriteAllTextAsync(rowsFile, new JsonArray([.. items.Select(i => (JsonNode?)i.DeepClone())]).ToJsonString(), token);
            var result = await hosts.WorkerCommandAsync(project, environment,
                ["start", t.Definition.Name, "--node", t.Node.Id, "--values", "{}", "--by", user.Id.ToString(), "--rows-file", rowsFile], token);
            if (!result.TryGetProperty("runId", out var id) || !Guid.TryParse(id.GetString(), out var runId))
                throw new GearsException(GearsError.Conflict, result.TryGetProperty("error", out var e) ? e.GetString() ?? "It didn't start." : "It didn't start.");
            runs.Record(project, environment, runId, t.Definition.Name, "Started", t.Node.Id, items.Count,
                $"From the File Explorer, with {items.Count} {(items.Count == 1 ? "item" : "items")}", by);
            return new ExplorerActionResult(Pipeline, t.Definition.Name, [new ExplorerActionRun(runId.ToString(), "Running", null, items.Count, null)]);
        }
        finally
        {
            try { File.Delete(rowsFile); } catch (IOException) { }
        }
    }

    // ---- Page actions ----

    /// <summary>The environment's automations a page can run: those with a Page action trigger.</summary>
    public async Task<IReadOnlyList<PageActionInfo>> PageActionsAsync(GearsProject project, EnvironmentSlug environment, CancellationToken token = default)
        => [.. (await TriggersAsync(project, environment, "PageActionTrigger", token))
            .GroupBy(t => (t.Kind, t.Definition.Name)).Select(g => g.First())
            .Select(t => new PageActionInfo(t.Kind, t.Definition.Name, t.Node.Id, RoleOf(t.Node)))
            .OrderBy(a => a.Automation, StringComparer.OrdinalIgnoreCase)];

    private static ProjectRole RoleOf(NodeDefinition node) => PageSettings(node).Role;

    private static PageActionSettings PageSettings(NodeDefinition node)
        => (PageActionSettings)NodeTypeRegistry.ReadSettings(NodeHost.Standard.Find("PageActionTrigger")!, node.Settings)!;

    /// <summary>The most rows a workflow runs once per row on at once.</summary>
    public const int MaxRowRuns = 100;

    /// <summary>A row's item, once per row: the action's values, then the row's (a row that isn't an object is its <c>value</c>).</summary>
    private static JsonObject RowItem(JsonObject? values, JsonNode? row)
    {
        var item = (JsonObject?)values?.DeepClone() ?? [];
        if (row is JsonObject fields)
            foreach (var (name, value) in fields)
                item[name] = value?.DeepClone();
        else
            item["value"] = row?.DeepClone();
        return item;
    }

    /// <summary>
    /// Runs an automation from a page (decision 42), if the caller's role there is at least its
    /// trigger's (decision 43): a workflow on the server, with <c>rows</c> and the values, giving
    /// back its result; or a pipeline in the running Worker, an item per row.
    /// </summary>
    /// <exception cref="GearsException">There's no such automation with a Page action trigger, the caller may not run it, or it can't start.</exception>
    public async Task<PageActionResult> RunPageActionAsync(GearsProject project, EnvironmentSlug environment, ProjectRole role, GearsUser user,
        PageActionRequest request, CancellationToken token = default)
    {
        var kind = request.Kind?.Trim().ToLowerInvariant();
        if (kind is not (Pipeline or Workflow))
            throw new GearsException(GearsError.Validation, "Say whether it's a pipeline or a workflow.");
        var t = (await TriggersAsync(project, environment, "PageActionTrigger", token))
            .FirstOrDefault(x => x.Kind == kind && string.Equals(x.Definition.Name, request.Name, StringComparison.OrdinalIgnoreCase))
            ?? throw new GearsException(GearsError.NotFound, $"There's no {kind} {request.Name} with a Page action trigger in {environments.Info(project, environment).Name}.");
        var settings = PageSettings(t.Node);
        if (role < settings.Role)
            throw new GearsException(GearsError.Forbidden, $"Only a {settings.Role} or above may run {t.Definition.Name}.");
        var rows = request.Rows ?? [];
        var by = string.IsNullOrWhiteSpace(user.Name) ? user.Email : user.Name;
        var perRow = settings.Runs == PageActionRuns.OncePerRow && rows.Count > 0;

        if (kind == Workflow && perRow)
        {
            // Once per row: a run each, in order; the page gets each run's result, and a failure says which.
            if (rows.Count > MaxRowRuns)
                throw new GearsException(GearsError.Validation, $"{t.Definition.Name} runs once per row, on at most {MaxRowRuns} rows at once: choose fewer.");
            var results = new JsonArray();
            List<string> errors = [];
            string? lastRun = null;
            for (var i = 0; i < rows.Count; i++)
            {
                var reply = new WorkflowReply();
                var run = await runner.RunAsync(project, environment, user, t.Definition, RowItem(request.Values, rows[i]), "Page action", t.Node.Id, reply, token);
                lastRun = run.Id;
                results.Add(run.Status == "Failed" ? null
                    : reply.Status is not null ? reply.Body?.DeepClone() : run.Trace?.LastOrDefault(s => s.Items.Count > 0)?.Items[0].State["values"]?.DeepClone());
                if (run.Status == "Failed")
                    errors.Add($"Row {i + 1}: {run.Error}");
            }
            return new PageActionResult(Workflow, lastRun, errors.Count == 0 ? "Completed" : "Failed", results,
                errors.Count == 0 ? null : $"{errors.Count} of {rows.Count} runs failed. {string.Join(" ", errors.Take(3))}", rows.Count);
        }

        if (kind == Workflow)
        {
            var values = (JsonObject?)request.Values?.DeepClone() ?? [];
            values["rows"] = rows.DeepClone();
            var reply = new WorkflowReply();
            var run = await runner.RunAsync(project, environment, user, t.Definition, values, "Page action", t.Node.Id, reply, token);
            JsonNode? result = reply.Status is not null ? reply.Body?.DeepClone() : run.Trace?.LastOrDefault(s => s.Items.Count > 0)?.Items[0].State["values"]?.DeepClone();
            return new PageActionResult(Workflow, run.Id, run.Status, run.Status == "Failed" ? null : result, run.Error, 1);
        }

        // A pipeline: an item per row (or one, with the values, when there are none), from a file, so many rows fit.
        var file = Path.Combine(Path.GetTempPath(), $"gears-rows-{Guid.NewGuid():N}.json");
        try
        {
            // Once for all rows: one item, holding them.
            var values = (JsonObject?)request.Values?.DeepClone() ?? [];
            if (!perRow && rows.Count > 0)
                values["rows"] = rows.DeepClone();
            List<string> args = ["start", t.Definition.Name, "--node", t.Node.Id, "--values", values.ToJsonString(), "--by", user.Id.ToString()];
            if (perRow)
            {
                await File.WriteAllTextAsync(file, rows.ToJsonString(), token);
                args.AddRange(["--rows-file", file]);
                if (!string.IsNullOrWhiteSpace(request.Model))
                    args.AddRange(["--rows-model", request.Model.Trim()]);
            }
            var started = await hosts.WorkerCommandAsync(project, environment, args, token);
            if (!started.TryGetProperty("runId", out var id) || !Guid.TryParse(id.GetString(), out var runId))
                throw new GearsException(GearsError.Conflict, started.TryGetProperty("error", out var e) ? e.GetString() ?? "It didn't start." : "It didn't start.");
            var items = perRow ? rows.Count : 1;
            runs.Record(project, environment, runId, t.Definition.Name, "Started", t.Node.Id, items, $"From a page, with {items} {(items == 1 ? "item" : "items")}", by);
            return new PageActionResult(Pipeline, runId.ToString(), "Running", null, null, items);
        }
        finally
        {
            try { File.Delete(file); } catch (IOException) { }
        }
    }
}
