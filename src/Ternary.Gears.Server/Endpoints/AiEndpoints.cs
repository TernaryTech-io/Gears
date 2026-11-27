using System.Text.Json;
using System.Text.Json.Serialization;
using Ternary.Data;
using Ternary.Gears.Ai;
using Ternary.Gears.Licensing;
using Ternary.Gears.Projects;
using Ternary.Gears.Records;
using Ternary.Gears.Server.Auth;
using Ternary.Gears.Workspaces;

namespace Ternary.Gears.Server.Endpoints;

/// <summary>Settings to test: the form as it is, saved or not (none: the saved settings).</summary>
public sealed record AiTestRequest(AiSettingsInput? Settings);

/// <summary>
/// Administration › AI (AI-Studio-Plan step 1): the install's provider (administrators), its
/// connection test and this month's use, and whether the person asking can use AI (for the Studio
/// to show or hide its chat boxes). A chat's turn (step 3) is streamed back as it goes, one JSON
/// event a line (<c>application/x-ndjson</c>).
/// </summary>
internal static class AiEndpoints
{
    public static RouteGroupBuilder MapAiEndpoints(this RouteGroupBuilder api)
    {
        var ai = api.MapGroup("/ai").RequireAuthorization();
        ai.MapGet("/status", (GearsAi service, HttpContext context) => Results.Ok(service.Status(context.CurrentUser())));
        ai.MapGet("/settings", (GearsAi service, HttpContext context) =>
        {
            context.RequireAdmin();
            return Results.Ok(service.View());
        });
        ai.MapPut("/settings", (AiSettingsInput request, GearsAi service, HttpContext context) =>
        {
            context.RequireAdmin();
            return Results.Ok(service.Save(request));
        });
        ai.MapPost("/test", async (AiTestRequest request, GearsAi service, HttpContext context, CancellationToken token) =>
            Results.Ok(await service.TestAsync(context.RequireAdmin(), request.Settings, token)));
        ai.MapGet("/usage", (GearsAi service, HttpContext context) =>
        {
            context.RequireAdmin();
            return Results.Ok(service.Usage());
        });

        // Sample data (step 5): what the project has, and loading it into Development again (Builders).
        api.MapGet("/projects/{id}/samples", async (string id, ProjectService projects, AiSamples samples, HttpContext context, CancellationToken token) =>
            Results.Ok(await samples.StateAsync(ProjectOf(projects, context, id, ProjectRole.Viewer), token))).RequireAuthorization();
        api.MapPost("/projects/{id}/samples/load", async (string id, ProjectService projects, AiSamples samples, EnvironmentService environments, HttpContext context,
            CancellationToken token) =>
        {
            var project = ProjectOf(projects, context, id, ProjectRole.Builder);
            var commit = environments.Info(project, EnvironmentSlug.Development).AppliedCommit
                ?? throw new GearsException(GearsError.Conflict, "Development isn't built yet: build, and the samples load with it.");
            var load = await samples.LoadAsync(project, EnvironmentSlug.Development, commit, force: true, token);
            return Results.Ok(new { load.Loaded, load.Removed, Summary = AiSamples.Describe(load) });
        }).RequireAuthorization();

        // A turn of a chat in a project: Builders, while AI is theirs to use and the project can be saved.
        api.MapPost("/projects/{id}/ai/chat", async (string id, AiTurnRequest request, ProjectService projects, GearsAi service, AiTurns turns, LicenseService licenses,
            HttpContext context, CancellationToken token) =>
        {
            var user = context.CurrentUser();
            var project = ProjectOf(projects, context, id, ProjectRole.Builder);
            licenses.EnsureWritable();
            if (service.Status(user) is { Available: false } status)
                throw new GearsException(GearsError.Forbidden, status.Reason!);
            context.Response.ContentType = "application/x-ndjson";
            context.Response.Headers.CacheControl = "no-cache";
            await context.Response.StartAsync(token);
            async Task EmitAsync(AiEvent e)
            {
                await context.Response.WriteAsync(JsonSerializer.Serialize(e, Events) + "\n", token);
                await context.Response.Body.FlushAsync(token);
            }
            try
            {
                await turns.RunAsync(user, project, request, EmitAsync, token);
            }
            catch (GearsException e)
            {
                // Once the stream has started, a problem is an event, not a status.
                await EmitAsync(new AiEvent("error", e.Message));
                await EmitAsync(new AiEvent("done"));
            }
        }).RequireAuthorization();
        return api;
    }

    private static GearsProject ProjectOf(ProjectService projects, HttpContext context, string id, ProjectRole minimum)
        => projects.Get(context.CurrentUser(), Key.TryParse(id, out var key) ? key : throw new GearsException(GearsError.NotFound, "No such project."), minimum).Project;

    private static readonly JsonSerializerOptions Events = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };
}
