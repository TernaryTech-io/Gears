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

/// <summary>A template to start a pipeline or workflow from (File-Storage-Plan S8 step 6): its name, and the values the template asks for.</summary>
public sealed record TemplateRequest(string Name, Dictionary<string, string?>? Values);

/// <summary>Pipelines' or workflows' groups, arranged: each group's name and items, in order (System first, as it was).</summary>
public sealed record GroupsRequest(IReadOnlyList<AutomationGroupEntry>? Groups);

/// <summary>Execute step: the pipeline as drawn, the node to run, and its input states (none for a first step).</summary>
public sealed record StepRequest(PipelineDefinition Pipeline, string Node, List<System.Text.Json.Nodes.JsonObject>? Inputs);

/// <summary>A trigger's items (Trigger-Models-Plan step 3): its type and settings, how many, the seed, and whether it's a pipeline's.</summary>
public sealed record TriggerItemsRequest(string? Type, System.Text.Json.Nodes.JsonObject? Settings, int? Count, int? Seed, string? Kind);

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

        // Start from a template (File-Storage-Plan S8 step 6): Gears' own, for pipelines or workflows. Building one
        // gives an ordinary definition for the editor, unsaved, with what a check finds in it.
        var templates = api.MapGroup("/projects/{id}/automation-templates").RequireAuthorization();
        templates.MapGet("", (string id, string? kind, ProjectService projects, HttpContext context) =>
        {
            Access(projects, context, id, ProjectRole.Viewer);
            return Results.Ok(AutomationTemplates.All.Where(t => kind is null || string.Equals(t.Kind, kind, StringComparison.OrdinalIgnoreCase)));
        });
        templates.MapPost("/{template}", (string id, string template, TemplateRequest request, ProjectService projects, HttpContext context) =>
        {
            Access(projects, context, id, ProjectRole.Builder);
            var found = AutomationTemplates.Find(template) ?? throw new GearsException(GearsError.NotFound, $"There's no template {template}.");
            if (string.IsNullOrWhiteSpace(request.Name))
                throw new GearsException(GearsError.Validation, "Give it a name.");
            var definition = AutomationTemplates.Create(found, request.Name, request.Values ?? []);
            return Results.Ok(new { pipeline = definition, issues = PipelineChecks.Check(definition, NodeHost.Standard) });
        });

        // What a trigger with a model sends, and test data for it (Trigger-Models-Plan step 3): items made
        // by rules from Development's models at its head. Anyone on the project; nothing is saved.
        api.MapPost("/projects/{id}/automation/trigger-items", async (string id, TriggerItemsRequest request, ProjectService projects, Modeling.ModelService models,
            HttpContext context, CancellationToken token) =>
        {
            var project = Access(projects, context, id, ProjectRole.Viewer).Project;
            if (string.IsNullOrWhiteSpace(request.Type))
                throw new GearsException(GearsError.Validation, "Say which trigger.");
            var document = (await models.ReadAsync(project, token, shapes: true)).Document;
            return Results.Ok(TriggerItems.Make(document, request.Type.Trim(), request.Settings ?? [], request.Count ?? 3, request.Seed ?? 1,
                pipeline: string.Equals(request.Kind, "pipeline", StringComparison.OrdinalIgnoreCase)));
        }).RequireAuthorization();

        // Their groups and the workflows' (.gears/groups.json): read by anyone on the project, in an
        // environment; arranged by Builders on Development, committed at once.
        var groups = api.MapGroup("/projects/{id}/automation-groups/{kind}").RequireAuthorization();
        AutomationFiles FilesOf(string kind, IServiceProvider services) => kind switch
        {
            "pipelines" => services.GetRequiredService<PipelineService>(),
            "workflows" => services.GetRequiredService<WorkflowService>(),
            _ => throw new GearsException(GearsError.NotFound, "Groups are for pipelines or workflows.")
        };
        groups.MapGet("", async (string id, string kind, string? environment, ProjectService projects, HttpContext context, CancellationToken token) =>
            Results.Ok(new { groups = await FilesOf(kind, context.RequestServices).GroupsAsync(Access(projects, context, id, ProjectRole.Viewer).Project, Kind(environment), token) }));
        groups.MapPut("", async (string id, string kind, GroupsRequest request, ProjectService projects, HttpContext context, CancellationToken token) =>
        {
            var access = Access(projects, context, id, ProjectRole.Builder);
            return Results.Ok(new { groups = await FilesOf(kind, context.RequestServices).SaveGroupsAsync(access.Project, context.CurrentUser(), request.Groups ?? [], token) });
        });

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
