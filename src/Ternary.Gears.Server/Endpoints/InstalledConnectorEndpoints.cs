using Ternary.Data;
using Ternary.Gears.Connectors;
using Ternary.Gears.Projects;
using Ternary.Gears.Records;
using Ternary.Gears.Server.Auth;
using Ternary.Gears.Sharing;

namespace Ternary.Gears.Server.Endpoints;

/// <summary>A connector package to install from a feed: its id, a version (none: the newest stable) and a feed (none: the first that has it).</summary>
public sealed record InstallConnectorRequest(string? Id, string? Version, string? Feed);

/// <summary>An installed connector to add to a project: its id and a version (none: the newest installed).</summary>
public sealed record AddInstalledConnectorRequest(string? Id, string? Version);

internal static class InstalledConnectorEndpoints
{
    /// <summary>
    /// Connectors installed for the install (Connectors C5):
    /// <list type="bullet">
    /// <item><c>GET /api/installed-connectors</c>: each installed version and what it provides (anyone signed in; the projects using it for Administrators only);</item>
    /// <item><c>POST /api/installed-connectors</c>: installs a package from a feed (Administrators);</item>
    /// <item><c>DELETE /api/installed-connectors/{package}/{version}</c>: removes a version no project uses (Administrators);</item>
    /// <item><c>POST /api/projects/{id}/installed-connectors</c>: adds an installed connector to the project, as one commit (Builders).</item>
    /// </list>
    /// </summary>
    public static RouteGroupBuilder MapInstalledConnectorEndpoints(this RouteGroupBuilder api)
    {
        var installed = api.MapGroup("/installed-connectors").RequireAuthorization();

        installed.MapGet("", (InstalledConnectors service, ServerConnectors server, ProjectService projects, HttpContext context) =>
        {
            var user = context.CurrentUser();
            var all = user.IsAdmin ? projects.List(user).Select(a => a.Project).ToList() : [];
            return Results.Ok(service.Describe(c => user.IsAdmin ? server.UsedBy(c, all) : []));
        });

        installed.MapPost("", async (InstallConnectorRequest request, InstalledConnectors service, HttpContext context, CancellationToken token) =>
        {
            context.RequireAdmin();
            if (string.IsNullOrWhiteSpace(request.Id))
                throw new GearsException(GearsError.Validation, "Name the package.");
            var connector = await service.InstallAsync(context.CurrentUser(), request.Id.Trim(), request.Version, request.Feed, token);
            return Results.Ok(service.Describe(_ => []).First(v => v.Package == connector));
        });

        installed.MapDelete("/{package}/{version}", (string package, string version, InstalledConnectors service, ServerConnectors server, ProjectService projects,
            HttpContext context) =>
        {
            context.RequireAdmin();
            var connector = service.Find(package, version) ?? throw new GearsException(GearsError.NotFound, $"{package} {version} isn't installed.");
            var users = server.UsedBy(connector, projects.List(context.CurrentUser()).Select(a => a.Project));
            if (users.Count > 0)
                throw new GearsException(GearsError.Conflict,
                    $"{connector.Id} {connector.Version} is used by {string.Join(", ", users)}: remove it from {(users.Count == 1 ? "that project" : "those projects")} (and their environments) first.");
            service.Remove(connector.Id, connector.Version);
            return Results.NoContent();
        });

        api.MapPost("/projects/{id}/installed-connectors", async (string id, AddInstalledConnectorRequest request, ProjectService projects,
            NodePackageSources packages, HttpContext context, CancellationToken token) =>
        {
            var project = projects.Get(context.CurrentUser(), Key.TryParse(id, out var key) ? key : throw new GearsException(GearsError.NotFound, "No such project."),
                ProjectRole.Builder).Project;
            return Results.Ok(await packages.AddInstalledAsync(project, context.CurrentUser(), request.Id ?? "", request.Version, token));
        }).RequireAuthorization();
        return api;
    }
}
