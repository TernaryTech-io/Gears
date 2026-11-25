using Ternary.Data;
using Ternary.Gears.ApiBuilder;
using Ternary.Gears.Projects;
using Ternary.Gears.Records;
using Ternary.Gears.Server.Auth;
using Ternary.Gears.Users;

namespace Ternary.Gears.Server.Endpoints;

/// <summary>Saves models' API settings; models not named keep theirs.</summary>
public sealed record ApiEndpointsRequest(List<ApiEndpointSetting>? Endpoints);

/// <summary>An Api Key as the Studio lists it, never with the key itself.</summary>
/// <param name="Prefix">The key's first characters, to recognize it.</param>
/// <param name="CreatedBy">Who made it (for a user key, who it acts as).</param>
/// <param name="Mine">Whether the caller made it.</param>
public sealed record ApiKeyDto(string Id, ApiKeyKind Kind, string Name, string Prefix, DateTime CreatedAt, string CreatedBy, DateTime? LastUsed, bool Mine);

/// <summary>A key just made: <paramref name="Key"/> is shown this once.</summary>
public sealed record CreatedApiKeyDto(ApiKeyDto Record, string Key);

/// <summary>Makes a key: a service's (Builders) or the caller's own.</summary>
public sealed record CreateApiKeyRequest(ApiKeyKind Kind, string? Name);

internal static class ApiBuilderEndpoints
{
    /// <summary>
    /// <c>/api/projects/{id}/api-builder</c>: which models the app API exposes to service and user
    /// keys, and what they may do with each. Anyone on the project reads them; Builders change them.
    /// </summary>
    public static RouteGroupBuilder MapApiBuilderEndpoints(this RouteGroupBuilder api)
    {
        var builder = api.MapGroup("/projects/{id}/api-builder").RequireAuthorization();

        builder.MapGet("", async (string id, ProjectService projects, ApiBuilderService apis, HttpContext context, CancellationToken token) =>
            Results.Ok(await apis.GetAsync(Access(projects, context, id, ProjectRole.Viewer).Project, token)));

        builder.MapPut("/endpoints", async (string id, ApiEndpointsRequest request, ProjectService projects, ApiBuilderService apis, HttpContext context, CancellationToken token) =>
            Results.Ok(await apis.SaveAsync(Access(projects, context, id, ProjectRole.Builder).Project, context.CurrentUser(), request.Endpoints ?? [], token)));

        // Model access per User Group (File-Storage-Plan S6a step 4): anyone on the project reads it; Builders change it.
        api.MapGet("/projects/{id}/model-access", async (string id, ProjectService projects, ModelAccessService access, HttpContext context, CancellationToken token) =>
            Results.Ok(await access.GetAsync(Access(projects, context, id, ProjectRole.Viewer).Project, token))).RequireAuthorization();

        api.MapPut("/projects/{id}/model-access", async (string id, ModelAccessFile request, ProjectService projects, ModelAccessService access, HttpContext context,
            CancellationToken token) =>
            Results.Ok(await access.SaveAsync(Access(projects, context, id, ProjectRole.Builder).Project, context.CurrentUser(), request, token))).RequireAuthorization();

        // An environment's Api Keys: each member sees and makes their own; Builders service keys too; Owners see and revoke all.
        var keys = api.MapGroup("/projects/{id}/environments/{kind}/api-keys").RequireAuthorization();

        keys.MapGet("", (string id, string kind, ProjectService projects, ApiKeyService service, UserService users, HttpContext context) =>
        {
            var access = Access(projects, context, id, ProjectRole.Viewer);
            var user = context.CurrentUser();
            return Results.Ok(service.List(access.Project, HostingEndpoints.Kind(kind), user, access.Role).Select(k => Dto(k, user, users)));
        });

        keys.MapPost("", (string id, string kind, CreateApiKeyRequest request, ProjectService projects, ApiKeyService service, UserService users, HttpContext context) =>
        {
            var access = Access(projects, context, id, ProjectRole.Viewer);
            var user = context.CurrentUser();
            var (record, key) = service.Create(access.Project, HostingEndpoints.Kind(kind), user, access.Role, request.Kind, request.Name);
            return Results.Ok(new CreatedApiKeyDto(Dto(record, user, users), key));
        });

        keys.MapDelete("/{keyId}", (string id, string kind, string keyId, ProjectService projects, ApiKeyService service, HttpContext context) =>
        {
            var access = Access(projects, context, id, ProjectRole.Viewer);
            service.Revoke(access.Project, HostingEndpoints.Kind(kind), context.CurrentUser(), access.Role,
                Key.TryParse(keyId, out var parsed) ? parsed : throw new GearsException(GearsError.NotFound, "No such key."));
            return Results.NoContent();
        });

        return api;
    }

    private static ApiKeyDto Dto(ApiKey key, GearsUser caller, UserService users)
    {
        string maker;
        try
        {
            maker = users.Get(key.CreatedBy).Name;
        }
        catch (GearsException)
        {
            maker = "A removed user";
        }
        return new ApiKeyDto(key.Id.ToString(), key.Kind, key.Name, key.Prefix, key.Version.CreatedAt, maker, key.LastUsed, key.CreatedBy == caller.Id);
    }

    private static ProjectAccess Access(ProjectService projects, HttpContext context, string id, ProjectRole minimum)
        => projects.Get(context.CurrentUser(), Key.TryParse(id, out var key) ? key : throw new GearsException(GearsError.NotFound, "No such project."), minimum);
}
