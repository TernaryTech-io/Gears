using Ternary.Data;
using Ternary.Gears.Pipelines;
using Ternary.Gears.Automation;
using Ternary.Gears.Hosting;
using Ternary.Gears.Projects;
using Ternary.Gears.Workspaces;
using Ternary.Gears.Records;
using Ternary.Gears.Server.Auth;

namespace Ternary.Gears.Server.Endpoints;

/// <summary>
/// Whether a project can run a Worker (it has a repository, so it has one in src/{Namespace}.Worker),
/// and what that builds with: the node projects in nodes/ and the packages kept in .gears/nodes.
/// </summary>
public sealed record ProjectWorkerDto(bool HasWorker, string Folder, IReadOnlyList<string> NodeProjects, IReadOnlyList<string> Packages);

/// <summary>
/// An environment's Worker: the main one's process, the pipelines at its commit, the pools they
/// name (with the main Worker's settings), and every Worker (Project-Build-Plan step 5).
/// </summary>
public sealed record WorkerDto(EnvironmentSlug Kind, AppStatus Status, string? Commit, DateTime? Started, string? Message, bool Wanted,
    bool HasWorker, string? EnvironmentCommit, IReadOnlyList<string> Pipelines, IReadOnlyList<string> Unreadable, IReadOnlyList<EnvironmentWorker> Workers,
    IReadOnlyList<WorkerInstanceDto> Instances, bool Saved)
{
    public static WorkerDto From(GearsProject project, EnvironmentSlug kind, AppHostManager hosts, EnvironmentWorkers workers)
    {
        var info = hosts.Info(project, kind, HostedPart.Worker);
        return new(info.Kind, info.Status, info.Commit, info.Started, info.Message, hosts.IsWanted(project, kind, HostedPart.Worker),
            workers.HasWorker, workers.Commit, workers.Pipelines, workers.Unreadable, workers.Workers,
            [.. workers.Configured.Select(w => WorkerInstanceDto.From(project, kind, hosts, w, workers.Hosts))], workers.Saved);
    }
}

/// <summary>
/// One of an environment's Workers: what it runs and how, its process when Gears runs it, and
/// what reported in under its id (each pool's heartbeat, by machine and process).
/// </summary>
public sealed record WorkerInstanceDto(string Id, WorkerRunBy RunBy, bool Enabled, IReadOnlyList<string> Pools, IReadOnlyDictionary<string, PoolSettings> Settings,
    AppStatus Status, string? Commit, DateTime? Started, string? Message, bool Wanted, IReadOnlyList<WorkerReportDto> Reports)
{
    public static WorkerInstanceDto From(GearsProject project, EnvironmentSlug kind, AppHostManager hosts, WorkerConfiguration worker, IReadOnlyList<WorkerHost> heartbeats)
    {
        var gears = worker.RunBy == WorkerRunBy.Gears;
        var info = gears ? hosts.Info(project, kind, HostedPart.Worker, worker.Id) : new AppInfo(kind, AppStatus.Stopped, null, null, null);
        var reports = heartbeats.Where(h => h.WorkerId == worker.Id || (h.WorkerId is null && worker.Id == WorkerConfiguration.MainId))
            .GroupBy(h => (h.Machine, h.ProcessId))
            .Select(g => new WorkerReportDto(g.Key.Machine, g.Key.ProcessId, [.. g.Select(h => h.Worker).Distinct().Order()], g.Max(h => h.LastSeen), g.Min(h => h.Started)))
            .OrderByDescending(r => r.LastSeen)
            .Take(10)
            .ToList();
        return new(worker.Id, worker.RunBy, worker.Enabled, worker.Pools, worker.Settings, info.Status, info.Commit, info.Started, info.Message,
            gears && hosts.IsWanted(project, kind, HostedPart.Worker, worker.Id), reports);
    }
}

/// <summary>A Worker process that reported in: where, which pools, and when last.</summary>
public sealed record WorkerReportDto(string Machine, int ProcessId, IReadOnlyList<string> Pools, DateTime LastSeen, DateTime Started);

/// <summary>Workers' settings to save in an environment: the main Worker's, per pool.</summary>
public sealed record WorkerSettingsRequest(IReadOnlyList<EnvironmentWorkerChange> Workers);

/// <summary>One of an environment's Workers to add or change: who runs it, whether it runs, its pools (none for every pool), and its settings per pool.</summary>
public sealed record WorkerRequest(WorkerRunBy RunBy, bool Enabled, IReadOnlyList<string>? Pools, IReadOnlyDictionary<string, PoolSettings>? Settings);

/// <summary>
/// The node types at an environment's commit (Development's head), with no build: Gears' own and
/// the node packages' (<see cref="Packages"/>; <see cref="Complete"/> when none waits for a build
/// to list its own). <see cref="Described"/>: a Worker was built for it (or, on Development, for
/// an earlier commit, which <see cref="BuiltAt"/> names), and its pipelines' checks are from that.
/// </summary>
public sealed record NodeCatalogDto(string? Commit, bool Described, DateTime? Since, IReadOnlyList<NodeTypeInfo> NodeTypes,
    IReadOnlyList<PipelineCheck> Pipelines, IReadOnlyList<UnreadablePipeline> Unreadable, string? BuiltAt = null,
    IReadOnlyList<PalettePackage>? Packages = null, bool Complete = true);

/// <summary>A run to start: a pipeline, the values its first item starts with, and optionally its node and source record.</summary>
public sealed record StartRunRequest(string Pipeline, System.Text.Json.Nodes.JsonObject? Values, string? Node, string? SourceType, string? SourceId);

internal static partial class WorkerEndpoints
{
    /// <summary>
    /// <c>/api/projects/{id}/worker</c>: whether the project can run a Worker, and what its Worker
    /// in the repository builds with.
    /// <c>/api/projects/{id}/environments/{kind}/worker</c>: the environment's Worker. Anyone on
    /// the project sees its status and workers; Builders start and stop it, read its output and
    /// set its workers' settings.
    /// </summary>
    public static RouteGroupBuilder MapWorkerEndpoints(this RouteGroupBuilder api)
    {
        var project = api.MapGroup("/projects/{id}/worker").RequireAuthorization();
        project.MapGet("", (string id, ProjectService projects, ProjectWorkers workers, HttpContext context) =>
        {
            var access = Access(projects, context, id, ProjectRole.Viewer);
            var (nodeProjects, packages) = workers.BuildsWith(access.Project);
            return Results.Ok(new ProjectWorkerDto(workers.HasWorker(access.Project), $"src/{access.Project.RootNamespace}.Worker", nodeProjects, packages));
        });
        var worker = api.MapGroup("/projects/{id}/environments/{kind}/worker").RequireAuthorization();
        async Task<WorkerDto> State(GearsProject project, EnvironmentSlug environment, AppHostManager hosts, ProjectWorkers workers, CancellationToken token)
            => WorkerDto.From(project, environment, hosts, await workers.GetAsync(project, environment, token));
        worker.MapGet("", async (string id, string kind, ProjectService projects, AppHostManager hosts, ProjectWorkers workers, HttpContext context, CancellationToken token) =>
            Results.Ok(await State(Access(projects, context, id, ProjectRole.Viewer).Project, HostingEndpoints.Kind(kind), hosts, workers, token)));

        // The main Worker (what the Environment page started before Workers had ids).
        worker.MapPost("/start", async (string id, string kind, ProjectService projects, AppHostManager hosts, HttpContext context) =>
        {
            var access = Access(projects, context, id, ProjectRole.Builder);
            var run = await hosts.StartAsync(access.Project, context.CurrentUser(), HostingEndpoints.Kind(kind), part: HostedPart.Worker);
            return Results.Accepted($"/api/projects/{id}/builds/{run.Id}", new { run = BuildRunDto.From(run, false) });
        });

        worker.MapPost("/stop", async (string id, string kind, ProjectService projects, AppHostManager hosts, ProjectWorkers workers, HttpContext context, CancellationToken token) =>
        {
            var access = Access(projects, context, id, ProjectRole.Builder);
            var environment = HostingEndpoints.Kind(kind);
            await hosts.StopAsync(access.Project, environment, HostedPart.Worker);
            return Results.Ok(await State(access.Project, environment, hosts, workers, token));
        });

        worker.MapGet("/logs", (string id, string kind, long? after, ProjectService projects, AppHostManager hosts, HttpContext context) =>
            Results.Ok(new AppLogDto(hosts.Logs(Access(projects, context, id, ProjectRole.Builder).Project, HostingEndpoints.Kind(kind), after ?? 0, HostedPart.Worker))));

        // The pools' settings on the main Worker.
        worker.MapPut("/settings", async (string id, string kind, WorkerSettingsRequest request, ProjectService projects, AppHostManager hosts, ProjectWorkers workers,
            HttpContext context, CancellationToken token) =>
        {
            var access = Access(projects, context, id, ProjectRole.Builder);
            var environment = HostingEndpoints.Kind(kind);
            await workers.SaveAsync(access.Project, environment, request.Workers ?? [], token);
            return Results.Ok(await State(access.Project, environment, hosts, workers, token));
        });

        // An environment's Workers, by id (Project-Build-Plan step 5): kept in its database.
        var instances = api.MapGroup("/projects/{id}/environments/{kind}/workers/{workerId}").RequireAuthorization();
        instances.MapPut("", async (string id, string kind, string workerId, WorkerRequest request, ProjectService projects, AppHostManager hosts, ProjectWorkers workers,
            HttpContext context, CancellationToken token) =>
        {
            var access = Access(projects, context, id, ProjectRole.Builder);
            var environment = HostingEndpoints.Kind(kind);
            if (request.RunBy != WorkerRunBy.Gears && hosts.IsWanted(access.Project, environment, HostedPart.Worker, workerId))
                throw new GearsException(GearsError.Conflict, $"Gears runs the Worker {workerId}. Stop it first, then say it runs elsewhere.");
            await workers.SaveWorkerAsync(access.Project, environment, new WorkerConfiguration(workerId, request.RunBy, request.Enabled,
                [.. (request.Pools ?? []).Where(p => !string.IsNullOrWhiteSpace(p)).Select(p => p.Trim()).Distinct(StringComparer.OrdinalIgnoreCase)],
                new Dictionary<string, PoolSettings>(request.Settings ?? new Dictionary<string, PoolSettings>(), StringComparer.OrdinalIgnoreCase)), token);
            return Results.Ok(await State(access.Project, environment, hosts, workers, token));
        });
        instances.MapDelete("", async (string id, string kind, string workerId, ProjectService projects, AppHostManager hosts, ProjectWorkers workers,
            HttpContext context, CancellationToken token) =>
        {
            var access = Access(projects, context, id, ProjectRole.Builder);
            var environment = HostingEndpoints.Kind(kind);
            if (workerId == WorkerConfiguration.MainId)
                throw new GearsException(GearsError.Validation, "The main Worker stays: turn it off, or say it runs elsewhere, instead.");
            if (hosts.IsWanted(access.Project, environment, HostedPart.Worker, workerId) || hosts.Info(access.Project, environment, HostedPart.Worker, workerId).Status is AppStatus.Running or AppStatus.Starting)
                throw new GearsException(GearsError.Conflict, $"Gears runs the Worker {workerId}. Stop it first.");
            if (!await workers.DeleteWorkerAsync(access.Project, environment, workerId, token))
                throw new GearsException(GearsError.NotFound, $"There's no Worker '{workerId}'.");
            return Results.Ok(await State(access.Project, environment, hosts, workers, token));
        });
        instances.MapPost("/start", async (string id, string kind, string workerId, ProjectService projects, AppHostManager hosts, ProjectWorkers workers, HttpContext context,
            CancellationToken token) =>
        {
            var access = Access(projects, context, id, ProjectRole.Builder);
            var environment = HostingEndpoints.Kind(kind);
            var configured = await workers.WorkerAsync(access.Project, environment, workerId, token)
                ?? throw new GearsException(GearsError.NotFound, $"There's no Worker '{workerId}'.");
            if (configured.RunBy != WorkerRunBy.Gears)
                throw new GearsException(GearsError.Conflict, $"The Worker {workerId} runs elsewhere: start it there, with --worker-id {workerId}.");
            var run = await hosts.StartAsync(access.Project, context.CurrentUser(), environment, part: HostedPart.Worker, workerId: workerId);
            return Results.Accepted($"/api/projects/{id}/builds/{run.Id}", new { run = BuildRunDto.From(run, false) });
        });
        instances.MapPost("/stop", async (string id, string kind, string workerId, ProjectService projects, AppHostManager hosts, ProjectWorkers workers, HttpContext context,
            CancellationToken token) =>
        {
            var access = Access(projects, context, id, ProjectRole.Builder);
            var environment = HostingEndpoints.Kind(kind);
            await hosts.StopAsync(access.Project, environment, HostedPart.Worker, workerId);
            return Results.Ok(await State(access.Project, environment, hosts, workers, token));
        });
        instances.MapGet("/logs", (string id, string kind, string workerId, long? after, ProjectService projects, AppHostManager hosts, HttpContext context) =>
            Results.Ok(new AppLogDto(hosts.Logs(Access(projects, context, id, ProjectRole.Builder).Project, HostingEndpoints.Kind(kind), after ?? 0, HostedPart.Worker, workerId))));
        // The node types: an environment's commit's (Development's by default), as its Worker was built.
        var nodes = api.MapGroup("/projects/{id}/nodes").RequireAuthorization();
        nodes.MapGet("", async (string id, string? environment, ProjectService projects, NodeCatalogs catalogs, EnvironmentService environments, HttpContext context,
            CancellationToken token) =>
        {
            var access = Access(projects, context, id, ProjectRole.Viewer);
            var kind = HostingEndpoints.Kind(environment ?? "development");
            // The palette needs no build: Gears' own node types and the node packages' (step 3). The
            // pipelines' checks are from the last Worker build, when there was one.
            var palette = await catalogs.PaletteAsync(access.Project, kind, environments.Info(access.Project, kind).AppliedCommit, token);
            var catalog = palette.Catalog;
            return Results.Ok(new NodeCatalogDto(palette.Commit, catalog is not null, catalog?.Described, palette.NodeTypes, catalog?.Pipelines ?? [], catalog?.Unreadable ?? [],
                catalog?.Commit, palette.Packages, palette.Complete));
        });
        nodes.MapPost("/refresh", async (string id, ProjectService projects, NodeCatalogs catalogs, HttpContext context) =>
        {
            var access = Access(projects, context, id, ProjectRole.Builder);
            var run = await catalogs.RefreshAsync(access.Project, context.CurrentUser());
            return Results.Accepted($"/api/projects/{id}/builds/{run.Id}", new { run = BuildRunDto.From(run, false) });
        });

        // A new node project's files, for gears nodes new from a CLI before connectors (?connector=true for one with the default options).
        nodes.MapGet("/template", (string id, string? name, bool? connector, ProjectService projects, ProjectWorkspace workspace, HttpContext context) =>
            ConnectorTemplate(projects, workspace, context, id, name, connector == true ? new ConnectorTemplateOptions() : ConnectorTemplateOptions.NodesOnly));

        // A new connector's files (the gears-connector template with its options), for gears connectors new.
        api.MapGet("/projects/{id}/connectors/template", (string id, string? name, string? auth, bool? storage, bool? options, bool? nodes, bool? tests,
                bool? database, ProjectService projects, ProjectWorkspace workspace, HttpContext context) =>
            ConnectorTemplate(projects, workspace, context, id, name,
                new ConnectorTemplateOptions(auth ?? "custom", storage ?? false, options ?? false, nodes ?? true, tests ?? true, database ?? false)))
            .RequireAuthorization();

        // Runs: started through the environment's running Worker; read and cancelled in its database (decision 34).
        var runs = api.MapGroup("/projects/{id}/environments/{kind}/runs").RequireAuthorization();
        runs.MapGet("", async (string id, string kind, string? pipeline, int? take, ProjectService projects, PipelineRuns runs, HttpContext context,
            CancellationToken token) =>
            Results.Ok(await runs.ListAsync(Access(projects, context, id, ProjectRole.Viewer).Project, HostingEndpoints.Kind(kind), pipeline, take ?? 50, token)));
        runs.MapGet("/{runId}/items", async (string id, string kind, string runId, string node, string? status, int? skip, int? take, ProjectService projects,
            PipelineRuns runs, HttpContext context, CancellationToken token) =>
            Results.Ok(await runs.ItemsAsync(Access(projects, context, id, ProjectRole.Viewer).Project, HostingEndpoints.Kind(kind), RunId(runId), node, status,
                skip ?? 0, take ?? 50, token)));
        runs.MapGet("/items/{itemId}", async (string id, string kind, string itemId, ProjectService projects, PipelineRuns runs, HttpContext context,
            CancellationToken token) =>
            Results.Ok(await runs.PathAsync(Access(projects, context, id, ProjectRole.Viewer).Project, HostingEndpoints.Kind(kind),
                Guid.TryParse(itemId, out var item) ? item : throw new GearsException(GearsError.NotFound, "No such item."), token)));
        runs.MapPost("/{runId}/cancel", async (string id, string kind, string runId, ProjectService projects, PipelineRuns runs, HttpContext context,
            CancellationToken token) =>
            Results.Ok(new { cancelled = await runs.CancelAsync(Access(projects, context, id, ProjectRole.Builder).Project, HostingEndpoints.Kind(kind), RunId(runId),
                context.CurrentUser(), token) }));
        // Held items (decision 35): the environment's, by run and node; a decision on some of a run's; and a run's history.
        api.MapGet("/projects/{id}/environments/{kind}/held", async (string id, string kind, string? pipeline, ProjectService projects, PipelineRuns runs,
            HttpContext context, CancellationToken token) =>
            Results.Ok(await runs.HeldAsync(Access(projects, context, id, ProjectRole.Viewer).Project, HostingEndpoints.Kind(kind), pipeline, token)))
            .RequireAuthorization();
        runs.MapPost("/{runId}/held", async (string id, string kind, string runId, HeldRequest request, ProjectService projects, PipelineRuns runs,
            HttpContext context, CancellationToken token) =>
            Results.Ok(await runs.DecideAsync(Access(projects, context, id, ProjectRole.Builder).Project, HostingEndpoints.Kind(kind), RunId(runId), request,
                context.CurrentUser(), token)));
        runs.MapGet("/{runId}/history", (string id, string kind, string runId, ProjectService projects, PipelineRuns runs, HttpContext context) =>
            Results.Ok(runs.History(Access(projects, context, id, ProjectRole.Viewer).Project, HostingEndpoints.Kind(kind), RunId(runId))));
        // Rerun and roll back (A5 step 3): a node's items, or those chosen, with everything after them.
        runs.MapPost("/{runId}/rerun", async (string id, string kind, string runId, ReplayRequest request, ProjectService projects, PipelineRuns runs,
            HttpContext context, CancellationToken token) =>
            Results.Ok(await runs.RerunAsync(Access(projects, context, id, ProjectRole.Builder).Project, HostingEndpoints.Kind(kind), RunId(runId), request,
                context.CurrentUser(), token)));
        runs.MapPost("/{runId}/rollback", async (string id, string kind, string runId, ReplayRequest request, ProjectService projects, PipelineRuns runs,
            HttpContext context, CancellationToken token) =>
            Results.Ok(await runs.RollBackAsync(Access(projects, context, id, ProjectRole.Builder).Project, HostingEndpoints.Kind(kind), RunId(runId), request,
                context.CurrentUser(), token)));
        // Analyze's profiles (decision 38): a run's, by node; and a model's table, read on demand.
        runs.MapGet("/{runId}/profile", async (string id, string kind, string runId, string? node, ProjectService projects, PipelineRuns runs,
            HttpContext context, CancellationToken token) =>
            Results.Ok(await runs.ProfileAsync(Access(projects, context, id, ProjectRole.Viewer).Project, HostingEndpoints.Kind(kind), RunId(runId), node, token)));
        api.MapGet("/projects/{id}/environments/{kind}/profile", async (string id, string kind, string model, string? target, ProjectService projects,
            PipelineRuns runs, HttpContext context, CancellationToken token) =>
            Results.Ok(await runs.ProfileModelAsync(Access(projects, context, id, ProjectRole.Viewer).Project, HostingEndpoints.Kind(kind), model, target, token)))
            .RequireAuthorization();
        // Triggers the server fires (A5 step 5): schedules (decisions 36, 41) and page actions (42, 43).
        var environmentApi = api.MapGroup("/projects/{id}/environments/{kind}").RequireAuthorization();
        environmentApi.MapGet("/schedules", async (string id, string kind, ProjectService projects, AutomationTriggers triggers, HttpContext context,
            CancellationToken token) =>
            Results.Ok(await triggers.SchedulesAsync(Access(projects, context, id, ProjectRole.Viewer).Project, HostingEndpoints.Kind(kind), token)));
        environmentApi.MapPut("/schedules", async (string id, string kind, SchedulesRequest request, ProjectService projects, EnvironmentService environments,
            AutomationTriggers triggers, HttpContext context, CancellationToken token) =>
        {
            var project = Access(projects, context, id, ProjectRole.Builder).Project;
            environments.SetSchedules(project, HostingEndpoints.Kind(kind), request.On);
            return Results.Ok(await triggers.SchedulesAsync(project, HostingEndpoints.Kind(kind), token));
        });
        environmentApi.MapPost("/schedules/run", async (string id, string kind, RunScheduleRequest request, ProjectService projects, AutomationTriggers triggers,
            HttpContext context, CancellationToken token) =>
            Results.Ok(new { result = await triggers.RunNowAsync(Access(projects, context, id, ProjectRole.Builder).Project, HostingEndpoints.Kind(kind),
                request.Kind, request.Automation, request.Node, context.CurrentUser(), token) }));
        environmentApi.MapGet("/page-actions", async (string id, string kind, ProjectService projects, AutomationTriggers triggers, HttpContext context,
            CancellationToken token) =>
            Results.Ok(await triggers.PageActionsAsync(Access(projects, context, id, ProjectRole.Viewer).Project, HostingEndpoints.Kind(kind), token)));
        environmentApi.MapPost("/page-actions/run", async (string id, string kind, PageActionRequest request, ProjectService projects, AutomationTriggers triggers,
            HttpContext context, CancellationToken token) =>
        {
            // A page's action, for anyone the app is given to (AU11), within the role it asks for.
            var access = projects.App(context, id, HostingEndpoints.Kind(kind)).NotOnlySignedIn();
            return Results.Ok(await triggers.RunPageActionAsync(access.Project, HostingEndpoints.Kind(kind), access.Role, context.CurrentUser(), request, token));
        });
        // What people did to an environment's runs: the History section's Automation list.
        api.MapGet("/projects/{id}/environments/{kind}/run-history", (string id, string kind, int? take, ProjectService projects, PipelineRuns runs,
            HttpContext context) =>
            Results.Ok(runs.EnvironmentHistory(Access(projects, context, id, ProjectRole.Viewer).Project, HostingEndpoints.Kind(kind), take ?? 200)))
            .RequireAuthorization();
        runs.MapPost("", async (string id, string kind, StartRunRequest request, ProjectService projects, AppHostManager hosts, PipelineRuns runs, HttpContext context,
            CancellationToken token) =>
        {
            var access = Access(projects, context, id, ProjectRole.Builder);
            if (string.IsNullOrWhiteSpace(request.Pipeline))
                throw new GearsException(GearsError.Validation, "Name the pipeline to run.");
            List<string> args = ["start", request.Pipeline, "--by", context.CurrentUser().Id.ToString()];
            if (request.Values is { } values) args.AddRange(["--values", values.ToJsonString()]);
            if (!string.IsNullOrWhiteSpace(request.Node)) args.AddRange(["--node", request.Node]);
            if (!string.IsNullOrWhiteSpace(request.SourceType) && !string.IsNullOrWhiteSpace(request.SourceId)) args.AddRange(["--source", $"{request.SourceType}:{request.SourceId}"]);
            var started = await hosts.WorkerCommandAsync(access.Project, HostingEndpoints.Kind(kind), args, token);
            if (started.TryGetProperty("runId", out var run) && Guid.TryParse(run.GetString(), out var runId))
                runs.Record(access.Project, HostingEndpoints.Kind(kind), runId, request.Pipeline, "Started", null, 1, null, context.CurrentUser());
            return Results.Ok(started);
        });
        runs.MapGet("/{runId}", async (string id, string kind, string runId, ProjectService projects, PipelineRuns runs, HttpContext context, CancellationToken token) =>
            Results.Ok(await runs.GetAsync(Access(projects, context, id, ProjectRole.Viewer).Project, HostingEndpoints.Kind(kind), RunId(runId), token)));

        return api;
    }

    private static Guid RunId(string runId) => Guid.TryParse(runId, out var run) ? run : throw new GearsException(GearsError.NotFound, "No such run.");

    private static ProjectAccess Access(ProjectService projects, HttpContext context, string id, ProjectRole minimum)
        => projects.Get(context.CurrentUser(), Key.TryParse(id, out var key) ? key : throw new GearsException(GearsError.NotFound, "No such project."), minimum);

    // A connector's files from the template, for a Builder: its name like a C# namespace.
    private static IResult ConnectorTemplate(ProjectService projects, ProjectWorkspace workspace, HttpContext context, string id, string? name,
        ConnectorTemplateOptions options)
    {
        var access = Access(projects, context, id, ProjectRole.Builder);
        if (string.IsNullOrWhiteSpace(name) || !NodeProjectName().IsMatch(name))
            throw new GearsException(GearsError.Validation, "Name the connector like a C# namespace: Acme.Dropbox, say.");
        return Results.Ok(new { name, files = workspace.ConnectorFiles(access.Project, name, options).Select(f => new { path = f.Path, content = f.Text }) });
    }

    [System.Text.RegularExpressions.GeneratedRegex(@"^[A-Za-z_][A-Za-z0-9_]*(\.[A-Za-z_][A-Za-z0-9_]*)*$")]
    private static partial System.Text.RegularExpressions.Regex NodeProjectName();
}

/// <summary>Turns an environment's Schedule triggers on or off.</summary>
public sealed record SchedulesRequest(bool On);

/// <summary>Runs a scheduled automation now: its kind (pipeline or workflow), name and Schedule node.</summary>
public sealed record RunScheduleRequest(string Kind, string Automation, string Node);
