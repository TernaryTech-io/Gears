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

/// <summary>
/// An upload in parts to start: the file's name and whole length, its storage (none for App
/// files), its SHA-256 when known, its tags, and its file type (classifying at upload, S6b step 5).
/// </summary>
public sealed record UploadStartRequest(string FileName, long Length, string? Storage, string? Sha256, IReadOnlyList<string>? Tags, string? FileType = null,
    string? Folder = null);

/// <summary>A folder to make in a drive (empty for App files), in a parent folder or at the top.</summary>
public sealed record ExplorerFolderRequest(string? Drive, string? Parent, string Name);

/// <summary>A file's or folder's new name.</summary>
public sealed record ExplorerRenameRequest(string Name);

/// <summary>Files and folders to move into a folder of their drive (null for its top).</summary>
public sealed record ExplorerMoveRequest(List<string> Items, string? Folder);

/// <summary>Files and folders to delete (hide).</summary>
public sealed record ExplorerDeleteRequest(List<string> Items);

/// <summary>A file to copy or move into a folder of a drive (File-Storage-Plan S8 step 4): Copy to… and Move to….</summary>
/// <param name="Item">The file.</param>
/// <param name="Drive">The drive it goes to: empty for App files, else a storage's name.</param>
/// <param name="Folder">The folder there; null for its top.</param>
public sealed record ExplorerSendRequest(string Item, string? Drive, string? Folder);

/// <summary>An Explorer action to run on the files or folders chosen (File-Storage-Plan S8 step 5).</summary>
/// <param name="Kind">pipeline or workflow.</param>
/// <param name="Name">The automation's name.</param>
/// <param name="Items">The files' and folders' ids.</param>
public sealed record ExplorerActionRequest(string Kind, string Name, List<string> Items);

/// <summary>An upload in parts to finish: the fields of the file type it was started with.</summary>
public sealed record UploadFinishRequest(System.Text.Json.Nodes.JsonObject? Values);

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

        // Each route works for its caller: their role, and their groups in the environment, for the File Category grants (S6b step 4).
        files.MapGet("", async (string id, string kind, bool? deleted, ProjectService projects, ProjectFiles stored, EnvironmentCatalogs catalogs, HttpContext context,
            CancellationToken token) =>
        {
            var (project, slug, caller) = At(projects, context, id, kind, ProjectRole.Viewer, app: true);
            return Results.Ok(stored.List(project, slug, deleted ?? false, await catalogs.VisibleAsync(project, slug, caller, token)));
        });

        files.MapGet("/totals", async (string id, string kind, ProjectService projects, ProjectFiles stored, EnvironmentCatalogs catalogs, HttpContext context,
            CancellationToken token) =>
        {
            var (project, slug, caller) = At(projects, context, id, kind, ProjectRole.Viewer, app: true);
            return Results.Ok(stored.Totals(project, slug, await catalogs.VisibleAsync(project, slug, caller, token)));
        });

        // A record's files, and links without a File property (File-Storage-Plan S5 step 4): anyone on the project reads them; Editors and up link.
        files.MapGet("/linked", async (string id, string kind, string model, string record, ProjectService projects, EnvironmentCatalogs catalogs,
            HttpContext context, CancellationToken token) =>
        {
            var (project, slug, caller) = At(projects, context, id, kind, ProjectRole.Viewer, app: true);
            return Results.Ok(await catalogs.RecordFilesAsync(project, slug, caller, model, record, token));
        });

        files.MapPost("/{file}/links", async (string id, string kind, string file, FileLinkRequest request, ProjectService projects, EnvironmentCatalogs catalogs,
            HttpContext context, CancellationToken token) =>
        {
            var (project, slug, caller) = At(projects, context, id, kind, ProjectRole.Editor, app: true);
            return Results.Ok(await catalogs.LinkAsync(project, context.CurrentUser(), slug, caller, file, request.Model, request.Record, request.Property, token));
        });

        files.MapDelete("/{file}/links", async (string id, string kind, string file, string model, string record, string? property, ProjectService projects,
            EnvironmentCatalogs catalogs, HttpContext context, CancellationToken token) =>
        {
            var (project, slug, caller) = At(projects, context, id, kind, ProjectRole.Editor, app: true);
            return await catalogs.UnlinkAsync(project, context.CurrentUser(), slug, caller, file, model, record, property, token) ? Results.NoContent() : Results.NotFound();
        });

        files.MapGet("/tags", async (string id, string kind, ProjectService projects, ProjectFiles stored, EnvironmentCatalogs catalogs, HttpContext context,
            CancellationToken token) =>
        {
            var (project, slug, caller) = At(projects, context, id, kind, ProjectRole.Viewer, app: true);
            return Results.Ok(stored.Tags(project, slug, await catalogs.VisibleAsync(project, slug, caller, token)));
        });

        // A file by its name, for a page that shows it: the newest one by that name. Images and PDFs
        // are shown in place (an SVG sandboxed); anything else is downloaded.
        files.MapGet("/named/{name}", async (string id, string kind, string name, ProjectService projects, EnvironmentCatalogs catalogs, HttpContext context,
            CancellationToken token) =>
        {
            var (project, slug, caller) = At(projects, context, id, kind, ProjectRole.Viewer, app: true);
            var opened = await catalogs.OpenNamedAsync(project, slug, caller, name, token)
                ?? throw new GearsException(GearsError.NotFound, $"There's no file named {name} in {kind}'s File Storage.");
            var type = TypeOf(opened.Info);
            var shown = type.StartsWith("image/", StringComparison.Ordinal) || type == "application/pdf";
            PageEndpoints.SafeFile(context, type);
            return shown ? Results.Stream(opened.Content, type) : Results.Stream(opened.Content, type, opened.Info.FileName);
        });

        files.MapGet("/{file}/content", async (string id, string kind, string file, ProjectService projects, EnvironmentCatalogs catalogs, HttpContext context,
            CancellationToken token) =>
        {
            var (project, slug, caller) = At(projects, context, id, kind, ProjectRole.Viewer, app: true);
            var range = RangeOf(context.Request.Headers.Range.ToString());
            var opened = await catalogs.OpenFileAsync(project, slug, caller, file, range, token);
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

        // ?fileType= and ?values= (its fields, as JSON) classify it at upload (S6b step 5): checked first, then the file goes in with the type.
        // ?page= (or ?module=) and ?component= name a form people who only view may submit (AU11):
        // they upload into its file inputs, tagged and stored as each input is, into no folder.
        files.MapPost("", async (string id, string kind, string? fileName, string? tags, string? storage, string? fileType, string? values, string? folder,
            string? page, string? module, string? component, ProjectService projects,
            EnvironmentCatalogs catalogs, FileTypes types, Ternary.Gears.Automation.FileEventOutbox outbox, HttpContext context, CancellationToken token) =>
        {
            var (project, slug, caller) = component is null ? At(projects, context, id, kind, ProjectRole.Editor, app: true)
                : await SubmittingAsync(projects, context, id, kind, new Submissions.Where(page, module, component), tags, storage, folder, token);
            var fields = Values(values);
            var type = await types.CheckAsync(project, slug, fileType, fields, token);
            if (context.Features.Get<IHttpMaxRequestBodySizeFeature>() is { IsReadOnly: false } limit)
                limit.MaxRequestBodySize = await catalogs.RequestLimitAsync(project, slug, storage, token);
            var uploaded = await catalogs.UploadAsync(project, context.CurrentUser(), slug, caller, storage, fileName ?? "", context.Request.Body,
                context.Request.ContentLength, Tags(tags), token, type, folder);
            if (type is not null)
                await types.FillAsync(project, context.CurrentUser(), slug, uploaded.Id, type, fields, token);
            outbox.Nudge();
            return Results.Ok(uploaded);
        });

        files.MapPost("/uploads", async (string id, string kind, UploadStartRequest request, ProjectService projects, EnvironmentCatalogs catalogs, FileTypes types,
            HttpContext context, CancellationToken token) =>
        {
            var (project, slug, caller) = At(projects, context, id, kind, ProjectRole.Editor, app: true);
            var type = await types.CheckAsync(project, slug, request.FileType, null, token);
            return Results.Ok(await catalogs.StartUploadAsync(project, context.CurrentUser(), slug, caller, request.Storage, request.FileName, request.Length, request.Sha256,
                request.Tags, token, type, request.Folder));
        });

        files.MapPut("/uploads/{session}", async (string id, string kind, string session, long offset, ProjectService projects, EnvironmentCatalogs catalogs,
            HttpContext context, CancellationToken token) =>
        {
            var (project, slug, caller) = At(projects, context, id, kind, ProjectRole.Editor, app: true);
            // A part is as large as the sender makes it; the session checks it fits.
            if (context.Features.Get<IHttpMaxRequestBodySizeFeature>() is { IsReadOnly: false } limit)
                limit.MaxRequestBodySize = MaxPartBytes;
            return Results.Ok(await catalogs.SendPartAsync(project, slug, caller, session, offset, context.Request.Body, token));
        });

        files.MapGet("/uploads/{session}", async (string id, string kind, string session, ProjectService projects, EnvironmentCatalogs catalogs,
            HttpContext context, CancellationToken token) =>
        {
            var (project, slug, caller) = At(projects, context, id, kind, ProjectRole.Editor, app: true);
            return Results.Ok(await catalogs.GetUploadAsync(project, slug, caller, session, token));
        });

        // A typed upload's fields come with its finish (checked before the file is recorded).
        files.MapPost("/uploads/{session}/finish", async (string id, string kind, string session, ProjectService projects,
            EnvironmentCatalogs catalogs, FileTypes types, Ternary.Gears.Automation.FileEventOutbox outbox, HttpContext context, CancellationToken token) =>
        {
            var (project, slug, caller) = At(projects, context, id, kind, ProjectRole.Editor, app: true);
            // The body is optional (an untyped upload sends none), so it's read here rather than bound.
            var request = context.Request.ContentLength is > 0 || context.Request.Headers.TransferEncoding.Count > 0
                ? await context.Request.ReadFromJsonAsync<UploadFinishRequest>(token) : null;
            var started = await catalogs.GetUploadAsync(project, slug, caller, session, token);
            var type = await types.CheckAsync(project, slug, started.FileType, request?.Values, token);
            var uploaded = await catalogs.FinishUploadAsync(project, slug, caller, session, token);
            if (type is not null)
                await types.FillAsync(project, context.CurrentUser(), slug, uploaded.Id, type, request?.Values, token);
            outbox.Nudge();
            return Results.Ok(uploaded);
        });

        files.MapDelete("/uploads/{session}", async (string id, string kind, string session, ProjectService projects, EnvironmentCatalogs catalogs,
            HttpContext context, CancellationToken token) =>
        {
            var (project, slug, caller) = At(projects, context, id, kind, ProjectRole.Editor, app: true);
            await catalogs.CancelUploadAsync(project, slug, caller, session, token);
            return Results.NoContent();
        });

        files.MapDelete("/{file}", async (string id, string kind, string file, ProjectService projects, EnvironmentCatalogs catalogs, HttpContext context,
            CancellationToken token) =>
        {
            var (project, slug, caller) = At(projects, context, id, kind, ProjectRole.Editor, app: true);
            return Results.Ok(await catalogs.DeleteAsync(project, context.CurrentUser(), slug, caller, file, token));
        });

        files.MapPost("/{file}/restore", async (string id, string kind, string file, ProjectService projects, EnvironmentCatalogs catalogs, HttpContext context,
            CancellationToken token) =>
        {
            var (project, slug, caller) = At(projects, context, id, kind, ProjectRole.Editor, app: true);
            return Results.Ok(await catalogs.RestoreAsync(project, context.CurrentUser(), slug, caller, file, token));
        });

        // The file types the caller may give the files they add (S6b step 5), with their fields.
        files.MapGet("/types", async (string id, string kind, ProjectService projects, FileTypes types, HttpContext context, CancellationToken token) =>
        {
            var (project, slug, caller) = At(projects, context, id, kind, ProjectRole.Viewer, app: true);
            return Results.Ok(await types.AddableAsync(project, slug, caller, token));
        });

        // Its file type and fields (File-Storage-Plan S5): anyone on the project reads them; Editors and up classify (decision 10).
        files.MapGet("/{file}/type", async (string id, string kind, string file, ProjectService projects, FileTypes types, HttpContext context,
            CancellationToken token) =>
        {
            var (project, slug, caller) = At(projects, context, id, kind, ProjectRole.Viewer, app: true);
            return Results.Ok(await types.GetAsync(project, slug, file, token, caller));
        });

        files.MapPut("/{file}/type", async (string id, string kind, string file, FileTypeRequest request, ProjectService projects, FileTypes types,
            HttpContext context, CancellationToken token) =>
        {
            var (project, slug, caller) = At(projects, context, id, kind, ProjectRole.Editor, app: true);
            return Results.Ok(await types.SetAsync(project, context.CurrentUser(), slug, file, request.Type, request.Values, token, caller));
        });

        files.MapPut("/{file}/tags", async (string id, string kind, string file, FileTagsRequest request, ProjectService projects, EnvironmentCatalogs catalogs,
            HttpContext context, CancellationToken token) =>
        {
            var (project, slug, caller) = At(projects, context, id, kind, ProjectRole.Editor, app: true);
            return Results.Ok(await catalogs.SetTagsAsync(project, context.CurrentUser(), slug, caller, file, request.Tags ?? [], token));
        });

        files.MapPost("/{file}/purge", async (string id, string kind, string file, ProjectService projects, EnvironmentCatalogs catalogs, HttpContext context,
            CancellationToken token) =>
        {
            var (project, slug, caller) = At(projects, context, id, kind, ProjectRole.Builder, app: true);
            await catalogs.PurgeAsync(project, context.CurrentUser(), slug, caller, file, token);
            return Results.NoContent();
        });

        // The File Explorer (File-Storage-Plan S7 step 3): drives, folders, renames, moves, details and history, through the caller's rules.
        var explorer = api.MapGroup("/projects/{id}/environments/{kind}/explorer");
        explorer.MapGet("/drives", async (string id, string kind, ProjectService projects, FileExplorer files, HttpContext context, CancellationToken token) =>
        {
            var (project, slug, caller) = At(projects, context, id, kind, ProjectRole.Viewer, app: true);
            return Results.Ok(await files.DrivesAsync(project, slug, caller, token));
        });
        explorer.MapGet("/list", async (string id, string kind, string? drive, string? folder, string? cursor, int? pageSize, ProjectService projects, FileExplorer files,
            HttpContext context, CancellationToken token) =>
        {
            var (project, slug, caller) = At(projects, context, id, kind, ProjectRole.Viewer, app: true);
            return Results.Ok(await files.ListAsync(project, slug, caller, drive, folder, cursor, pageSize ?? 100, token));
        });
        explorer.MapPost("/folders", async (string id, string kind, ExplorerFolderRequest request, ProjectService projects, FileExplorer files, HttpContext context,
            CancellationToken token) =>
        {
            var (project, slug, caller) = At(projects, context, id, kind, ProjectRole.Editor, app: true);
            return Results.Ok(await files.CreateFolderAsync(project, context.CurrentUser(), slug, caller, request.Drive, request.Parent, request.Name, token));
        });
        explorer.MapPut("/items/{item}/name", async (string id, string kind, string item, ExplorerRenameRequest request, ProjectService projects, FileExplorer files,
            HttpContext context, CancellationToken token) =>
        {
            var (project, slug, caller) = At(projects, context, id, kind, ProjectRole.Editor, app: true);
            return Results.Ok(await files.RenameAsync(project, context.CurrentUser(), slug, caller, item, request.Name, token));
        });
        explorer.MapPost("/move", async (string id, string kind, ExplorerMoveRequest request, ProjectService projects, FileExplorer files, HttpContext context,
            CancellationToken token) =>
        {
            var (project, slug, caller) = At(projects, context, id, kind, ProjectRole.Editor, app: true);
            await files.MoveAsync(project, context.CurrentUser(), slug, caller, request.Items ?? [], request.Folder, token);
            return Results.NoContent();
        });
        explorer.MapPost("/copy", async (string id, string kind, ExplorerSendRequest request, ProjectService projects, FileExplorer files, HttpContext context,
            CancellationToken token) =>
        {
            var (project, slug, caller) = At(projects, context, id, kind, ProjectRole.Editor, app: true);
            return Results.Ok(await files.CopyAsync(project, context.CurrentUser(), slug, caller, request.Item, request.Drive, request.Folder, token));
        });
        explorer.MapPost("/transfer", async (string id, string kind, ExplorerSendRequest request, ProjectService projects, FileExplorer files, HttpContext context,
            CancellationToken token) =>
        {
            var (project, slug, caller) = At(projects, context, id, kind, ProjectRole.Editor, app: true);
            return Results.Ok(await files.TransferAsync(project, context.CurrentUser(), slug, caller, request.Item, request.Drive, request.Folder, token));
        });
        // Run workflow…: the automations with an Explorer action trigger the caller may run, and running one on the items chosen.
        explorer.MapGet("/actions", async (string id, string kind, ProjectService projects, Automation.AutomationTriggers triggers, HttpContext context,
            CancellationToken token) =>
        {
            var (project, slug, caller) = At(projects, context, id, kind, ProjectRole.Viewer, app: true);
            return Results.Ok(await triggers.ExplorerActionsAsync(project, slug, caller.Role, token));
        });
        explorer.MapPost("/actions/run", async (string id, string kind, ExplorerActionRequest request, ProjectService projects, FileExplorer files,
            Automation.AutomationTriggers triggers, HttpContext context, CancellationToken token) =>
        {
            var (project, slug, caller) = At(projects, context, id, kind, ProjectRole.Viewer, app: true);
            var items = await files.DescribeAsync(project, slug, caller, request.Items ?? [], token);
            return Results.Ok(await triggers.RunExplorerActionAsync(project, slug, caller.Role, context.CurrentUser(), request.Kind, request.Name, items, token));
        });
        explorer.MapPost("/delete", async (string id, string kind, ExplorerDeleteRequest request, ProjectService projects, FileExplorer files, HttpContext context,
            CancellationToken token) =>
        {
            var (project, slug, caller) = At(projects, context, id, kind, ProjectRole.Editor, app: true);
            await files.DeleteAsync(project, context.CurrentUser(), slug, caller, request.Items ?? [], token);
            return Results.NoContent();
        });
        explorer.MapGet("/items/{item}", async (string id, string kind, string item, ProjectService projects, FileExplorer files, HttpContext context,
            CancellationToken token) =>
        {
            var (project, slug, caller) = At(projects, context, id, kind, ProjectRole.Viewer, app: true);
            return Results.Ok(await files.DetailsAsync(project, slug, caller, item, token));
        });
        explorer.MapGet("/items/{item}/history", async (string id, string kind, string item, ProjectService projects, FileExplorer files, HttpContext context,
            CancellationToken token) =>
        {
            var (project, slug, caller) = At(projects, context, id, kind, ProjectRole.Viewer, app: true);
            return Results.Ok(await files.HistoryAsync(project, slug, caller, item, token));
        });

        return api;
    }

    /// <summary>The largest part one request carries.</summary>
    public const long MaxPartBytes = 64L * 1024 * 1024;

    private static string TypeOf(StoredFileInfo info) => string.IsNullOrWhiteSpace(info.MimeType) ? "application/octet-stream" : info.MimeType;

    /// <summary>A typed upload's fields, as <c>?values=</c> carries them (JSON); none when empty.</summary>
    private static System.Text.Json.Nodes.JsonObject? Values(string? values)
    {
        if (string.IsNullOrWhiteSpace(values))
            return null;
        try
        {
            return System.Text.Json.Nodes.JsonNode.Parse(values) as System.Text.Json.Nodes.JsonObject
                ?? throw new GearsException(GearsError.Validation, "values must be a JSON object of the file type's fields.");
        }
        catch (System.Text.Json.JsonException)
        {
            throw new GearsException(GearsError.Validation, "values must be a JSON object of the file type's fields.");
        }
    }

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

    /// <summary>The project, the environment, and the caller as the File Category grants see them: their role, and their groups there.</summary>
    /// <summary>
    /// An upload into a form's file input by someone who may submit the form (AU11): Editors and up
    /// as ever; anyone else only into a form that lets them, with the input's tag and storage.
    /// </summary>
    private static async Task<(GearsProject Project, EnvironmentSlug Slug, FileCaller Caller)> SubmittingAsync(ProjectService projects, HttpContext context, string id,
        string kind, Submissions.Where where, string? tags, string? storage, string? folder, CancellationToken token)
    {
        var slug = Kind(kind);
        var access = projects.App(context, id, slug, signedIn: true);
        var at = At(access, slug, context);
        if (access.Role >= ProjectRole.Editor)
            return at;
        if ((where.Page is null) == (where.Module is null))
            throw new GearsException(GearsError.Validation, "Name the form's page or module.");
        var (form, _) = await Submissions.FormAsync(access, slug, where, context, token);
        var tag = Tags(tags) is [var one] ? one : null;
        if (!string.IsNullOrEmpty(folder) || !Pages.SubmitRules.FileInputs(form).Any(i => i.Tag == tag && string.Equals(i.Storage, string.IsNullOrEmpty(storage) ? null : storage, StringComparison.Ordinal)))
            throw new GearsException(GearsError.Forbidden, $"{form.Name} has no such file input.");
        return (at.Project, at.Slug, at.Caller with { Submitting = true });
    }

    /// <param name="app">
    /// Whether people given the environment's app reach it too (AU11), as Viewers: the app's Files
    /// page and the files its pages show. Otherwise project members only.
    /// </param>
    internal static (GearsProject Project, EnvironmentSlug Slug, FileCaller Caller) At(ProjectService projects, HttpContext context, string id, string kind, ProjectRole minimum,
        bool app = false)
    {
        var user = context.CurrentUser();
        var slug = Kind(kind);
        var access = app ? projects.App(context, id, slug, minimum)
            : projects.Get(user, Key.TryParse(id, out var key) ? key : throw new GearsException(GearsError.NotFound, "No such project."), minimum);
        return At(access, slug, context);
    }

    /// <summary>The project, environment and file caller, for <paramref name="access"/>.</summary>
    private static (GearsProject Project, EnvironmentSlug Slug, FileCaller Caller) At(ProjectAccess access, EnvironmentSlug slug, HttpContext context)
    {
        var user = context.CurrentUser();
        var groups = context.RequestServices.GetRequiredService<GroupService>().GroupsOf(access.Project.Id, slug, user.Id);
        return (access.Project, slug, new FileCaller(access.Role, groups));
    }


    private static EnvironmentSlug Kind(string kind)
        => EnvironmentSlug.TryParse(kind, out var value)
            ? value
            : throw new GearsException(GearsError.NotFound, $"No environment {kind}.");
}
