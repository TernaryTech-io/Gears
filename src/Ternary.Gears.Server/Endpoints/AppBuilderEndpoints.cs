using Ternary.Data;
using Ternary.Gears.Projects;
using Ternary.Gears.Records;
using Ternary.Gears.Server.Auth;
using Ternary.Gears.Views;
using Ternary.Gears.Workspaces;

namespace Ternary.Gears.Server.Endpoints;

/// <summary>The App Builder's settings, as the Studio and the app runtime get them.</summary>
/// <param name="Logo">Whether there's a logo (fetched from <c>…/app-builder/logo</c>).</param>
/// <param name="FrameDomains">The sites iframes may show; <see langword="null"/> for any.</param>
/// <param name="MakeForms">Whether Gears makes a form and details module for each model.</param>
/// <param name="Scripts">Whether pages' Run script handlers run; <paramref name="ScriptSeconds"/> how long one may.</param>
public sealed record AppBuilderDto(string? Commit, bool HasApplication, AppTheme Theme, AppNavigation Navigation, bool Logo, IReadOnlyList<string>? FrameDomains,
    bool MakeForms, bool Scripts, int ScriptSeconds)
{
    public static AppBuilderDto From(AppBuilderState state)
        => new(state.Commit, state.Application.HasApplication, state.Theme, state.Navigation, state.Logo is not null, state.Application.FrameDomains,
            Pages.ModelForms.Enabled(state.Application), state.Application.Scripts != false,
            state.Application.ScriptSeconds ?? AppBuilderRules.DefaultScriptSeconds);
}

/// <summary>Turns pages' scripts on or off, and sets their time limit in seconds.</summary>
public sealed record ScriptsRequest(bool On, int Seconds);

/// <summary>Turns "Make forms for models" on or off.</summary>
public sealed record MakeFormsRequest(bool On);

/// <summary>Limits the sites iframes may show (<see langword="null"/>: any).</summary>
public sealed record FrameDomainsRequest(List<string>? Domains);

/// <summary>Turns the Application on or off.</summary>
public sealed record ApplicationRequest(bool HasApplication);

internal static class AppBuilderEndpoints
{
    /// <summary>
    /// <c>/api/projects/{id}/app-builder</c>: whether the project has an Application (set by
    /// Owners), its theme, logo and menu (set by Builders), for anyone on the project to read.
    /// </summary>
    public static RouteGroupBuilder MapAppBuilderEndpoints(this RouteGroupBuilder api)
    {
        var builder = api.MapGroup("/projects/{id}/app-builder").RequireAuthorization();

        builder.MapGet("", async (string id, ProjectService projects, AppBuilderService app, HttpContext context, CancellationToken token) =>
            Results.Ok(AppBuilderDto.From(await app.GetAsync(Access(projects, context, id, ProjectRole.Viewer).Project, token))));

        builder.MapPut("/application", async (string id, ApplicationRequest request, ProjectService projects, AppBuilderService app, HttpContext context, CancellationToken token) =>
            Results.Ok(AppBuilderDto.From(await app.SetApplicationAsync(Access(projects, context, id, ProjectRole.Owner).Project, context.CurrentUser(), request.HasApplication, token))));

        builder.MapPut("/scripts", async (string id, ScriptsRequest request, ProjectService projects, AppBuilderService app, HttpContext context, CancellationToken token) =>
            Results.Ok(AppBuilderDto.From(await app.SetScriptsAsync(Access(projects, context, id, ProjectRole.Owner).Project, context.CurrentUser(), request.On, request.Seconds, token))));

        builder.MapPut("/make-forms", async (string id, MakeFormsRequest request, ProjectService projects, AppBuilderService app, HttpContext context, CancellationToken token) =>
            Results.Ok(AppBuilderDto.From(await app.SetMakeFormsAsync(Access(projects, context, id, ProjectRole.Owner).Project, context.CurrentUser(), request.On, token))));

        builder.MapPut("/frame-domains", async (string id, FrameDomainsRequest request, ProjectService projects, AppBuilderService app, HttpContext context, CancellationToken token) =>
            Results.Ok(AppBuilderDto.From(await app.SaveFrameDomainsAsync(Access(projects, context, id, ProjectRole.Owner).Project, context.CurrentUser(), request.Domains, token))));

        builder.MapPut("/theme", async (string id, AppTheme theme, ProjectService projects, AppBuilderService app, HttpContext context, CancellationToken token) =>
            Results.Ok(AppBuilderDto.From(await app.SaveThemeAsync(Access(projects, context, id, ProjectRole.Builder).Project, context.CurrentUser(), theme, token))));

        builder.MapPut("/navigation", async (string id, AppNavigation navigation, ProjectService projects, AppBuilderService app, HttpContext context, CancellationToken token) =>
            Results.Ok(AppBuilderDto.From(await app.SaveNavigationAsync(Access(projects, context, id, ProjectRole.Builder).Project, context.CurrentUser(), navigation, token))));

        // The logo is the request body itself (PNG, JPG or WebP); its size and shape are checked.
        builder.MapPut("/logo", async (string id, ProjectService projects, AppBuilderService app, HttpContext context, CancellationToken token) =>
        {
            var access = Access(projects, context, id, ProjectRole.Builder);
            using var body = new MemoryStream();
            await context.Request.Body.CopyToAsync(body, token);
            if (body.Length > AppBuilderRules.LogoMaxBytes)
                throw new GearsException(GearsError.Validation, $"The logo must be at most {AppBuilderRules.LogoMaxBytes / 1024 / 1024} MB.");
            return Results.Ok(AppBuilderDto.From(await app.SaveLogoAsync(access.Project, context.CurrentUser(), body.ToArray(), token)));
        });

        builder.MapDelete("/logo", async (string id, ProjectService projects, AppBuilderService app, HttpContext context, CancellationToken token) =>
            Results.Ok(AppBuilderDto.From(await app.RemoveLogoAsync(Access(projects, context, id, ProjectRole.Builder).Project, context.CurrentUser(), token))));

        // The logo at Development's head, or at another environment's commit (?environment=testing).
        builder.MapGet("/logo", async (string id, string? environment, ProjectService projects, AppBuilderService app, EnvironmentService environments,
            HttpContext context, CancellationToken token) =>
        {
            var kind = environment is null ? EnvironmentSlug.Development : HostingEndpoints.Kind(environment);
            // The app's logo, for anyone who opens it (AU11).
            var project = (await projects.App(context, id, kind, signedIn: true).WithOpenPagesAsync(kind, context, token)).Project;
            string? commit = null;
            if (kind != EnvironmentSlug.Development && (commit = environments.Info(project, kind).AppliedCommit) is null)
                return Results.NotFound();
            return await app.LogoAsync(project, commit, token) is { } logo ? Results.File(logo.Bytes, logo.ContentType) : Results.NotFound();
        });

        return api;
    }

    private static ProjectAccess Access(ProjectService projects, HttpContext context, string id, ProjectRole minimum)
        => projects.Get(context.CurrentUser(), Key.TryParse(id, out var key) ? key : throw new GearsException(GearsError.NotFound, "No such project."), minimum);
}
