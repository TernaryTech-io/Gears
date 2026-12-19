using Ternary.Data;
using Ternary.Gears.Projects;
using Ternary.Gears.Records;
using Ternary.Gears.Server.Auth;

namespace Ternary.Gears.Server.Endpoints;

/// <summary>
/// Access to one environment's app (Authentication plan AU11), for the endpoints the app runtime
/// calls: project members with their role, people given the app as Viewers, and, where an
/// endpoint takes them, anyone signed in, to the pages open to everyone. The Studio's own
/// project endpoints keep <see cref="ProjectService.Get"/>, members only.
/// </summary>
internal static class AppAccess
{
    /// <summary>The caller's access to the app in <paramref name="environment"/> (<see cref="ProjectService.App"/>).</summary>
    public static ProjectAccess App(this ProjectService projects, HttpContext context, string id, EnvironmentSlug environment,
        ProjectRole minimum = ProjectRole.Viewer, bool signedIn = false)
        => projects.App(context.CurrentUser(), Key.TryParse(id, out var key) ? key : throw new GearsException(GearsError.NotFound, "No such project."),
            environment, minimum, signedIn);

    /// <summary>
    /// For someone only signed in, where what's asked for isn't one page's (the footer, page files,
    /// the logo): the app must have a page open to everyone, or it's not theirs to see.
    /// </summary>
    public static async Task<ProjectAccess> WithOpenPagesAsync(this ProjectAccess access, EnvironmentSlug environment, HttpContext context, CancellationToken token)
    {
        if (access.App != AppAudience.SignedIn)
            return access;
        var navigation = await context.RequestServices.GetRequiredService<Views.AppBuilderService>().NavigationAsync(access.Project, environment, token);
        return navigation.SignedIn.Count > 0 ? access : throw new GearsException(GearsError.NotFound, "No such project.");
    }

    /// <summary>Refuses someone who's only signed in, where only project members and people given the app may go.</summary>
    public static ProjectAccess NotOnlySignedIn(this ProjectAccess access)
        => access.App == AppAudience.SignedIn ? throw new GearsException(GearsError.NotFound, "No such project.") : access;
}
