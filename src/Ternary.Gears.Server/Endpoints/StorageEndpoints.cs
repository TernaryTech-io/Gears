using System.Text.Json.Nodes;
using Ternary.Data;
using Ternary.Gears.Files;
using Ternary.Gears.Projects;
using Ternary.Gears.Records;
using Ternary.Gears.Server.Auth;

namespace Ternary.Gears.Server.Endpoints;

/// <summary>A storage's location to save: its kind's settings.</summary>
public sealed record StorageLocationRequest(JsonObject? Settings);

internal static class StorageEndpoints
{
    /// <summary>
    /// The project's storages (<c>.gears/storage.json</c>) and each environment's locations:
    /// <list type="bullet">
    /// <item><c>GET /api/projects/{id}/environments/{kind}/storages</c>, and <c>…/storages/{name}</c>: the storages there, with the kinds it knows (anyone on the project);</item>
    /// <item><c>POST /api/projects/{id}/storages</c>: adds a storage to Development (Builders and up);</item>
    /// <item><c>PUT</c> and <c>DELETE /api/projects/{id}/storages/{name}</c>: saves or removes one (Builders and up);</item>
    /// <item><c>GET</c> and <c>PUT …/environments/{kind}/storages/{name}/location</c>: where it is there, a Vault secret (Builders and up);</item>
    /// <item><c>POST …/storages/{name}/test</c>: opens it and lists its top; <c>POST …/storages/{name}/create</c>: makes a managed one's folder or bucket (Builders and up);</item>
    /// <item><c>GET …/environments/{kind}/storages/scans</c>: each connected storage's last scan there (anyone on the project); <c>POST …/storages/{name}/scan</c>: Scan now, its Index pipeline in the environment's Worker (Builders and up).</item>
    /// </list>
    /// </summary>
    public static RouteGroupBuilder MapStorageEndpoints(this RouteGroupBuilder api)
    {
        var environment = api.MapGroup("/projects/{id}/environments/{kind}/storages");

        environment.MapGet("", async (string id, string kind, ProjectService projects, ProjectStorages storages, HttpContext context, CancellationToken token) =>
            Results.Ok(await storages.ListAsync(Project(projects, context, id, ProjectRole.Viewer), Kind(kind), token)));

        environment.MapGet("/scans", async (string id, string kind, ProjectService projects, StorageScans scans, HttpContext context, CancellationToken token) =>
            Results.Ok(await scans.ListAsync(Project(projects, context, id, ProjectRole.Viewer), Kind(kind), token)));

        environment.MapPost("/{name}/scan", async (string id, string kind, string name, ProjectService projects, StorageScans scans, HttpContext context,
            CancellationToken token) =>
            Results.Ok(await scans.ScanNowAsync(Project(projects, context, id, ProjectRole.Builder), context.CurrentUser(), Kind(kind), name, token)));

        environment.MapGet("/{name}", async (string id, string kind, string name, ProjectService projects, ProjectStorages storages, HttpContext context,
            CancellationToken token) =>
            Results.Ok(await storages.GetAsync(Project(projects, context, id, ProjectRole.Viewer), Kind(kind), name, token)));

        environment.MapGet("/{name}/location", async (string id, string kind, string name, ProjectService projects, ProjectStorages storages, HttpContext context,
            CancellationToken token) =>
        {
            context.Response.Headers.CacheControl = "no-store";
            return Results.Ok(await storages.ReadLocationAsync(Project(projects, context, id, ProjectRole.Builder), Kind(kind), name, token));
        });

        environment.MapPut("/{name}/location", async (string id, string kind, string name, StorageLocationRequest request, ProjectService projects,
            ProjectStorages storages, HttpContext context, CancellationToken token) =>
            Results.Ok(await storages.SaveLocationAsync(Project(projects, context, id, ProjectRole.Builder), context.CurrentUser(), Kind(kind), name,
                request.Settings ?? [], token)));

        environment.MapPost("/{name}/test", async (string id, string kind, string name, ProjectService projects, ProjectStorages storages, HttpContext context,
            CancellationToken token) =>
            Results.Ok(await storages.TestAsync(Project(projects, context, id, ProjectRole.Builder), Kind(kind), name, token)));

        environment.MapPost("/{name}/create", async (string id, string kind, string name, ProjectService projects, ProjectStorages storages, HttpContext context,
            CancellationToken token) =>
            Results.Ok(await storages.CreateAsync(Project(projects, context, id, ProjectRole.Builder), Kind(kind), name, token)));

        var definitions = api.MapGroup("/projects/{id}/storages");

        // ?index=hourly|daily|manual|none (&at=02:00): the Index pipeline a connected storage gets when nothing scans it yet.
        definitions.MapPost("", async (string id, StorageDefinition storage, string? index, string? at, ProjectService projects, ProjectStorages storages,
            HttpContext context, CancellationToken token) =>
            Results.Ok(await storages.SaveAsync(Project(projects, context, id, ProjectRole.Builder), context.CurrentUser(), storage, adding: true, token, index, at)));

        definitions.MapPut("/{name}", async (string id, string name, StorageDefinition storage, string? index, string? at, ProjectService projects,
            ProjectStorages storages, HttpContext context, CancellationToken token) =>
        {
            storage.Name = name;
            return Results.Ok(await storages.SaveAsync(Project(projects, context, id, ProjectRole.Builder), context.CurrentUser(), storage, adding: false, token, index, at));
        });

        definitions.MapDelete("/{name}", async (string id, string name, ProjectService projects, ProjectStorages storages, HttpContext context,
            CancellationToken token) =>
        {
            await storages.DeleteAsync(Project(projects, context, id, ProjectRole.Builder), context.CurrentUser(), name, token);
            return Results.NoContent();
        });

        return api;
    }

    private static GearsProject Project(ProjectService projects, HttpContext context, string id, ProjectRole minimum)
        => projects.Get(context.CurrentUser(), Key.TryParse(id, out var key) ? key : throw new GearsException(GearsError.NotFound, "No such project."), minimum).Project;

    private static EnvironmentSlug Kind(string kind)
        => EnvironmentSlug.TryParse(kind, out var value)
            ? value
            : throw new GearsException(GearsError.NotFound, $"No environment {kind}.");
}
