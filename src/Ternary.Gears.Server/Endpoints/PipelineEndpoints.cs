using Ternary.Data;
using Ternary.Gears.Automation;
using Ternary.Gears.Hosting;
using Ternary.Gears.Pipelines;
using Ternary.Gears.Projects;
using Ternary.Gears.Records;
using Ternary.Gears.Server.Auth;
using Ternary.Gears.Workspaces;

namespace Ternary.Gears.Server.Endpoints;

/// <summary>A pipeline to save.</summary>
public sealed record PipelineRequest(PipelineDefinition Pipeline);

/// <summary>Execute step: the pipeline as drawn, the node to run, and its input states (none for a first step).</summary>
public sealed record StepRequest(PipelineDefinition Pipeline, string Node, List<System.Text.Json.Nodes.JsonObject>? Inputs);

internal static class PipelineEndpoints
{
    /// <summary>
    /// <c>/api/projects/{id}/pipelines</c>: the pipelines in <c>.gears/pipelines</c>, at the head of
    /// Development or (<c>?environment=</c>) another environment's commit. Anyone on the project
    /// reads them; Builders add, save and delete them on Development, each a commit.
    /// </summary>
    public static RouteGroupBuilder MapPipelineEndpoints(this RouteGroupBuilder api)
    {
        var pipelines = api.MapGroup("/projects/{id}/pipelines").RequireAuthorization();

        pipelines.MapGet("", async (string id, string? environment, ProjectService projects, PipelineService service, HttpContext context, CancellationToken token) =>
            Results.Ok(await service.ListAsync(Access(projects, context, id, ProjectRole.Viewer).Project, Kind(environment), token)));

        pipelines.MapGet("/{name}", async (string id, string name, string? environment, ProjectService projects, PipelineService service, HttpContext context,
            CancellationToken token) =>
            Results.Ok(await service.GetAsync(Access(projects, context, id, ProjectRole.Viewer).Project, Kind(environment), name, token)));

        // The checks of a pipeline being drawn, without saving it.
        pipelines.MapPost("/check", async (string id, PipelineRequest request, ProjectService projects, PipelineService service, EnvironmentService environments,
            HttpContext context, CancellationToken token) =>
        {
            var project = Access(projects, context, id, ProjectRole.Viewer).Project;
            return Results.Ok(await service.CheckAsync(project, EnvironmentSlug.Development, environments.Info(project, EnvironmentSlug.Development).AppliedCommit,
                request.Pipeline ?? throw new GearsException(GearsError.Validation, "Send the pipeline to check."), token));
        });

        // Execute step: one standard node, on the server, over the input shown; a dry run on Development.
        pipelines.MapPost("/step", async (string id, StepRequest request, ProjectService projects, StepRunner steps, HttpContext context, CancellationToken token) =>
        {
            var project = Access(projects, context, id, ProjectRole.Builder).Project;
            if (request.Pipeline is null || string.IsNullOrWhiteSpace(request.Node))
                throw new GearsException(GearsError.Validation, "Send the pipeline and the node to run.");
            return Results.Ok(await steps.RunAsync(project, request.Pipeline, request.Node, request.Inputs ?? [], token));
        });

        pipelines.MapPost("", async (string id, PipelineRequest request, ProjectService projects, PipelineService service, HttpContext context, CancellationToken token) =>
        {
            var project = Access(projects, context, id, ProjectRole.Builder).Project;
            var saved = await service.SaveAsync(project, context.CurrentUser(), Required(request), null, token);
            return Results.Created($"/api/projects/{id}/pipelines/{saved.Pipeline.Name}", saved);
        });

        pipelines.MapPut("/{name}", async (string id, string name, PipelineRequest request, ProjectService projects, PipelineService service, HttpContext context,
            CancellationToken token) =>
        {
            var project = Access(projects, context, id, ProjectRole.Builder).Project;
            return Results.Ok(await service.SaveAsync(project, context.CurrentUser(), Required(request), name, token));
        });

        pipelines.MapDelete("/{name}", async (string id, string name, ProjectService projects, PipelineService service, HttpContext context, CancellationToken token) =>
        {
            var project = Access(projects, context, id, ProjectRole.Builder).Project;
            return Results.Ok(new { commit = await service.DeleteAsync(project, context.CurrentUser(), name, token) });
        });

        return api;
    }

    private static PipelineDefinition Required(PipelineRequest request)
        => request.Pipeline ?? throw new GearsException(GearsError.Validation, "Send the pipeline to save.");

    private static EnvironmentSlug Kind(string? environment) => HostingEndpoints.Kind(environment ?? "development");

    private static ProjectAccess Access(ProjectService projects, HttpContext context, string id, ProjectRole minimum)
        => projects.Get(context.CurrentUser(), Key.TryParse(id, out var key) ? key : throw new GearsException(GearsError.NotFound, "No such project."), minimum);
}
