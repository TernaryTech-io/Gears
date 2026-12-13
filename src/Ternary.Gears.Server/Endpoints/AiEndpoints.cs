using System.Text.Json;
using System.Text.Json.Serialization;
using Ternary.Data;
using Ternary.Gears.Ai;
using Ternary.Gears.Licensing;
using Ternary.Gears.Modeling;
using Ternary.Gears.Projects;
using Ternary.Gears.Records;
using Ternary.Gears.Server.Auth;
using Ternary.Gears.Workspaces;

namespace Ternary.Gears.Server.Endpoints;

/// <summary>A note's text, to add or change.</summary>
public sealed record AiNoteRequest(string? Text);

/// <summary>A turn of the planning chat: the chat so far, and what the builder says now.</summary>
/// <summary>Carrying on a staged build: continue, retry, skip or change (a step, with its new instructions), and whether Gears builds it once through.</summary>
public sealed record AiBuildRunRequest(string? Action, string? Step, string? Instructions, bool Build = true);

/// <summary>A turn of planning: the chat so far, what the builder says, and the database they chose for the project.</summary>
public sealed record AiPlanRequest(IReadOnlyList<AiChatMessage>? History, string Message, DataSourceProvider? Provider = null);

/// <summary>A new project to make from an approved plan: its name, database, the plan, and whether to build it once made.</summary>
public sealed record AiScaffoldRequest(string Name, string? Description, DataSourceProvider? Provider, string? ConnectionString, AiPlan Plan, bool Build = true);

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
        // The turn log (AI-Build-Quality-Plan step 4), for administrators: the turns (a project's, or an outcome's), and one whole.
        ai.MapGet("/turns", (string? project, string? outcome, int? take, AiTurnLog log, HttpContext context) =>
        {
            context.RequireAdmin();
            return Results.Ok(log.List(project, outcome, take ?? 100));
        });
        ai.MapGet("/turns/{turn}", (string turn, AiTurnLog log, HttpContext context) =>
        {
            context.RequireAdmin();
            return Results.Ok(log.Get(turn));
        });

        // "What do you want to build?" (step 6): planning by chat, with no project yet; then the project, made and built from the plan.
        ai.MapPost("/plan", async (AiPlanRequest request, GearsAi service, AiPlans plans, HttpContext context, CancellationToken token) =>
        {
            var user = context.CurrentUser();
            if (service.Status(user) is { Available: false } status)
                throw new GearsException(GearsError.Forbidden, status.Reason!);
            await StreamAsync(context, emit => plans.TurnAsync(user, request.History, request.Message, emit, token, request.Provider), token);
        });
        ai.MapPost("/scaffold", async (AiScaffoldRequest request, GearsAi service, AiBuilds builds, ProjectService projects, LicenseService licenses,
            HttpContext context, CancellationToken token) =>
        {
            var user = context.CurrentUser();
            licenses.EnsureWritable();
            if (service.Status(user) is { Available: false } status)
                throw new GearsException(GearsError.Forbidden, status.Reason!);
            var provider = request.Provider ?? DataSourceProvider.SqlLite;
            if (string.IsNullOrWhiteSpace(request.ConnectionString) && provider is not (DataSourceProvider.SqlLite or DataSourceProvider.LiteDb))
                throw new GearsException(GearsError.Validation, "Enter the Development database's connection string.");
            var plan = request.Plan ?? throw new GearsException(GearsError.Validation, "Send the plan.");
            var project = projects.Create(user, string.IsNullOrWhiteSpace(request.Name) ? plan.Name : request.Name.Trim(),
                string.IsNullOrWhiteSpace(request.Description) ? plan.Description : request.Description.Trim(), provider, request.ConnectionString?.Trim());
            // A staged build (AI-Build-Quality-Plan step 6): the plan kept, and built step by step, each step its own change.
            var staged = builds.Start(user, project, plan);
            await StreamAsync(context, async emit =>
            {
                await emit(new AiEvent("project", project.Id.ToString()));
                await emit(new AiEvent("staged", JsonSerializer.Serialize(staged, AiSpecs.Json)));
                await builds.RunAsync(user, project, staged.Id, null, emit, request.Build, token);
                await emit(new AiEvent("done"));
            }, token);
        });

        // A project's staged build: where it is, and carrying on (again, past a step, or with a step changed).
        api.MapGet("/projects/{id}/ai/builds/latest", (string id, ProjectService projects, AiBuilds builds, HttpContext context) =>
            builds.Latest(ProjectOf(projects, context, id, ProjectRole.Builder)) is { } latest ? Results.Ok(latest) : Results.NoContent()).RequireAuthorization();
        api.MapPost("/projects/{id}/ai/builds/{build}/run", async (string id, string build, AiBuildRunRequest request, GearsAi service, ProjectService projects, AiBuilds builds,
            LicenseService licenses, HttpContext context, CancellationToken token) =>
        {
            var user = context.CurrentUser();
            licenses.EnsureWritable();
            if (service.Status(user) is { Available: false } status)
                throw new GearsException(GearsError.Forbidden, status.Reason!);
            var project = ProjectOf(projects, context, id, ProjectRole.Builder);
            await StreamAsync(context, async emit =>
            {
                var view = await builds.RunAsync(user, project, build, new AiBuildAction(request.Action ?? "continue", request.Step, request.Instructions), emit, request.Build, token);
                await emit(new AiEvent("staged", JsonSerializer.Serialize(view, AiSpecs.Json)));
                await emit(new AiEvent("done"));
            }, token);
        }).RequireAuthorization();

        // Notes the AI keeps (step 7): a builder's own, and a project's (its Builders').
        ai.MapGet("/notes", (AiNotes notes, HttpContext context) => Results.Ok(notes.Mine(context.CurrentUser())));
        ai.MapPost("/notes", (AiNoteRequest request, AiNotes notes, HttpContext context) => Results.Ok(notes.Add(context.CurrentUser(), null, request.Text ?? "")));
        ai.MapPut("/notes/{noteId}", (string noteId, AiNoteRequest request, AiNotes notes, HttpContext context) =>
            Results.Ok(notes.Update(context.CurrentUser(), null, noteId, request.Text ?? "")));
        ai.MapDelete("/notes/{noteId}", (string noteId, AiNotes notes, HttpContext context) =>
        {
            notes.Delete(context.CurrentUser(), null, noteId);
            return Results.NoContent();
        });
        var projectNotes = api.MapGroup("/projects/{id}/ai/notes").RequireAuthorization();
        projectNotes.MapGet("", (string id, ProjectService projects, AiNotes notes, HttpContext context) => Results.Ok(notes.Of(ProjectOf(projects, context, id, ProjectRole.Builder))));
        projectNotes.MapPost("", (string id, AiNoteRequest request, ProjectService projects, AiNotes notes, HttpContext context) =>
            Results.Ok(notes.Add(context.CurrentUser(), ProjectOf(projects, context, id, ProjectRole.Builder), request.Text ?? "")));
        projectNotes.MapPut("/{noteId}", (string id, string noteId, AiNoteRequest request, ProjectService projects, AiNotes notes, HttpContext context) =>
            Results.Ok(notes.Update(context.CurrentUser(), ProjectOf(projects, context, id, ProjectRole.Builder), noteId, request.Text ?? "")));
        projectNotes.MapDelete("/{noteId}", (string id, string noteId, ProjectService projects, AiNotes notes, HttpContext context) =>
        {
            notes.Delete(context.CurrentUser(), ProjectOf(projects, context, id, ProjectRole.Builder), noteId);
            return Results.NoContent();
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
            return Results.Ok(new { load.Loaded, load.Replaced, load.Kept, Summary = AiSamples.Describe(load) });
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
            await StreamAsync(context, emit => turns.RunAsync(user, project, request, emit, token), token);
        }).RequireAuthorization();
        return api;
    }

    /// <summary>Streams what <paramref name="run"/> emits, one JSON event a line; once started, a problem is an event, not a status.</summary>
    private static async Task StreamAsync(HttpContext context, Func<Func<AiEvent, Task>, Task> run, CancellationToken token)
    {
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
            await run(EmitAsync);
        }
        catch (GearsException e)
        {
            await EmitAsync(new AiEvent("error", e.Message));
            await EmitAsync(new AiEvent("done"));
        }
    }

    private static GearsProject ProjectOf(ProjectService projects, HttpContext context, string id, ProjectRole minimum)
        => projects.Get(context.CurrentUser(), Key.TryParse(id, out var key) ? key : throw new GearsException(GearsError.NotFound, "No such project."), minimum).Project;

    private static readonly JsonSerializerOptions Events = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };
}
