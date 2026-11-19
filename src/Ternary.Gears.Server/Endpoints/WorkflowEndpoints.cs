using System.Text.Json.Nodes;
using Ternary.Data;
using Ternary.Gears.Automation;
using Ternary.Gears.Pipelines;
using Ternary.Gears.Projects;
using Ternary.Gears.Records;
using Ternary.Gears.Server.Auth;
using Ternary.Gears.Workspaces;

namespace Ternary.Gears.Server.Endpoints;

/// <summary>A workflow to save.</summary>
public sealed record WorkflowRequest(PipelineDefinition Workflow);

/// <summary>A run to start by hand: the workflow as drawn, and the values it starts with.</summary>
public sealed record WorkflowRunRequest(PipelineDefinition Workflow, JsonObject? Values);

internal static class WorkflowEndpoints
{
    /// <summary>
    /// <c>/api/projects/{id}/workflows</c>: the workflows in <c>.gears/workflows</c>, as pipelines
    /// are (read by anyone on the project, saved by Builders on Development, each a commit), and
    /// their runs on the Gears server: started by hand (Builders, on Development, as drawn) and read
    /// with their traces.
    /// </summary>
    public static RouteGroupBuilder MapWorkflowEndpoints(this RouteGroupBuilder api)
    {
        var workflows = api.MapGroup("/projects/{id}/workflows").RequireAuthorization();

        workflows.MapGet("", async (string id, string? environment, ProjectService projects, WorkflowService service, HttpContext context, CancellationToken token) =>
            Results.Ok(await service.ListAsync(Access(projects, context, id, ProjectRole.Viewer).Project, Kind(environment), token)));

        // The runs: of one workflow (?workflow=), or all; one with its trace.
        workflows.MapGet("/runs", (string id, string? workflow, ProjectService projects, WorkflowRunner runner, HttpContext context) =>
            Results.Ok(runner.List(Access(projects, context, id, ProjectRole.Viewer).Project, workflow)));
        workflows.MapGet("/runs/{runId}", (string id, string runId, ProjectService projects, WorkflowRunner runner, HttpContext context) =>
            Results.Ok(runner.Get(Access(projects, context, id, ProjectRole.Viewer).Project, runId)));

        // A run by hand, of the workflow as it's drawn, on Development.
        workflows.MapPost("/run", async (string id, WorkflowRunRequest request, ProjectService projects, WorkflowRunner runner, HttpContext context, CancellationToken token) =>
        {
            var project = Access(projects, context, id, ProjectRole.Builder).Project;
            var workflow = request.Workflow ?? throw new GearsException(GearsError.Validation, "Send the workflow to run.");
            return Results.Ok(await runner.RunAsync(project, context.CurrentUser(), workflow, request.Values, "Manual", token));
        });

        workflows.MapGet("/{name}", async (string id, string name, string? environment, ProjectService projects, WorkflowService service, HttpContext context,
            CancellationToken token) =>
            Results.Ok(await service.GetAsync(Access(projects, context, id, ProjectRole.Viewer).Project, Kind(environment), name, token)));

        workflows.MapPost("/check", (string id, WorkflowRequest request, ProjectService projects, WorkflowService service, EnvironmentService environments,
            HttpContext context) =>
        {
            var project = Access(projects, context, id, ProjectRole.Viewer).Project;
            return Results.Ok(service.Check(project, EnvironmentSlug.Development, environments.Info(project, EnvironmentSlug.Development).AppliedCommit, Required(request)));
        });

        workflows.MapPost("", async (string id, WorkflowRequest request, ProjectService projects, WorkflowService service, HttpContext context, CancellationToken token) =>
        {
            var project = Access(projects, context, id, ProjectRole.Builder).Project;
            var saved = await service.SaveAsync(project, context.CurrentUser(), Required(request), null, token);
            return Results.Created($"/api/projects/{id}/workflows/{saved.Pipeline.Name}", saved);
        });

        workflows.MapPut("/{name}", async (string id, string name, WorkflowRequest request, ProjectService projects, WorkflowService service, HttpContext context,
            CancellationToken token) =>
        {
            var project = Access(projects, context, id, ProjectRole.Builder).Project;
            return Results.Ok(await service.SaveAsync(project, context.CurrentUser(), Required(request), name, token));
        });

        workflows.MapDelete("/{name}", async (string id, string name, ProjectService projects, WorkflowService service, HttpContext context, CancellationToken token) =>
        {
            var project = Access(projects, context, id, ProjectRole.Builder).Project;
            return Results.Ok(new { commit = await service.DeleteAsync(project, context.CurrentUser(), name, token) });
        });

        return api;
    }

    private static PipelineDefinition Required(WorkflowRequest request)
        => request.Workflow ?? throw new GearsException(GearsError.Validation, "Send the workflow.");

    private static EnvironmentSlug Kind(string? environment) => HostingEndpoints.Kind(environment ?? "development");

    private static ProjectAccess Access(ProjectService projects, HttpContext context, string id, ProjectRole minimum)
        => projects.Get(context.CurrentUser(), Key.TryParse(id, out var key) ? key : throw new GearsException(GearsError.NotFound, "No such project."), minimum);
}
