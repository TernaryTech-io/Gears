using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.Net.Http.Headers;
using Ternary.Data;
using Ternary.Gears.Files;
using Ternary.Gears.Projects;
using Ternary.Gears.Records;
using Ternary.Gears.Server.Auth;

namespace Ternary.Gears.Server.Endpoints;

/// <summary>A file's new tags.</summary>
public sealed record FileTagsRequest(IReadOnlyList<string> Tags);

/// <summary>A file's type to set (a file type model's name, or Unclassified) and its fields.</summary>
public sealed record FileTypeRequest(string? Type, System.Text.Json.Nodes.JsonObject? Values);

/// <summary>A file's link to a record: the record's model and id, and what it's linked as (none for a plain link).</summary>
public sealed record FileLinkRequest(string Model, string Record, string? Property);

/// <summary>An upload in parts to start: the file's name and whole length, its storage (none for App files), its SHA-256 when known, and its tags.</summary>
public sealed record UploadStartRequest(string FileName, long Length, string? Storage, string? Sha256, IReadOnlyList<string>? Tags);

internal static partial class FileEndpoints
{
    /// <summary>
    /// An environment's files, at <c>/api/projects/{id}/environments/{kind}/files</c>, through its
    /// catalog (<see cref="EnvironmentCatalogs"/>): App files and the storages the server can open.
    /// <list type="bullet">
    /// <item>The files (<c>?deleted=true</c> for deleted ones), <c>/totals</c>, <c>/tags</c>, and
    /// <c>/{file}/content</c> to download, with a <c>Range</c> header for part of it (anyone on the project).</item>
    /// <item>Upload in one request (the body; <c>?fileName=</c>, <c>?tags=</c>, and <c>?storage=</c>
    /// for a storage), delete (hide), <c>/{file}/restore</c> and <c>/{file}/tags</c> (Editors and up).</item>
    /// <item>Uploads in parts, for large files: <c>POST /uploads</c> starts one, <c>PUT /uploads/{session}?offset=</c>
    /// sends a part (the body), <c>GET /uploads/{session}</c> says what's arrived, <c>POST /uploads/{session}/finish</c>
    /// records the file, <c>DELETE /uploads/{session}</c> cancels it (Editors and up).</item>
    /// <item><c>/{file}/purge</c> (Builders and up).</item>
    /// </list>
    /// </summary>
    public static RouteGroupBuilder MapFileEndpoints(this RouteGroupBuilder api)
    {
        var files = api.MapGroup("/projects/{id}/environments/{kind}/files");

        files.MapGet("", (string id, string kind, bool? deleted, ProjectService projects, ProjectFiles stored, HttpContext context) =>
            Results.Ok(stored.List(Project(projects, context, id, ProjectRole.Viewer), Kind(kind), deleted ?? false)));

        files.MapGet("/totals", (string id, string kind, ProjectService projects, ProjectFiles stored, HttpContext context) =>
            Results.Ok(stored.Totals(Project(projects, context, id, ProjectRole.Viewer), Kind(kind))));

        // A record's files, and links without a File property (File-Storage-Plan S5 step 4): anyone on the project reads them; Editors and up link.
        files.MapGet("/linked", async (string id, string kind, string model, string record, ProjectService projects, EnvironmentCatalogs catalogs,
            HttpContext context, CancellationToken token) =>
            Results.Ok(await catalogs.RecordFilesAsync(Project(projects, context, id, ProjectRole.Viewer), Kind(kind), model, record, token)));

        files.MapPost("/{file}/links", async (string id, string kind, string file, FileLinkRequest request, ProjectService projects, EnvironmentCatalogs catalogs,
            HttpContext context, CancellationToken token) =>
            Results.Ok(await catalogs.LinkAsync(Project(projects, context, id, ProjectRole.Editor), context.CurrentUser(), Kind(kind), file, request.Model,
                request.Record, request.Property, token)));

        files.MapDelete("/{file}/links", async (string id, string kind, string file, string model, string record, string? property, ProjectService projects,
            EnvironmentCatalogs catalogs, HttpContext context, CancellationToken token) =>
            await catalogs.UnlinkAsync(Project(projects, context, id, ProjectRole.Editor), context.CurrentUser(), Kind(kind), file, model, record, property, token)
                ? Results.NoContent() : Results.NotFound());

        files.MapGet("/tags", (string id, string kind, ProjectService projects, ProjectFiles stored, HttpContext context) =>
            Results.Ok(stored.Tags(Project(projects, context, id, ProjectRole.Viewer), Kind(kind))));

        // A file by its name, for a page that shows it: the newest one by that name. Images and PDFs
        // are shown in place (an SVG sandboxed); anything else is downloaded.
        files.MapGet("/named/{name}", async (string id, string kind, string name, ProjectService projects, EnvironmentCatalogs catalogs, HttpContext context,
            CancellationToken token) =>
        {
            var opened = await catalogs.OpenNamedAsync(Project(projects, context, id, ProjectRole.Viewer), Kind(kind), name, token)
                ?? throw new GearsException(GearsError.NotFound, $"There's no file named {name} in {kind}'s File Storage.");
            var type = TypeOf(opened.Info);
            var shown = type.StartsWith("image/", StringComparison.Ordinal) || type == "application/pdf";
            PageEndpoints.SafeFile(context, type);
            return shown ? Results.Stream(opened.Content, type) : Results.Stream(opened.Content, type, opened.Info.FileName);
        });

        files.MapGet("/{file}/content", async (string id, string kind, string file, ProjectService projects, EnvironmentCatalogs catalogs, HttpContext context,
            CancellationToken token) =>
        {
            var project = Project(projects, context, id, ProjectRole.Viewer);
            var range = RangeOf(context.Request.Headers.Range.ToString());
            var opened = await catalogs.OpenFileAsync(project, Kind(kind), file, range, token);
            context.Response.Headers.AcceptRanges = "bytes";
            if (opened.Range is not { } served)
                return Results.Stream(opened.Content, TypeOf(opened.Info), opened.Info.FileName);
            var end = served.Offset + served.Length!.Value - 1;
            context.Response.StatusCode = StatusCodes.Status206PartialContent;
            context.Response.Headers.ContentRange = $"bytes {served.Offset}-{end}/{opened.Info.Size}";
            context.Response.ContentLength = served.Length;
            context.Response.ContentType = TypeOf(opened.Info);
            await using (opened.Content)
                await opened.Content.CopyToAsync(context.Response.Body, token);
            return Results.Empty;
        });

        files.MapPost("", async (string id, string kind, string? fileName, string? tags, string? storage, ProjectService projects, EnvironmentCatalogs catalogs,
            Ternary.Gears.Automation.FileEventOutbox outbox, HttpContext context, CancellationToken token) =>
        {
            var project = Project(projects, context, id, ProjectRole.Editor);
            var slug = Kind(kind);
            if (context.Features.Get<IHttpMaxRequestBodySizeFeature>() is { IsReadOnly: false } limit)
                limit.MaxRequestBodySize = await catalogs.RequestLimitAsync(project, slug, storage, token);
            var uploaded = await catalogs.UploadAsync(project, context.CurrentUser(), slug, storage, fileName ?? "", context.Request.Body,
                context.Request.ContentLength, Tags(tags), token);
            outbox.Nudge();
            return Results.Ok(uploaded);
        });

        files.MapPost("/uploads", async (string id, string kind, UploadStartRequest request, ProjectService projects, EnvironmentCatalogs catalogs,
            HttpContext context, CancellationToken token) =>
            Results.Ok(await catalogs.StartUploadAsync(Project(projects, context, id, ProjectRole.Editor), context.CurrentUser(), Kind(kind), request.Storage,
                request.FileName, request.Length, request.Sha256, request.Tags, token)));

        files.MapPut("/uploads/{session}", async (string id, string kind, string session, long offset, ProjectService projects, EnvironmentCatalogs catalogs,
            HttpContext context, CancellationToken token) =>
        {
            var project = Project(projects, context, id, ProjectRole.Editor);
            // A part is as large as the sender makes it; the session checks it fits.
            if (context.Features.Get<IHttpMaxRequestBodySizeFeature>() is { IsReadOnly: false } limit)
                limit.MaxRequestBodySize = MaxPartBytes;
            return Results.Ok(await catalogs.SendPartAsync(project, Kind(kind), session, offset, context.Request.Body, token));
        });

        files.MapGet("/uploads/{session}", async (string id, string kind, string session, ProjectService projects, EnvironmentCatalogs catalogs,
            HttpContext context, CancellationToken token) =>
            Results.Ok(await catalogs.GetUploadAsync(Project(projects, context, id, ProjectRole.Editor), Kind(kind), session, token)));

        files.MapPost("/uploads/{session}/finish", async (string id, string kind, string session, ProjectService projects, EnvironmentCatalogs catalogs,
            Ternary.Gears.Automation.FileEventOutbox outbox, HttpContext context, CancellationToken token) =>
        {
            var project = Project(projects, context, id, ProjectRole.Editor);
            var uploaded = await catalogs.FinishUploadAsync(project, Kind(kind), session, token);
            outbox.Nudge();
            return Results.Ok(uploaded);
        });

        files.MapDelete("/uploads/{session}", async (string id, string kind, string session, ProjectService projects, EnvironmentCatalogs catalogs,
            HttpContext context, CancellationToken token) =>
        {
            await catalogs.CancelUploadAsync(Project(projects, context, id, ProjectRole.Editor), Kind(kind), session, token);
            return Results.NoContent();
        });

        files.MapDelete("/{file}", async (string id, string kind, string file, ProjectService projects, EnvironmentCatalogs catalogs, HttpContext context,
            CancellationToken token) =>
            Results.Ok(await catalogs.DeleteAsync(Project(projects, context, id, ProjectRole.Editor), context.CurrentUser(), Kind(kind), file, token)));

        files.MapPost("/{file}/restore", async (string id, string kind, string file, ProjectService projects, EnvironmentCatalogs catalogs, HttpContext context,
            CancellationToken token) =>
            Results.Ok(await catalogs.RestoreAsync(Project(projects, context, id, ProjectRole.Editor), context.CurrentUser(), Kind(kind), file, token)));

        // Its file type and fields (File-Storage-Plan S5): anyone on the project reads them; Editors and up classify (decision 10).
        files.MapGet("/{file}/type", async (string id, string kind, string file, ProjectService projects, FileTypes types, HttpContext context,
            CancellationToken token) =>
            Results.Ok(await types.GetAsync(Project(projects, context, id, ProjectRole.Viewer), Kind(kind), file, token)));

        files.MapPut("/{file}/type", async (string id, string kind, string file, FileTypeRequest request, ProjectService projects, FileTypes types,
            HttpContext context, CancellationToken token) =>
            Results.Ok(await types.SetAsync(Project(projects, context, id, ProjectRole.Editor), context.CurrentUser(), Kind(kind), file, request.Type,
                request.Values, token)));

        files.MapPut("/{file}/tags", async (string id, string kind, string file, FileTagsRequest request, ProjectService projects, EnvironmentCatalogs catalogs,
            HttpContext context, CancellationToken token) =>
            Results.Ok(await catalogs.SetTagsAsync(Project(projects, context, id, ProjectRole.Editor), context.CurrentUser(), Kind(kind), file, request.Tags ?? [], token)));

        files.MapPost("/{file}/purge", async (string id, string kind, string file, ProjectService projects, EnvironmentCatalogs catalogs, HttpContext context,
            CancellationToken token) =>
        {
            await catalogs.PurgeAsync(Project(projects, context, id, ProjectRole.Builder), context.CurrentUser(), Kind(kind), file, token);
            return Results.NoContent();
        });

        return api;
    }

    /// <summary>The largest part one request carries.</summary>
    public const long MaxPartBytes = 64L * 1024 * 1024;

    private static string TypeOf(StoredFileInfo info) => string.IsNullOrWhiteSpace(info.MimeType) ? "application/octet-stream" : info.MimeType;

    private static string[] Tags(string? tags) => (tags ?? "").Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);

    /// <summary>One range from a <c>Range</c> header (<c>bytes=0-99</c>, <c>bytes=100-</c>); null for none, several, or a suffix range.</summary>
    internal static ByteRange? RangeOf(string? header)
    {
        if (string.IsNullOrWhiteSpace(header) || RangeHeader().Match(header.Trim()) is not { Success: true } match)
            return null;
        var start = long.Parse(match.Groups[1].Value);
        if (match.Groups[2].Success && match.Groups[2].Length > 0)
        {
            var end = long.Parse(match.Groups[2].Value);
            return end < start ? null : new ByteRange(start, end - start + 1);
        }
        return new ByteRange(start);
    }

    [GeneratedRegex(@"^bytes=(\d+)-(\d*)$")]
    private static partial Regex RangeHeader();

    private static GearsProject Project(ProjectService projects, HttpContext context, string id, ProjectRole minimum)
        => projects.Get(context.CurrentUser(), Key.TryParse(id, out var key) ? key : throw new GearsException(GearsError.NotFound, "No such project."), minimum).Project;

    private static EnvironmentSlug Kind(string kind)
        => EnvironmentSlug.TryParse(kind, out var value)
            ? value
            : throw new GearsException(GearsError.NotFound, $"No environment {kind}.");
}
