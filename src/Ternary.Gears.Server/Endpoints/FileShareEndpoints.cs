using Ternary.Data;
using Ternary.Gears.Files;
using Ternary.Gears.Projects;
using Ternary.Gears.Records;
using Ternary.Gears.Server.Auth;

namespace Ternary.Gears.Server.Endpoints;

/// <summary>A file to share: public (no sign-in) or for people signed in, expiring after 1, 7 or 30 days, or never.</summary>
public sealed record FileShareRequest(bool Public, int? ExpiresInDays);

/// <summary>The project's sharing settings: whether public links are on.</summary>
public sealed record SharingSettingsDto(bool PublicLinks);

internal static class FileShareEndpoints
{
    /// <summary>
    /// Share links (File-Viewer-Plan step 3):
    /// <list type="bullet">
    /// <item><c>/api/projects/{id}/environments/{kind}/files/{file}/shares</c>: a file's links, and
    /// <c>POST</c> to share it (anyone who can see it); its token comes back only then.</item>
    /// <item><c>/api/projects/{id}/sharing</c>: whether public links are on (anyone on the project), and
    /// <c>PUT</c> to switch them (Builders and up; a commit to Development).</item>
    /// <item><c>/api/projects/{id}/shares</c>: the project's links (people see their own; Builders and
    /// Owners everyone's), and <c>DELETE /{share}</c> to revoke one (who made it, or a Builder).</item>
    /// <item><c>/api/shares/{token}</c> and <c>/{token}/content</c>: the file a link opens, and its
    /// content (a <c>Range</c> for part of it). A public link needs no sign-in; a signed-in one needs
    /// someone who can see the file. Every link that doesn't open says only that.</item>
    /// </list>
    /// </summary>
    public static RouteGroupBuilder MapFileShareEndpoints(this RouteGroupBuilder api)
    {
        var file = api.MapGroup("/projects/{id}/environments/{kind}/files/{file}/shares");
        file.MapGet("", (string id, string kind, string file, ProjectService projects, FileShareService shares, HttpContext context) =>
        {
            var (project, slug, _) = FileEndpoints.At(projects, context, id, kind, ProjectRole.Viewer);
            return Results.Ok(shares.List(project, context.CurrentUser(), slug, file));
        });
        file.MapPost("", async (string id, string kind, string file, FileShareRequest request, ProjectService projects, FileShareService shares, HttpContext context,
            CancellationToken token) =>
        {
            var (project, slug, caller) = FileEndpoints.At(projects, context, id, kind, ProjectRole.Viewer);
            return Results.Ok(await shares.CreateAsync(project, context.CurrentUser(), slug, caller, file, request.Public, request.ExpiresInDays, token));
        });

        api.MapGet("/projects/{id}/sharing", (string id, ProjectService projects, FileShareService shares, HttpContext context) =>
            Results.Ok(new SharingSettingsDto(shares.PublicLinksOn(Project(projects, context, id)))));
        api.MapPut("/projects/{id}/sharing", async (string id, SharingSettingsDto request, ProjectService projects, FileShareService shares, HttpContext context,
            CancellationToken token) =>
            Results.Ok(new SharingSettingsDto(await shares.SetPublicLinksAsync(Project(projects, context, id), context.CurrentUser(), request.PublicLinks, token))));

        var project = api.MapGroup("/projects/{id}/shares");
        project.MapGet("", (string id, ProjectService projects, FileShareService shares, HttpContext context) =>
            Results.Ok(shares.List(Project(projects, context, id), context.CurrentUser())));
        project.MapDelete("/{share}", (string id, string share, ProjectService projects, FileShareService shares, HttpContext context) =>
            Results.Ok(shares.Revoke(Project(projects, context, id), context.CurrentUser(), share)));

        // The link itself: no sign-in needed to ask, and nothing about the project in what comes back.
        var link = api.MapGroup("/shares/{token}").AllowAnonymous();
        link.MapGet("", async (string token, FileShareService shares, HttpContext context, CancellationToken cancel) =>
        {
            NoStore(context);
            return Results.Ok(await shares.DescribeAsync(token, Viewer(context), count: true, cancel));
        });
        link.MapGet("/content", async (string token, bool? download, FileShareService shares, HttpContext context, CancellationToken cancel) =>
        {
            NoStore(context);
            var range = FileEndpoints.RangeOf(context.Request.Headers.Range.ToString());
            var opened = await shares.OpenAsync(token, Viewer(context), range, cancel);
            var type = string.IsNullOrWhiteSpace(opened.Info.MimeType) ? "application/octet-stream" : opened.Info.MimeType;
            PageEndpoints.SafeFile(context, type);
            NoStore(context);
            context.Response.Headers.AcceptRanges = "bytes";
            if (opened.Range is not { } served)
                return download == true ? Results.Stream(opened.Content, type, opened.Info.FileName) : Results.Stream(opened.Content, type);
            context.Response.StatusCode = StatusCodes.Status206PartialContent;
            context.Response.Headers.ContentRange = $"bytes {served.Offset}-{served.Offset + served.Length!.Value - 1}/{opened.Info.Size}";
            context.Response.ContentLength = served.Length;
            context.Response.ContentType = type;
            await using (opened.Content)
                await opened.Content.CopyToAsync(context.Response.Body, cancel);
            return Results.Empty;
        });
        return api;
    }

    private static GearsProject Project(ProjectService projects, HttpContext context, string id)
        => projects.Get(context.CurrentUser(), Key.TryParse(id, out var key) ? key : throw new GearsException(GearsError.NotFound, "No such project.")).Project;

    /// <summary>Who's signed in, if anyone: a link's page is open to everyone.</summary>
    private static GearsUser? Viewer(HttpContext context)
    {
        try { return context.CurrentUser(); }
        catch (GearsException e) when (e.Error == GearsError.Unauthorized) { return null; }
    }

    /// <summary>A link's answers aren't kept by browsers or proxies, so a revoked link stops at once; and its address isn't passed on.</summary>
    private static void NoStore(HttpContext context)
    {
        context.Response.Headers.CacheControl = "no-store";
        context.Response.Headers["Referrer-Policy"] = "no-referrer";
    }
}
