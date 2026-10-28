using Ternary.Code.Core;
using Ternary.Data;
using Ternary.Gears.Modeling;
using Ternary.Gears.Projects;
using Ternary.Gears.Records;
using Ternary.Gears.Server.Auth;
using Ternary.Gears.Workspaces;

namespace Ternary.Gears.Server.Endpoints;

public sealed record SourceFileDto(string Path, string Content);
public sealed record CheckCodeRequest(List<SourceFileDto> Files, List<string>? Renames);

internal static class RepositoryEndpoints
{
    /// <summary>
    /// <c>/api/projects/{id}/repository</c>: what the <c>gears</c> CLI uses. Git goes through the
    /// server as bundles (D1): download (clone, pull), check generated code (build) and push.
    /// Reading the state needs Viewer; the rest needs Developer.
    /// </summary>
    public static RouteGroupBuilder MapRepositoryEndpoints(this RouteGroupBuilder api)
    {
        var repository = api.MapGroup("/projects/{id}/repository").RequireAuthorization();

        repository.MapGet("", async (string id, ProjectService projects, ProjectWorkspace workspace, HttpContext context, CancellationToken token) =>
        {
            var project = Access(projects, context, id, ProjectRole.Viewer).Project;
            var exists = workspace.Exists(project);
            return Results.Ok(new
            {
                exists,
                head = exists ? await workspace.HeadAsync(project, token) : null,
                project.Slug,
                project.RootNamespace,
                project.Provider
            });
        });

        repository.MapGet("/bundle", async (string id, string? since, ProjectService projects, ProjectWorkspace workspace, HttpContext context, CancellationToken token) =>
        {
            var project = Access(projects, context, id, ProjectRole.Developer).Project;
            if (!workspace.Exists(project))
                throw new GearsException(GearsError.Conflict, "The project has no repository yet. Save its model in the Studio first.");
            var file = Path.GetTempFileName();
            if (!await workspace.CreateBundleAsync(project, file, string.IsNullOrWhiteSpace(since) ? null : since, token))
            {
                File.Delete(file);
                return Results.NoContent();
            }
            context.Response.Headers["X-Gears-Head"] = await workspace.HeadAsync(project, token);
            // The file is deleted once sent.
            var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read, 81920, FileOptions.DeleteOnClose);
            return Results.File(stream, "application/x-git-bundle", $"{project.Slug}.bundle");
        });

        repository.MapPost("/check", async (string id, CheckCodeRequest request, ProjectService projects, ModelService models, HttpContext context, CancellationToken token) =>
        {
            var project = Access(projects, context, id, ProjectRole.Developer).Project;
            var renames = (request.Renames ?? []).Select(CodeRename.Parse).ToList();
            var result = await models.CheckCodeAsync(project, [.. request.Files.Select(f => new CodeSourceFile(f.Path, f.Content))], renames, token);
            return Results.Ok(new { result.Issues, result.Unsupported, result.Changes, result.NeedsConfirmation, result.CanSave });
        });

        repository.MapPost("/push", async (string id, string @base, bool? confirmed, string? message, [Microsoft.AspNetCore.Mvc.FromQuery] string[]? rename,
            ProjectService projects, ModelService models, HttpContext context, CancellationToken token) =>
        {
            var project = Access(projects, context, id, ProjectRole.Developer).Project;
            var renames = (rename ?? []).Select(CodeRename.Parse).ToList();
            var file = Path.GetTempFileName();
            try
            {
                await using (var target = File.Create(file))
                    await context.Request.Body.CopyToAsync(target, token);
                var result = await models.PushAsync(project, context.CurrentUser(), file, @base, confirmed == true, renames, message, token);
                var ingest = result.Ingest;
                if (result.NothingToPush)
                    return Results.Ok(new { nothingToPush = true });
                if (!ingest.CanSave)
                    return Results.Json(new { error = "invalid_push", title = "The pushed code can't be read into the model.", ingest.Issues, ingest.Unsupported, ingest.Changes }, statusCode: StatusCodes.Status400BadRequest);
                if (result.Run is null)
                    return Results.Json(new { error = "confirmation_required", title = "Some changes affect existing data. Push again with --confirm to accept them.", ingest.Changes }, statusCode: StatusCodes.Status409Conflict);
                return Results.Accepted($"/api/projects/{id}/builds/{result.Run.Id}", new { run = BuildRunDto.From(result.Run, false), ingest.Changes });
            }
            finally
            {
                File.Delete(file);
            }
        });
        return api;
    }

    private static ProjectAccess Access(ProjectService projects, HttpContext context, string id, ProjectRole minimum)
        => projects.Get(context.CurrentUser(), Key.TryParse(id, out var key) ? key : throw new GearsException(GearsError.NotFound, "No such project."), minimum);
}
