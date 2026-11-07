using Ternary.Data;
using Ternary.Gears.Projects;
using Ternary.Gears.Records;
using Ternary.Gears.Server.Auth;
using Ternary.Gears.Vault;

namespace Ternary.Gears.Server.Endpoints;

/// <summary>A secret's description, and its new value: none keeps the value, an empty one clears it.</summary>
public sealed record VaultSecretRequest(string? Description, string? Value);

/// <summary>A secret's value, revealed.</summary>
public sealed record VaultValueResponse(string Name, string? Value);

internal static class VaultEndpoints
{
    /// <summary>
    /// An environment's vault, at <c>/api/projects/{id}/environments/{kind}/vault</c>: the secrets'
    /// names (anyone on the project; never values); add or change one (<c>PUT /{name}</c>), reveal
    /// its value (<c>/{name}/value</c>) and delete it (Builders and up).
    /// </summary>
    public static RouteGroupBuilder MapVaultEndpoints(this RouteGroupBuilder api)
    {
        var vault = api.MapGroup("/projects/{id}/environments/{kind}/vault");

        vault.MapGet("", (string id, string kind, ProjectService projects, ProjectVault secrets, HttpContext context) =>
            Results.Ok(secrets.List(Project(projects, context, id, ProjectRole.Viewer), Kind(kind))));

        vault.MapPut("/{name}", (string id, string kind, string name, VaultSecretRequest request, ProjectService projects, ProjectVault secrets,
            HttpContext context) =>
            Results.Ok(secrets.Set(Project(projects, context, id, ProjectRole.Builder), context.CurrentUser(), Kind(kind), name, request.Description, request.Value)));

        vault.MapGet("/{name}/value", (string id, string kind, string name, ProjectService projects, ProjectVault secrets, HttpContext context) =>
        {
            var value = secrets.Reveal(Project(projects, context, id, ProjectRole.Builder), Kind(kind), name);
            context.Response.Headers.CacheControl = "no-store";
            return Results.Ok(new VaultValueResponse(name, value));
        });

        vault.MapDelete("/{name}", (string id, string kind, string name, ProjectService projects, ProjectVault secrets, HttpContext context) =>
        {
            secrets.Delete(Project(projects, context, id, ProjectRole.Builder), Kind(kind), name);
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
