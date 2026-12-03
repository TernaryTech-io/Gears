using Ternary.Data;
using Ternary.Gears.Modeling;
using Ternary.Gears.Projects;
using Ternary.Gears.Records;
using Ternary.Gears.Server.Auth;
using Ternary.Gears.Workspaces;

namespace Ternary.Gears.Server.Endpoints;

/// <summary>A model save: with <c>Build: false</c> (the Studio's Save) it's written and committed, and built later.</summary>
public sealed record SaveModelRequest(ModelDocument Document, bool Confirmed, string? Message, bool? Build = null);

/// <summary>A build of Development: risky changes saved since the last build need <c>Confirmed</c>.</summary>
public sealed record BuildRequest(bool Confirmed);
public sealed record ConnectionRequest(string? ConnectionString);

/// <summary>An environment's new result limit.</summary>
public sealed record ResultLimitRequest(int ResultLimit);

/// <summary>A new environment: its name and what it's for.</summary>
public sealed record CreateEnvironmentRequest(string? Name, string? Description);

public sealed record PromoteRequest(string Commit, bool Confirmed);

/// <summary>Recreating a database deletes its data, so the caller confirms.</summary>
public sealed record RecreateDatabaseRequest(bool Confirmed);

public sealed record BuildRunDto(string Id, string Title, BuildStatus Status, string? Commit, DateTime? Started, DateTime? Finished, string? Log)
{
    public static BuildRunDto From(BuildRun run, bool withLog)
        => new(run.Id.ToString(), run.Title, run.Status, run.Commit, run.Started, run.Finished, withLog ? run.Log : null);
}

internal static class ModelEndpoints
{
    /// <summary>
    /// <c>/api/projects/{id}/…</c>: the model (read, preview, save), build runs, commits, and the
    /// environments (databases and promotion). Reading needs Viewer; saving, updating and promoting
    /// Builder; database settings Owner.
    /// </summary>
    public static RouteGroupBuilder MapModelEndpoints(this RouteGroupBuilder api)
    {
        var project = api.MapGroup("/projects/{id}").RequireAuthorization();

        project.MapGet("/model", async (string id, ProjectService projects, ModelService models, HttpContext context, CancellationToken token) =>
        {
            var access = Access(projects, context, id, ProjectRole.Viewer);
            // The Model Builder's view: the shapes too.
            var model = await models.ReadAsync(access.Project, token, shapes: true);
            var provider = model.Provider;
            return Results.Ok(new
            {
                document = model.Document,
                provider,
                navigations = provider.SupportsNavigations(),
                references = provider.SupportsReferences(),
                migrations = provider.SupportsMigrations(),
                canEdit = access.Role >= ProjectRole.Builder,
                // What's saved and not built yet (Project-Build-Plan step 1).
                build = models.PreviewBuild(access.Project)
            });
        });

        project.MapPost("/model/preview", async (string id, ModelDocument document, ProjectService projects, ModelService models, HttpContext context, CancellationToken token) =>
            Results.Ok(await models.PreviewAsync(Access(projects, context, id, ProjectRole.Builder).Project, document, token)));

        project.MapPut("/model", async (string id, SaveModelRequest request, ProjectService projects, ModelService models, HttpContext context, CancellationToken token) =>
        {
            var access = Access(projects, context, id, ProjectRole.Builder);
            var result = await models.SaveAsync(access.Project, context.CurrentUser(), request.Document, request.Confirmed, request.Message, token, request.Build ?? true);
            if (result.Issues.Count > 0)
                return Results.Json(new { error = "invalid_model", title = "The model has problems.", result.Issues, result.Changes }, statusCode: StatusCodes.Status400BadRequest);
            if (result.NeedsConfirmation && result.Run is null)
                return Results.Json(new { error = "confirmation_required", title = "Some changes affect existing data. Confirm to save them.", result.Changes }, statusCode: StatusCodes.Status409Conflict);
            return result.Run is null
                ? Results.Ok(new { run = (BuildRunDto?)null, result.Changes })
                : Results.Accepted($"/api/projects/{id}/builds/{result.Run.Id}", new { run = BuildRunDto.From(result.Run, false), result.Changes });
        });

        // Build: the model saves not built yet (and the Gears files and packages), confirmed when risky.
        project.MapGet("/build", async (string id, ProjectService projects, ModelService models, Hosting.AppHostManager hosts, HttpContext context, CancellationToken token) =>
        {
            var access = Access(projects, context, id, ProjectRole.Viewer);
            return Results.Ok(models.PreviewBuild(access.Project) with { Parts = await hosts.OutOfDateAsync(access.Project, EnvironmentSlug.Development, token) });
        });
        project.MapPost("/build", async (string id, BuildRequest request, ProjectService projects, ModelService models, HttpContext context, CancellationToken token) =>
        {
            var access = Access(projects, context, id, ProjectRole.Builder);
            var result = await models.BuildDevelopmentAsync(access.Project, context.CurrentUser(), request.Confirmed, token);
            if (result.Run is null)
                return Results.Json(new { error = "confirmation_required", title = "Some saved changes affect existing data. Confirm to build them.", result.Changes },
                    statusCode: StatusCodes.Status409Conflict);
            return Results.Accepted($"/api/projects/{id}/builds/{result.Run.Id}", new { run = BuildRunDto.From(result.Run, false), result.Changes });
        });

        project.MapGet("/builds", (string id, ProjectService projects, BuildQueue queue, HttpContext context) =>
            Results.Ok(queue.List(Access(projects, context, id, ProjectRole.Viewer).Project).Select(r => BuildRunDto.From(r, false))));

        project.MapGet("/builds/{runId}", (string id, string runId, ProjectService projects, BuildQueue queue, HttpContext context) =>
        {
            var access = Access(projects, context, id, ProjectRole.Viewer);
            var run = queue.Get(ParseKey(runId, "build run"));
            return run.ProjectId == access.Project.Id
                ? Results.Ok(BuildRunDto.From(run, true))
                : throw new GearsException(GearsError.NotFound, "No such build run.");
        });

        project.MapGet("/commits", async (string id, ProjectService projects, ProjectWorkspace workspace, HttpContext context, CancellationToken token) =>
        {
            var access = Access(projects, context, id, ProjectRole.Viewer);
            if (!workspace.Exists(access.Project))
                return Results.Ok(Array.Empty<object>());
            var log = await workspace.LogAsync(access.Project, 30, token);
            return Results.Ok(log.Select(c => new { commit = c.Commit, c.Author, c.Date, c.Subject }));
        });

        project.MapGet("/environments", (string id, ProjectService projects, EnvironmentService environments, HttpContext context) =>
            Results.Ok(environments.List(Access(projects, context, id, ProjectRole.Viewer).Project)));

        // A new environment goes last in the promote order (Owners; at most five per project).
        project.MapPost("/environments", (string id, CreateEnvironmentRequest request, ProjectService projects, EnvironmentService environments, HttpContext context) =>
        {
            var created = environments.Create(Access(projects, context, id, ProjectRole.Owner).Project, request.Name ?? string.Empty, request.Description);
            return Results.Created($"/api/projects/{id}/environments/{created.Slug}", created);
        });

        var environment = project.MapGroup("/environments/{kind}");

        environment.MapGet("", (string id, string kind, ProjectService projects, EnvironmentService environments, HttpContext context) =>
            Results.Ok(environments.Info(Access(projects, context, id, ProjectRole.Viewer).Project, Kind(kind))));

        environment.MapPut("", (string id, string kind, ConnectionRequest request, ProjectService projects, EnvironmentService environments, HttpContext context) =>
            Results.Ok(environments.SetConnectionString(Access(projects, context, id, ProjectRole.Owner).Project, Kind(kind), request.ConnectionString)));

        // Its releases, newest first: the first is its version.
        environment.MapGet("/releases", (string id, string kind, ProjectService projects, EnvironmentService environments, HttpContext context) =>
            Results.Ok(environments.Releases(Access(projects, context, id, ProjectRole.Viewer).Project, Kind(kind))));

        // What runs where (Project-Dashboard-Plan step 4): Gears' version, the project's Ternary.Data beside
        // the one this Gears ships, and the parts wanted running that are behind the environment's commit
        // (Development's head there), which a build, promotion or restart brings up.
        environment.MapGet("/versions", async (string id, string kind, ProjectService projects, ProjectWorkspace workspace, Hosting.AppHostManager hosts,
            HttpContext context, CancellationToken token) =>
        {
            var access = Access(projects, context, id, ProjectRole.Viewer);
            var (pinned, shipped) = workspace.TernaryDataVersions(access.Project);
            return Results.Ok(new
            {
                gears = Licensing.LicenseService.GearsVersion,
                ternaryData = new { pinned, shipped },
                parts = await hosts.OutOfDateAsync(access.Project, Kind(kind), token)
            });
        });

        // The most rows a page's component reads at once (Owners).
        environment.MapPut("/result-limit", (string id, string kind, ResultLimitRequest request, ProjectService projects, EnvironmentService environments, HttpContext context) =>
            Results.Ok(environments.SetResultLimit(Access(projects, context, id, ProjectRole.Owner).Project, Kind(kind), request.ResultLimit)));

        environment.MapGet("/promotion", async (string id, string kind, ProjectService projects, PromotionService promotions, HttpContext context, CancellationToken token) =>
            Results.Ok(await promotions.PlanAsync(Access(projects, context, id, ProjectRole.Viewer).Project, Kind(kind), token)));

        environment.MapPost("/promotion/preview", async (string id, string kind, ProjectService projects, PromotionService promotions, HttpContext context, CancellationToken token) =>
        {
            var access = Access(projects, context, id, ProjectRole.Builder);
            var run = await promotions.PreviewAsync(access.Project, context.CurrentUser(), Kind(kind), token);
            return Results.Accepted($"/api/projects/{id}/builds/{run.Id}", new { run = BuildRunDto.From(run, false) });
        });

        environment.MapPost("/promotion", async (string id, string kind, PromoteRequest request, ProjectService projects, PromotionService promotions, HttpContext context, CancellationToken token) =>
        {
            var access = Access(projects, context, id, ProjectRole.Builder);
            var run = await promotions.PromoteAsync(access.Project, context.CurrentUser(), Kind(kind), request.Commit, request.Confirmed, token);
            return Results.Accepted($"/api/projects/{id}/builds/{run.Id}", new { run = BuildRunDto.From(run, false) });
        });

        // Drops the environment's database and creates it again, empty (Owners: it deletes the data).
        environment.MapPost("/database/recreate", async (string id, string kind, RecreateDatabaseRequest request, ProjectService projects, DatabaseService databases, HttpContext context, CancellationToken token) =>
        {
            var access = Access(projects, context, id, ProjectRole.Owner);
            if (!request.Confirmed)
                throw new GearsException(GearsError.Validation, "Recreating the database deletes its data. Confirm to go ahead.");
            var run = await databases.RecreateAsync(access.Project, context.CurrentUser(), Kind(kind), token);
            return Results.Accepted($"/api/projects/{id}/builds/{run.Id}", new { run = BuildRunDto.From(run, false) });
        });

        project.MapPost("/environments/development/update", async (string id, ProjectService projects, ModelService models, HttpContext context, CancellationToken token) =>
        {
            var access = Access(projects, context, id, ProjectRole.Builder);
            var run = await models.UpdateDevelopmentAsync(access.Project, context.CurrentUser(), token);
            return Results.Accepted($"/api/projects/{id}/builds/{run.Id}", new { run = BuildRunDto.From(run, false) });
        });
        return api;
    }

    private static ProjectAccess Access(ProjectService projects, HttpContext context, string id, ProjectRole minimum)
        => projects.Get(context.CurrentUser(), ParseKey(id, "project"), minimum);

    private static EnvironmentSlug Kind(string kind)
        => EnvironmentSlug.TryParse(kind, out var value)
            ? value
            : throw new GearsException(GearsError.NotFound, $"No environment {kind}.");

    private static Key ParseKey(string id, string what)
        => Key.TryParse(id, out var key) ? key : throw new GearsException(GearsError.NotFound, $"No such {what}.");
}
