using Ternary.Data;
using Ternary.Gears.Files;
using Ternary.Gears.Projects;
using Ternary.Gears.Records;
using Ternary.Gears.Server.Auth;

namespace Ternary.Gears.Server.Endpoints;

/// <summary>Saves the project's File Categories, in order: those left out are removed. Their file types are the Model Builder's.</summary>
public sealed record SaveFileCategoriesRequest(List<FileCategory>? Categories);

internal static class FileCategoryEndpoints
{
    /// <summary>
    /// <c>/api/projects/{id}/file-categories</c>: the project's File Categories (Schema › File
    /// Categories, File-Storage-Plan S6b step 2), with the reserved ones. Anyone on the project
    /// reads them; Builders change them.
    /// </summary>
    public static RouteGroupBuilder MapFileCategoryEndpoints(this RouteGroupBuilder api)
    {
        var categories = api.MapGroup("/projects/{id}/file-categories").RequireAuthorization();

        categories.MapGet("", async (string id, ProjectService projects, FileCategoryService service, HttpContext context, CancellationToken token) =>
            Results.Ok(await service.GetAsync(Access(projects, context, id, ProjectRole.Viewer).Project, token)));

        categories.MapPut("", async (string id, SaveFileCategoriesRequest request, ProjectService projects, FileCategoryService service, HttpContext context,
            CancellationToken token) =>
        {
            var saved = await service.SaveAsync(Access(projects, context, id, ProjectRole.Builder).Project, context.CurrentUser(), request.Categories ?? [], token);
            return saved.Issues.Count > 0
                ? Results.Json(new { error = "invalid_categories", title = "Some File Categories have problems.", saved.Issues }, statusCode: StatusCodes.Status400BadRequest)
                : Results.Ok(saved.State);
        });
        return api;
    }

    private static ProjectAccess Access(ProjectService projects, HttpContext context, string id, ProjectRole minimum)
        => projects.Get(context.CurrentUser(), Key.TryParse(id, out var key) ? key : throw new GearsException(GearsError.NotFound, "No such project."), minimum);
}
