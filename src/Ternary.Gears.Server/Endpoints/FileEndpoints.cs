using Microsoft.AspNetCore.Http.Features;
using Ternary.Data;
using Ternary.Gears.Files;
using Ternary.Gears.Projects;
using Ternary.Gears.Records;
using Ternary.Gears.Server.Auth;

namespace Ternary.Gears.Server.Endpoints;

/// <summary>A file's new tags.</summary>
public sealed record FileTagsRequest(IReadOnlyList<string> Tags);

internal static class FileEndpoints
{
    /// <summary>
    /// An environment's Project Database file store, at <c>/api/projects/{id}/environments/{kind}/files</c>:
    /// the files (<c>?deleted=true</c> for deleted ones), <c>/totals</c> and <c>/tags</c>, and
    /// <c>/{file}/content</c> to download (anyone on the project); upload (the request body, its
    /// name in <c>?fileName=</c> and tags in <c>?tags=</c>), delete (hide), <c>/{file}/restore</c>
    /// and <c>/{file}/tags</c> (Editors and up); <c>/{file}/purge</c> (Builders and up).
    /// </summary>
    public static RouteGroupBuilder MapFileEndpoints(this RouteGroupBuilder api)
    {
        var files = api.MapGroup("/projects/{id}/environments/{kind}/files");

        files.MapGet("", (string id, string kind, bool? deleted, ProjectService projects, ProjectFiles stored, HttpContext context) =>
            Results.Ok(stored.List(Project(projects, context, id, ProjectRole.Viewer), Kind(kind), deleted ?? false)));

        files.MapGet("/totals", (string id, string kind, ProjectService projects, ProjectFiles stored, HttpContext context) =>
            Results.Ok(stored.Totals(Project(projects, context, id, ProjectRole.Viewer), Kind(kind))));

        files.MapGet("/tags", (string id, string kind, ProjectService projects, ProjectFiles stored, HttpContext context) =>
            Results.Ok(stored.Tags(Project(projects, context, id, ProjectRole.Viewer), Kind(kind))));

        // A file by its name, for a page that shows it: the newest one by that name. Images and PDFs
        // are shown in place (an SVG sandboxed); anything else is downloaded.
        files.MapGet("/named/{name}", (string id, string kind, string name, ProjectService projects, ProjectFiles stored, HttpContext context) =>
        {
            var download = stored.DownloadByName(Project(projects, context, id, ProjectRole.Viewer), Kind(kind), name)
                ?? throw new GearsException(GearsError.NotFound, $"There's no file named {name} in {kind}'s File Storage.");
            download.Content.Position = 0;
            var type = string.IsNullOrWhiteSpace(download.Info.MimeType) ? "application/octet-stream" : download.Info.MimeType;
            var shown = type.StartsWith("image/", StringComparison.Ordinal) || type == "application/pdf";
            PageEndpoints.SafeFile(context, type);
            return shown ? Results.File(download.Content, type) : Results.File(download.Content, type, download.Info.FileName);
        });

        files.MapGet("/{file}/content", (string id, string kind, string file, ProjectService projects, ProjectFiles stored, HttpContext context) =>
        {
            var download = stored.Download(Project(projects, context, id, ProjectRole.Viewer), Kind(kind), file);
            download.Content.Position = 0;
            return Results.File(download.Content, string.IsNullOrWhiteSpace(download.Info.MimeType) ? "application/octet-stream" : download.Info.MimeType,
                download.Info.FileName);
        });

        files.MapPost("", async (string id, string kind, string? fileName, string? tags, ProjectService projects, ProjectFiles stored,
            Ternary.Gears.Automation.AutomationEvents events, HttpContext context, CancellationToken token) =>
        {
            var project = Project(projects, context, id, ProjectRole.Editor);
            if (context.Features.Get<IHttpMaxRequestBodySizeFeature>() is { IsReadOnly: false } limit)
                limit.MaxRequestBodySize = ProjectFiles.MaxBytes;
            using var body = new MemoryStream();
            await context.Request.Body.CopyToAsync(body, token);
            var uploaded = stored.Upload(project, context.CurrentUser(), Kind(kind), fileName ?? "", body.ToArray(),
                (tags ?? "").Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries));
            // File arrived: the workflows listening for it start, in the background.
            _ = events.FileArrivedAsync(project, Kind(kind), new(uploaded.Id, uploaded.FileName, uploaded.Size, uploaded.DataSource, context.CurrentUser().Email));
            return Results.Ok(uploaded);
        });

        files.MapDelete("/{file}", (string id, string kind, string file, ProjectService projects, ProjectFiles stored, HttpContext context) =>
            Results.Ok(stored.Delete(Project(projects, context, id, ProjectRole.Editor), context.CurrentUser(), Kind(kind), file)));

        files.MapPost("/{file}/restore", (string id, string kind, string file, ProjectService projects, ProjectFiles stored, HttpContext context) =>
            Results.Ok(stored.Restore(Project(projects, context, id, ProjectRole.Editor), Kind(kind), file)));

        files.MapPut("/{file}/tags", (string id, string kind, string file, FileTagsRequest request, ProjectService projects, ProjectFiles stored,
            HttpContext context) =>
            Results.Ok(stored.SetTags(Project(projects, context, id, ProjectRole.Editor), Kind(kind), file, request.Tags ?? [])));

        files.MapPost("/{file}/purge", (string id, string kind, string file, ProjectService projects, ProjectFiles stored, HttpContext context) =>
        {
            stored.Purge(Project(projects, context, id, ProjectRole.Builder), Kind(kind), file);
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
