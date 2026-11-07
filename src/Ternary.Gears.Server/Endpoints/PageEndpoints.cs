using Ternary.Data;
using Ternary.Gears.Pages;
using Ternary.Gears.Projects;
using Ternary.Gears.Records;
using Ternary.Gears.Server.Auth;
using Ternary.Gears.Workspaces;

namespace Ternary.Gears.Server.Endpoints;

public sealed record PageSetDto(string? Commit, IReadOnlyList<PageDocument> Pages, IReadOnlyList<PageIssue> Issues)
{
    public static PageSetDto From(PageSet set) => new(set.Commit, set.Pages, set.Issues);
}

public sealed record PageDto(string Commit, PageDocument Page);

/// <summary>Saves a page: a new one without <paramref name="OriginalName"/>, otherwise that one (renamed if <c>page.name</c> differs).</summary>
public sealed record SavePageRequest(PageDocument? Page, string? OriginalName);

internal static class PageEndpoints
{
    /// <summary>
    /// <c>/api/page-builder/components</c>: the component types, for anyone signed in.
    /// <c>/api/projects/{id}/pages</c>: the Page Builder's pages (read: Viewer, at Development's
    /// head or another environment's commit with <c>?environment=</c>; save and delete: Builder).
    /// </summary>
    public static RouteGroupBuilder MapPageEndpoints(this RouteGroupBuilder api)
    {
        api.MapGet("/page-builder/components", () => Results.Ok(ComponentCatalog.Dto)).RequireAuthorization();

        var pages = api.MapGroup("/projects/{id}/pages").RequireAuthorization();

        pages.MapGet("", async (string id, string? environment, ProjectService projects, PageService service, EnvironmentService environments,
            HttpContext context, CancellationToken token) =>
        {
            var project = Access(projects, context, id, ProjectRole.Viewer).Project;
            var kind = environment is null ? EnvironmentSlug.Development : HostingEndpoints.Kind(environment);
            if (kind == EnvironmentSlug.Development)
                return Results.Ok(PageSetDto.From(await service.ListAsync(project, token)));
            return environments.Info(project, kind).AppliedCommit is { } commit
                ? Results.Ok(PageSetDto.From(await service.AtCommitAsync(project, commit, token)))
                : Results.Ok(new PageSetDto(null, [], []));
        });

        pages.MapGet("/{name}", async (string id, string name, ProjectService projects, PageService service, HttpContext context, CancellationToken token) =>
        {
            var (commit, page) = await service.GetAsync(Access(projects, context, id, ProjectRole.Viewer).Project, name, token);
            return Results.Ok(new PageDto(commit, page));
        });

        pages.MapPut("/{name}", async (string id, string name, SavePageRequest request, ProjectService projects, PageService service, HttpContext context, CancellationToken token) =>
        {
            var access = Access(projects, context, id, ProjectRole.Builder);
            if (request.Page is null)
                throw new GearsException(GearsError.Validation, "Send the page.");
            return Results.Ok(PageSetDto.From(await service.SaveAsync(access.Project, context.CurrentUser(), request.Page, request.OriginalName, token)));
        });

        pages.MapDelete("/{name}", async (string id, string name, ProjectService projects, PageService service, HttpContext context, CancellationToken token) =>
            Results.Ok(PageSetDto.From(await service.DeleteAsync(Access(projects, context, id, ProjectRole.Builder).Project, context.CurrentUser(), name, token))));

        return api;
    }

    private static ProjectAccess Access(ProjectService projects, HttpContext context, string id, ProjectRole minimum)
        => projects.Get(context.CurrentUser(), Key.TryParse(id, out var key) ? key : throw new GearsException(GearsError.NotFound, "No such project."), minimum);
}
