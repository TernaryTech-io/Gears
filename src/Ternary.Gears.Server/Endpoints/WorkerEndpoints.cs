using Ternary.Data;
using Ternary.Gears.Hosting;
using Ternary.Gears.Projects;
using Ternary.Gears.Workspaces;
using Ternary.Gears.Records;
using Ternary.Gears.Server.Auth;

namespace Ternary.Gears.Server.Endpoints;

/// <summary>Whether a project has a Worker, and the commit that added it.</summary>
public sealed record ProjectWorkerDto(bool HasWorker, string? Commit = null);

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
/// The node types an environment's commit was built with, if it was described. On Development a
/// later commit (a pipeline saved, which needs no build) gets the last described, and
/// <see cref="BuiltAt"/> says which commit that was.
/// </summary>
public sealed record NodeCatalogDto(string? Commit, bool Described, DateTime? Since, IReadOnlyList<NodeTypeInfo> NodeTypes,
    IReadOnlyList<PipelineCheck> Pipelines, IReadOnlyList<UnreadablePipeline> Unreadable, string? BuiltAt = null);

/// <summary>A run to start: a pipeline, the values its first item starts with, and optionally its node and source record.</summary>
public sealed record StartRunRequest(string Pipeline, System.Text.Json.Nodes.JsonObject? Values, string? Node, string? SourceType, string? SourceId);

internal static class WorkerEndpoints
{
    /// <summary>
    /// <c>/api/projects/{id}/worker</c>: whether the project has a Worker; Builders add one.
    /// <c>/api/projects/{id}/environments/{kind}/worker</c>: the environment's Worker. Anyone on
    /// the project sees its status and workers; Builders start and stop it, read its output and
    /// set its workers' settings.
    /// </summary>
    public static RouteGroupBuilder MapWorkerEndpoints(this RouteGroupBuilder api)
    {
        var project = api.MapGroup("/projects/{id}/worker").RequireAuthorization();
        project.MapGet("", (string id, ProjectService projects, ProjectWorkers workers, HttpContext context) =>
            Results.Ok(new ProjectWorkerDto(workers.HasWorker(Access(projects, context, id, ProjectRole.Viewer).Project))));
        project.MapPost("", async (string id, ProjectService projects, ProjectWorkers workers, HttpContext context, CancellationToken token) =>
        {
            var access = Access(projects, context, id, ProjectRole.Builder);
            var commit = await workers.AddAsync(access.Project, context.CurrentUser(), token);
            return Results.Ok(new ProjectWorkerDto(true, commit));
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
        nodes.MapGet("", (string id, string? environment, ProjectService projects, NodeCatalogs catalogs, EnvironmentService environments, HttpContext context) =>
        {
            var access = Access(projects, context, id, ProjectRole.Viewer);
            var kind = HostingEndpoints.Kind(environment ?? "development");
            var commit = environments.Info(access.Project, kind).AppliedCommit;
            var catalog = commit is null ? null : catalogs.Get(access.Project, commit);
            if (catalog is null && kind.IsDevelopment)
                catalog = catalogs.Latest(access.Project);
            // The standard node types are always there; the Worker's own once it's been built.
            return Results.Ok(catalog is not null
                ? new NodeCatalogDto(commit, true, catalog.Described, NodeCatalogs.WithStandard(catalog), catalog.Pipelines, catalog.Unreadable, catalog.Commit)
                : new NodeCatalogDto(commit, false, null, NodeCatalogs.Standard, [], []));
        });
        nodes.MapPost("/refresh", async (string id, ProjectService projects, NodeCatalogs catalogs, HttpContext context) =>
        {
            var access = Access(projects, context, id, ProjectRole.Builder);
            var run = await catalogs.RefreshAsync(access.Project, context.CurrentUser());
            return Results.Accepted($"/api/projects/{id}/builds/{run.Id}", new { run = BuildRunDto.From(run, false) });
        });

        // Runs, through the environment's running Worker.
        var runs = api.MapGroup("/projects/{id}/environments/{kind}/runs").RequireAuthorization();
        runs.MapPost("", async (string id, string kind, StartRunRequest request, ProjectService projects, AppHostManager hosts, HttpContext context, CancellationToken token) =>
        {
            var access = Access(projects, context, id, ProjectRole.Builder);
            if (string.IsNullOrWhiteSpace(request.Pipeline))
                throw new GearsException(GearsError.Validation, "Name the pipeline to run.");
            List<string> args = ["start", request.Pipeline, "--by", context.CurrentUser().Id.ToString()];
            if (request.Values is { } values) args.AddRange(["--values", values.ToJsonString()]);
            if (!string.IsNullOrWhiteSpace(request.Node)) args.AddRange(["--node", request.Node]);
            if (!string.IsNullOrWhiteSpace(request.SourceType) && !string.IsNullOrWhiteSpace(request.SourceId)) args.AddRange(["--source", $"{request.SourceType}:{request.SourceId}"]);
            return Results.Ok(await hosts.WorkerCommandAsync(access.Project, HostingEndpoints.Kind(kind), args, token));
        });
        runs.MapGet("/{runId}", async (string id, string kind, string runId, ProjectService projects, AppHostManager hosts, HttpContext context, CancellationToken token) =>
        {
            var access = Access(projects, context, id, ProjectRole.Viewer);
            if (!Guid.TryParse(runId, out var run))
                throw new GearsException(GearsError.NotFound, "No such run.");
            return Results.Ok(await hosts.WorkerCommandAsync(access.Project, HostingEndpoints.Kind(kind), ["status", run.ToString()], token));
        });

        return api;
    }

    private static ProjectAccess Access(ProjectService projects, HttpContext context, string id, ProjectRole minimum)
        => projects.Get(context.CurrentUser(), Key.TryParse(id, out var key) ? key : throw new GearsException(GearsError.NotFound, "No such project."), minimum);
}
