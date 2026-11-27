using System.Text;
using System.Text.Json;
using Ternary.Data;
using Ternary.Gears.Modeling;
using Ternary.Gears.Projects;
using Ternary.Gears.Records;
using Ternary.Gears.Server.Auth;
using Ternary.Gears.Sharing;

namespace Ternary.Gears.Server.Endpoints;

/// <summary>Items of a project, chosen to export: what they use, or a piece of them.</summary>
public sealed record ExportItemsRequest(List<ItemRef>? Items, string? Name);

/// <summary>An export to plan importing, for a new project on <c>Provider</c>.</summary>
public sealed record ImportPlanRequest(JsonElement Export, string? Provider);

/// <summary>An export to import into a project, with the answer for each clash, building Development or only saving.</summary>
public sealed record ImportRequest(JsonElement Export, List<ImportAnswer>? Answers, bool? Build, bool? Confirmed);

/// <summary>The install's package feeds, in order, to keep in place of those there were.</summary>
public sealed record SaveFeedsRequest(List<PackageFeedInput>? Feeds);

/// <summary>A node package to add from a feed: its id, a version (none: the newest stable) and a feed (none: the first that has it).</summary>
public sealed record AddNodePackageRequest(string? Id, string? Version, string? Feed);

/// <summary>An export to make a new project from: its name, provider and Development's connection.</summary>
public sealed record ImportProjectRequest(JsonElement Export, string? Name, DataSourceProvider? Provider, string? ConnectionString, bool? Build);

internal static class SharingEndpoints
{
    /// <summary>
    /// Export and import (Project-Export-Plan step 3).
    /// <list type="bullet">
    /// <item><c>GET /api/projects/{id}/export</c>: the whole project, a download (Administrators).</item>
    /// <item><c>POST /api/projects/{id}/export/dependencies</c>: what chosen items use; <c>POST …/export/piece</c>: a piece, a download (Builders).</item>
    /// <item><c>POST /api/projects/{id}/import/plan</c>: what importing an export would do; <c>POST …/import</c>: import it, as one commit (Builders).</item>
    /// <item><c>POST /api/imports/plan</c> and <c>POST /api/imports</c>: the same for a new project (Administrators).</item>
    /// <item><c>GET /api/package-feeds</c>: the install's NuGet feeds (anyone signed in; never a password); <c>PUT</c> keeps them (Administrators).</item>
    /// <item><c>POST /api/projects/{id}/node-packages</c>: adds a node package from a feed, as one commit (Builders).</item>
    /// </list>
    /// </summary>
    public static RouteGroupBuilder MapSharingEndpoints(this RouteGroupBuilder api)
    {
        var project = api.MapGroup("/projects/{id}").RequireAuthorization();

        project.MapGet("/export", async (string id, ProjectService projects, ProjectExport exports, HttpContext context, CancellationToken token) =>
        {
            context.RequireAdmin();
            var access = Access(projects, context, id, ProjectRole.Viewer);
            return Download(await exports.ExportAsync(access.Project, token));
        });

        project.MapPost("/export/dependencies", async (string id, ExportItemsRequest request, ProjectService projects, ProjectExport exports, HttpContext context,
            CancellationToken token) =>
            Results.Ok(await exports.DependenciesAsync(Access(projects, context, id, ProjectRole.Builder).Project, request.Items ?? [], token)));

        project.MapPost("/export/piece", async (string id, ExportItemsRequest request, ProjectService projects, ProjectExport exports, HttpContext context,
            CancellationToken token) =>
            Download(await exports.ExportPieceAsync(Access(projects, context, id, ProjectRole.Builder).Project, request.Items ?? [], request.Name, token)));

        project.MapPost("/import/plan", async (string id, ImportPlanRequest request, ProjectService projects, ProjectImport imports, HttpContext context,
            CancellationToken token) =>
            Results.Ok(await imports.PlanAsync(Read(request.Export), Access(projects, context, id, ProjectRole.Builder).Project, token: token)));

        project.MapPost("/import", async (string id, ImportRequest request, ProjectService projects, ProjectImport imports, HttpContext context, CancellationToken token) =>
        {
            var access = Access(projects, context, id, ProjectRole.Builder);
            var result = await imports.ApplyAsync(access.Project, context.CurrentUser(), Read(request.Export), request.Answers ?? [], request.Build ?? false,
                request.Confirmed ?? false, token);
            return Outcome(result);
        });

        var imports = api.MapGroup("/imports").RequireAuthorization();

        imports.MapPost("/plan", async (ImportPlanRequest request, ProjectImport service, HttpContext context, CancellationToken token) =>
        {
            context.RequireAdmin();
            return Results.Ok(await service.PlanAsync(Read(request.Export), null, request.Provider, token));
        });

        imports.MapPost("", async (ImportProjectRequest request, ProjectImport service, HttpContext context, CancellationToken token) =>
        {
            context.RequireAdmin();
            var export = Read(request.Export);
            var provider = request.Provider ?? (Enum.TryParse<DataSourceProvider>(export.Provider, out var designed) ? designed : DataSourceProvider.PgSql);
            return Outcome(await service.CreateAsync(context.CurrentUser(), export, request.Name, provider, request.ConnectionString, request.Build ?? false, token));
        });
        var feeds = api.MapGroup("/package-feeds").RequireAuthorization();
        feeds.MapGet("", (PackageFeeds service) => Results.Ok(service.List()));
        feeds.MapPut("", (SaveFeedsRequest request, PackageFeeds service, HttpContext context) =>
        {
            context.RequireAdmin();
            return Results.Ok(service.Save(request.Feeds ?? []));
        });

        project.MapPost("/node-packages", async (string id, AddNodePackageRequest request, ProjectService projects, NodePackageSources packages, HttpContext context,
            CancellationToken token) =>
            Results.Ok(await packages.AddAsync(Access(projects, context, id, ProjectRole.Builder).Project, context.CurrentUser(), request.Id ?? "", request.Version, request.Feed, token)));
        return api;
    }

    private static GearsExport Read(JsonElement export)
        => export.ValueKind == JsonValueKind.Object ? ProjectImport.Read(export.GetRawText())
            : throw new GearsException(GearsError.Validation, "Send the export as a JSON object.");

    /// <summary>An export as a download: <c>{name}.gears.json</c>.</summary>
    private static IResult Download(GearsExport export)
    {
        var name = string.Concat(export.Name.Select(c => char.IsLetterOrDigit(c) || c is '-' or '_' or ' ' ? c : '-')).Trim();
        return Results.File(Encoding.UTF8.GetBytes(export.ToJson()), "application/json", $"{(name.Length == 0 ? "export" : name)}.gears.json");
    }

    /// <summary>The import's outcome, as a model save's: its problems, the changes to confirm, or the run that commits it.</summary>
    private static IResult Outcome(ImportResult result)
    {
        var (save, project) = (result.Save, result.Project);
        var id = project.Id.ToString();
        if (save.Issues.Count > 0)
            return Results.Json(new { error = "invalid_model", title = "The imported model has problems.", project = id, save.Issues, save.Changes },
                statusCode: StatusCodes.Status400BadRequest);
        if (save.NeedsConfirmation && save.Run is null)
            return Results.Json(new { error = "confirmation_required", title = "Some changes affect existing data. Confirm to import them.", project = id, save.Changes },
                statusCode: StatusCodes.Status409Conflict);
        return save.Run is null
            ? Results.Ok(new { project = id, run = (BuildRunDto?)null, save.Changes })
            : Results.Accepted($"/api/projects/{id}/builds/{save.Run.Id}", new { project = id, run = BuildRunDto.From(save.Run, false), save.Changes });
    }

    private static ProjectAccess Access(ProjectService projects, HttpContext context, string id, ProjectRole minimum)
        => projects.Get(context.CurrentUser(), Key.TryParse(id, out var key) ? key : throw new GearsException(GearsError.NotFound, "No such project."), minimum);
}
