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
/// Whether a project can run a Worker (it has a repository, so Gears generates one), whether a
/// Worker from before that is still in its repository, and where moving it puts its node types.
/// </summary>
public sealed record ProjectWorkerDto(bool HasWorker, bool InRepository, string MovesTo);

/// <summary>An environment's Worker: its process, the pipelines at its commit, and its workers' settings there.</summary>
public sealed record WorkerDto(EnvironmentSlug Kind, AppStatus Status, string? Commit, DateTime? Started, string? Message, bool Wanted,
    bool HasWorker, string? EnvironmentCommit, IReadOnlyList<string> Pipelines, IReadOnlyList<string> Unreadable, IReadOnlyList<EnvironmentWorker> Workers)
{
    public static WorkerDto From(AppInfo info, bool wanted, EnvironmentWorkers workers)
        => new(info.Kind, info.Status, info.Commit, info.Started, info.Message, wanted,
            workers.HasWorker, workers.Commit, workers.Pipelines, workers.Unreadable, workers.Workers);
}

/// <summary>Workers' settings to save in an environment.</summary>
public sealed record WorkerSettingsRequest(IReadOnlyList<EnvironmentWorkerChange> Workers);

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
    /// <c>/api/projects/{id}/worker</c>: whether the project can run a Worker (Gears generates it),
    /// and whether one is still in its repository; Builders move that one's node types out.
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
            return Results.Ok(new ProjectWorkerDto(workers.HasWorker(access.Project), workers.InRepository(access.Project), ProjectWorkers.MovedFolder(access.Project.RootNamespace)));
        });
        project.MapPost("/move", async (string id, ProjectService projects, ProjectWorkers workers, HttpContext context) =>
        {
            var access = Access(projects, context, id, ProjectRole.Builder);
            var run = await workers.MoveAsync(access.Project, context.CurrentUser());
            return Results.Accepted($"/api/projects/{id}/builds/{run.Id}", new { run = BuildRunDto.From(run, false) });
        });

        var worker = api.MapGroup("/projects/{id}/environments/{kind}/worker").RequireAuthorization();
        worker.MapGet("", async (string id, string kind, ProjectService projects, AppHostManager hosts, ProjectWorkers workers, HttpContext context, CancellationToken token) =>
        {
            var access = Access(projects, context, id, ProjectRole.Viewer);
            var environment = HostingEndpoints.Kind(kind);
            return Results.Ok(WorkerDto.From(hosts.Info(access.Project, environment, HostedPart.Worker), hosts.IsWanted(access.Project, environment, HostedPart.Worker),
                await workers.GetAsync(access.Project, environment, token)));
        });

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
            return Results.Ok(WorkerDto.From(hosts.Info(access.Project, environment, HostedPart.Worker), false, await workers.GetAsync(access.Project, environment, token)));
        });

        worker.MapGet("/logs", (string id, string kind, long? after, ProjectService projects, AppHostManager hosts, HttpContext context) =>
            Results.Ok(new AppLogDto(hosts.Logs(Access(projects, context, id, ProjectRole.Builder).Project, HostingEndpoints.Kind(kind), after ?? 0, HostedPart.Worker))));

        worker.MapPut("/settings", async (string id, string kind, WorkerSettingsRequest request, ProjectService projects, AppHostManager hosts, ProjectWorkers workers,
            HttpContext context, CancellationToken token) =>
        {
            var access = Access(projects, context, id, ProjectRole.Builder);
            var environment = HostingEndpoints.Kind(kind);
            workers.Save(access.Project, environment, request.Workers ?? []);
            return Results.Ok(WorkerDto.From(hosts.Info(access.Project, environment, HostedPart.Worker), hosts.IsWanted(access.Project, environment, HostedPart.Worker),
                await workers.GetAsync(access.Project, environment, token)));
        });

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

        // Node packages (decision 29): kept in .gears/nodes, pushed with gears nodes push.
        nodes.MapGet("/packages", async (string id, ProjectService projects, ProjectNodePackages packages, HttpContext context, CancellationToken token) =>
            Results.Ok(await packages.ListAsync(Access(projects, context, id, ProjectRole.Viewer).Project, token)));
        nodes.MapPost("/packages", async (string id, ProjectService projects, ProjectNodePackages packages, HttpContext context, CancellationToken token) =>
        {
            var access = Access(projects, context, id, ProjectRole.Builder);
            var bytes = await ReadPackageAsync(context.Request, token);
            var (run, package) = await packages.PushAsync(access.Project, context.CurrentUser(), bytes);
            return Results.Accepted($"/api/projects/{id}/builds/{run.Id}", new { run = BuildRunDto.From(run, false), package = new { package.Id, package.Version } });
        });
        nodes.MapDelete("/packages/{packageId}", async (string id, string packageId, ProjectService projects, ProjectNodePackages packages, HttpContext context) =>
        {
            var access = Access(projects, context, id, ProjectRole.Builder);
            var run = await packages.RemoveAsync(access.Project, context.CurrentUser(), packageId);
            return Results.Accepted($"/api/projects/{id}/builds/{run.Id}", new { run = BuildRunDto.From(run, false) });
        });
        // A new node project's files (the gears-node template), for gears nodes new.
        nodes.MapGet("/template", (string id, string? name, ProjectService projects, ProjectWorkspace workspace, HttpContext context) =>
        {
            var access = Access(projects, context, id, ProjectRole.Builder);
            if (string.IsNullOrWhiteSpace(name) || !NodeProjectName().IsMatch(name))
                throw new GearsException(GearsError.Validation, "Name the node project like a C# namespace: Acme.Nodes, say.");
            return Results.Ok(new { name, files = workspace.NodeProjectFiles(access.Project, name).Select(f => new { path = f.Path, content = f.Text }) });
        });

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
            var access = Access(projects, context, id, ProjectRole.Viewer);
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

    /// <summary>A pushed package's bytes, refused once it's larger than the server keeps.</summary>
    private static async Task<byte[]> ReadPackageAsync(HttpRequest request, CancellationToken token)
    {
        var tooLarge = $"The package is larger than the {NodePackageFile.MaxBytes / 1024 / 1024} MB the server keeps.";
        if (request.ContentLength > NodePackageFile.MaxBytes)
            throw new GearsException(GearsError.Validation, tooLarge);
        using var buffer = new MemoryStream();
        var chunk = new byte[81920];
        int read;
        while ((read = await request.Body.ReadAsync(chunk, token)) > 0)
        {
            if (buffer.Length + read > NodePackageFile.MaxBytes)
                throw new GearsException(GearsError.Validation, tooLarge);
            buffer.Write(chunk, 0, read);
        }
        return buffer.ToArray();
    }

    [System.Text.RegularExpressions.GeneratedRegex(@"^[A-Za-z_][A-Za-z0-9_]*(\.[A-Za-z_][A-Za-z0-9_]*)*$")]
    private static partial System.Text.RegularExpressions.Regex NodeProjectName();
}

/// <summary>Turns an environment's Schedule triggers on or off.</summary>
public sealed record SchedulesRequest(bool On);

/// <summary>Runs a scheduled automation now: its kind (pipeline or workflow), name and Schedule node.</summary>
public sealed record RunScheduleRequest(string Kind, string Automation, string Node);
