using System.Text.Json.Nodes;
using Ternary.Data;
using Ternary.Gears.Integrations;
using Ternary.Gears.Projects;
using Ternary.Gears.Records;
using Ternary.Gears.Server.Auth;

namespace Ternary.Gears.Server.Endpoints;

/// <summary>A credential to save: its description, its shape, and its fields (a secret left out or blank keeps its value).</summary>
public sealed record CredentialRequest(string? Description, string Shape, JsonObject? Fields);

/// <summary>What a picker asks an options source for: the form's settings so far, what's typed, and the page.</summary>
public sealed record OptionsQuery(JsonObject? Settings, string? Filter, string? Cursor);

internal static class IntegrationEndpoints
{
    /// <summary>
    /// An environment's integrations and credentials:
    /// <list type="bullet">
    /// <item><c>GET /api/projects/{id}/environments/{kind}/integrations</c>: the credential shapes, storage kinds and integrations it can use (anyone on the project);</item>
    /// <item><c>POST …/integrations/options/{source}</c>: a page of an options source's values (Editors and up);</item>
    /// <item><c>GET /api/projects/{id}/environments/{kind}/vault/{name}/credential</c>: a credential's shape and fields, without its secrets (Builders and up);</item>
    /// <item><c>PUT …/vault/{name}/credential</c>: saves a credential's fields as its shape says (Builders and up);</item>
    /// <item><c>POST …/vault/{name}/credential/test</c>: tests it against the outside system (Builders and up).</item>
    /// </list>
    /// </summary>
    public static RouteGroupBuilder MapIntegrationEndpoints(this RouteGroupBuilder api)
    {
        var integrations = api.MapGroup("/projects/{id}/environments/{kind}/integrations");

        integrations.MapGet("", (string id, string kind, ProjectService projects, ProjectIntegrations known, HttpContext context) =>
            Results.Ok(known.Known(Project(projects, context, id, ProjectRole.Viewer), Kind(kind))));

        integrations.MapPost("/options/{source}", async (string id, string kind, string source, OptionsQuery query, ProjectService projects,
            ProjectIntegrations known, HttpContext context, CancellationToken token) =>
            Results.Ok(await known.OptionsAsync(Project(projects, context, id, ProjectRole.Editor), Kind(kind), source, query.Settings ?? [],
                query.Filter, query.Cursor, token)));

        var credential = api.MapGroup("/projects/{id}/environments/{kind}/vault/{name}/credential");

        credential.MapGet("", (string id, string kind, string name, ProjectService projects, ProjectIntegrations known, HttpContext context) =>
        {
            context.Response.Headers.CacheControl = "no-store";
            return Results.Ok(known.Read(Project(projects, context, id, ProjectRole.Builder), Kind(kind), name));
        });

        credential.MapPut("", (string id, string kind, string name, CredentialRequest request, ProjectService projects, ProjectIntegrations known,
            HttpContext context) =>
            Results.Ok(known.Save(Project(projects, context, id, ProjectRole.Builder), context.CurrentUser(), Kind(kind), name, request.Description,
                request.Shape, request.Fields ?? [])));

        credential.MapPost("/test", async (string id, string kind, string name, ProjectService projects, ProjectIntegrations known, HttpContext context,
            CancellationToken token) =>
            Results.Ok(await known.TestAsync(Project(projects, context, id, ProjectRole.Builder), Kind(kind), name, token)));

        return api;
    }

    private static GearsProject Project(ProjectService projects, HttpContext context, string id, ProjectRole minimum)
        => projects.Get(context.CurrentUser(), Key.TryParse(id, out var key) ? key : throw new GearsException(GearsError.NotFound, "No such project."), minimum).Project;

    private static EnvironmentSlug Kind(string kind)
        => EnvironmentSlug.TryParse(kind, out var value)
            ? value
            : throw new GearsException(GearsError.NotFound, $"No environment {kind}.");
}
