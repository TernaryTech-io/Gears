using Ternary.Data;
using Ternary.Gears.Projects;
using Ternary.Gears.Records;
using Ternary.Gears.Server.Auth;
using Ternary.Gears.Views;
using Ternary.Gears.Workspaces;

namespace Ternary.Gears.Server.Endpoints;

/// <summary>The App Builder's settings, as the Studio and the app runtime get them.</summary>
/// <param name="Logo">Whether there's a logo (fetched from <c>…/app-builder/logo</c>).</param>
public sealed record AppBuilderDto(string? Commit, bool HasApplication, AppTheme Theme, AppNavigation Navigation, bool Logo)
{
    public static AppBuilderDto From(AppBuilderState state)
        => new(state.Commit, state.Application.HasApplication, state.Theme, state.Navigation, state.Logo is not null);
}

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
            var project = Access(projects, context, id, ProjectRole.Viewer).Project;
            var kind = environment is null ? EnvironmentSlug.Development : HostingEndpoints.Kind(environment);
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
