using System.Net;
using Ternary.Data;
using Ternary.Gears.ApiBuilder;
using Ternary.Gears.Hosting;
using Ternary.Gears.Projects;
using Ternary.Gears.Records;
using Ternary.Gears.Server.Auth;
using Ternary.Gears.Users;
using Yarp.ReverseProxy.Forwarder;

namespace Ternary.Gears.Server.Endpoints;

/// <summary>An environment's app, with where to reach it.</summary>
public sealed record AppDto(EnvironmentSlug Kind, AppStatus Status, string? Commit, DateTime? Started, string? Message, bool Wanted, string Address)
{
    public static AppDto From(string projectId, AppInfo info, bool wanted)
        => new(info.Kind, info.Status, info.Commit, info.Started, info.Message, wanted, $"/apps/{projectId}/{info.Kind.ToString().ToLowerInvariant()}/");
}

/// <summary>An app's output after a line.</summary>
public sealed record AppLogDto(IReadOnlyList<AppLogLine> Lines);

internal static class HostingEndpoints
{
    /// <summary>
    /// <c>/api/projects/{id}/environments/{kind}/app</c>: the environment's app. Anyone on the
    /// project sees its status; Builders start and stop it and read its output.
    /// </summary>
    public static RouteGroupBuilder MapHostingEndpoints(this RouteGroupBuilder api)
    {
        var app = api.MapGroup("/projects/{id}/environments/{kind}/app").RequireAuthorization();

        app.MapGet("", (string id, string kind, ProjectService projects, AppHostManager hosts, HttpContext context) =>
        {
            var project = Access(projects, context, id, ProjectRole.Viewer).Project;
            var environment = Kind(kind);
            return Results.Ok(AppDto.From(id, hosts.Info(project, environment), hosts.IsWanted(project, environment)));
        });

        app.MapPost("/start", async (string id, string kind, ProjectService projects, AppHostManager hosts, HttpContext context) =>
        {
            var project = Access(projects, context, id, ProjectRole.Builder).Project;
            var run = await hosts.StartAsync(project, context.CurrentUser(), Kind(kind));
            return Results.Accepted($"/api/projects/{id}/builds/{run.Id}", new { run = BuildRunDto.From(run, false) });
        });

        app.MapPost("/stop", async (string id, string kind, ProjectService projects, AppHostManager hosts, HttpContext context) =>
        {
            var project = Access(projects, context, id, ProjectRole.Builder).Project;
            var environment = Kind(kind);
            await hosts.StopAsync(project, environment);
            return Results.Ok(AppDto.From(id, hosts.Info(project, environment), false));
        });

        app.MapGet("/logs", (string id, string kind, long? after, ProjectService projects, AppHostManager hosts, HttpContext context) =>
            Results.Ok(new AppLogDto(hosts.Logs(Access(projects, context, id, ProjectRole.Builder).Project, Kind(kind), after ?? 0))));

        return api;
    }

    private static ProjectAccess Access(ProjectService projects, HttpContext context, string id, ProjectRole minimum)
        => projects.Get(context.CurrentUser(), Key.TryParse(id, out var key) ? key : throw new GearsException(GearsError.NotFound, "No such project."), minimum);

    internal static EnvironmentSlug Kind(string kind)
        => EnvironmentSlug.TryParse(kind, out var value)
            ? value
            : throw new GearsException(GearsError.NotFound, $"No environment {kind}.");
}

/// <summary>
/// <c>/apps/{project}/{environment}/…</c>: forwards to the environment's app (D5), as the Studio's
/// signed-in user (the app's own pages) or an Api Key for the environment (a service, or a user);
/// CLI tokens are refused. Reading (GET, HEAD, OPTIONS, and finding records with
/// <c>POST api/{category}/{model}/query</c>) needs Viewer; anything else Editor. The app's builder routes (<c>api/{category}/builder</c>: create and drop the
/// database, tables and migrations) aren't forwarded: Gears manages the database.
/// </summary>
internal static class AppProxy
{
    private static readonly HttpMessageInvoker Client = new(new SocketsHttpHandler
    {
        UseProxy = false,
        AllowAutoRedirect = false,
        AutomaticDecompression = DecompressionMethods.None,
        UseCookies = false,
        ConnectTimeout = TimeSpan.FromSeconds(10)
    });

    private static readonly string[] Reads = [HttpMethods.Get, HttpMethods.Head, HttpMethods.Options];

    public static WebApplication MapAppProxy(this WebApplication app)
    {
        // Authenticated here rather than by the endpoint: an Api Key reaches only this route, so it
        // isn't one of Gears' sign-in schemes (it can't call the rest of Gears' API).
        app.Map("/apps/{id}/{kind}/{**path}", async (string id, string kind, string? path, HttpContext context,
            ProjectService projects, AppHostManager hosts, ApiKeyService keys, UserService users, IHttpForwarder forwarder) =>
        {
            var segments = (path ?? string.Empty).Split('/', StringSplitOptions.RemoveEmptyEntries);
            var read = Reads.Contains(context.Request.Method, StringComparer.OrdinalIgnoreCase) || IsQuery(context.Request.Method, segments);
            var projectId = Key.TryParse(id, out var key) ? key : throw new GearsException(GearsError.NotFound, "No such project.");
            var environment = HostingEndpoints.Kind(kind);
            var caller = Caller(context, projectId, environment, read, projects, keys, users);

            if (segments.Length >= 3 && segments[0].Equals("api", StringComparison.OrdinalIgnoreCase) && segments[2].Equals("builder", StringComparison.OrdinalIgnoreCase))
                throw new GearsException(GearsError.Forbidden, "Gears manages the database, so the app's builder routes aren't available.");

            var target = hosts.Target(caller.Project, environment)
                ?? throw new GearsException(GearsError.Unavailable, $"The {environment} app isn't running. A Builder can start it on the Environments page.");

            context.Request.Path = "/" + string.Join('/', segments);
            context.Request.PathBase = default;
            var error = await forwarder.SendAsync(context, target.Address.ToString(), Client, ForwarderRequestConfig.Empty,
                new Transformer(target, caller.Who, caller.Role));
            if (error != ForwarderError.None && !context.Response.HasStarted)
                throw new GearsException(GearsError.Unavailable, $"The {environment} app didn't answer.");
        }).AllowAnonymous();
        return app;
    }

    /// <summary>Who's calling the app: the project, who the app is told it is, and their role (or <c>Service</c>).</summary>
    private sealed record AppCaller(GearsProject Project, string Who, string Role);

    /// <summary>
    /// The caller, by tier (Gears-Plan.md, "API Builder"):
    /// <list type="bullet">
    /// <item>an Api Key (<c>Bearer gak_…</c>) for this project and environment: a service key acts as
    /// the service; a user key as its maker, within their current role;</item>
    /// <item>a CLI token (<c>Bearer gears_…</c>) is refused: it signs in to Gears, not to apps;</item>
    /// <item>otherwise the Studio's sign-in: the app's own pages, within the user's role.</item>
    /// </list>
    /// Reading needs Viewer and anything else Editor; a service key may do both.
    /// </summary>
    private static AppCaller Caller(HttpContext context, Key projectId, EnvironmentSlug environment, bool read,
        ProjectService projects, ApiKeyService keys, UserService users)
    {
        var minimum = read ? ProjectRole.Viewer : ProjectRole.Editor;
        var header = context.Request.Headers.Authorization.ToString();
        if (header.StartsWith("Bearer " + ApiKeyService.Prefix, StringComparison.Ordinal))
        {
            var key = keys.Validate(header["Bearer ".Length..].Trim())
                ?? throw new GearsException(GearsError.Unauthorized, "The Api Key is invalid or was revoked.");
            if (key.ProjectId != projectId)
                throw new GearsException(GearsError.NotFound, "No such project.");
            if (key.Environment != environment.Value)
                throw new GearsException(GearsError.Forbidden, $"This key is for the {key.Environment} environment's app.");
            if (key.Kind == ApiKeyKind.Service)
                return new AppCaller(projects.Find(projectId), $"service:{key.Id}", "Service");
            GearsUser maker;
            try
            {
                maker = users.Get(key.CreatedBy);
            }
            catch (GearsException)
            {
                throw new GearsException(GearsError.Unauthorized, "The Api Key's user no longer exists.");
            }
            if (maker.Disabled)
                throw new GearsException(GearsError.Unauthorized, "The Api Key's user is disabled.");
            var access = projects.Get(maker, projectId, minimum);
            return new AppCaller(access.Project, maker.Id.ToString(), access.Role.ToString());
        }
        if (header.StartsWith("Bearer " + AccessTokenService.TokenPrefix, StringComparison.Ordinal))
            throw new GearsException(GearsError.Forbidden, "CLI access tokens don't reach apps. Make an Api Key for this environment (Api Builder, Api Keys).");
        var user = context.CurrentUser();
        var signedIn = projects.Get(user, projectId, minimum);
        return new AppCaller(signedIn.Project, user.Id.ToString(), signedIn.Role.ToString());
    }

    /// <summary>Ternary.Data.Api's query route, which only reads: <c>POST api/{category}/{model}/query</c>.</summary>
    private static bool IsQuery(string method, string[] segments)
        => HttpMethods.IsPost(method) && segments.Length == 4
            && segments[0].Equals("api", StringComparison.OrdinalIgnoreCase) && segments[3].Equals("query", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Swaps the caller's credentials for the app's host key and who's asking; keeps the app from
    /// setting cookies or serving active content on the Studio's origin.
    /// </summary>
    private sealed class Transformer(AppTarget target, string who, string role) : HttpTransformer
    {
        private static readonly string[] Removed = ["Cookie", "Authorization", AppHostManager.KeyHeader, "X-Gears-User", "X-Gears-Role"];

        public override async ValueTask TransformRequestAsync(HttpContext httpContext, HttpRequestMessage proxyRequest, string destinationPrefix, CancellationToken cancellationToken)
        {
            await base.TransformRequestAsync(httpContext, proxyRequest, destinationPrefix, cancellationToken);
            foreach (var header in Removed)
                proxyRequest.Headers.Remove(header);
            proxyRequest.Headers.TryAddWithoutValidation(AppHostManager.KeyHeader, target.Key);
            proxyRequest.Headers.TryAddWithoutValidation("X-Gears-User", who);
            proxyRequest.Headers.TryAddWithoutValidation("X-Gears-Role", role);
        }

        public override async ValueTask<bool> TransformResponseAsync(HttpContext httpContext, HttpResponseMessage? proxyResponse, CancellationToken cancellationToken)
        {
            var result = await base.TransformResponseAsync(httpContext, proxyResponse, cancellationToken);
            var headers = httpContext.Response.Headers;
            headers.Remove("Set-Cookie");
            headers.ContentSecurityPolicy = "sandbox; default-src 'none'";
            headers.XContentTypeOptions = "nosniff";
            return result;
        }
    }
}

/// <summary>Ends the apps an earlier Gears left running, then starts those that were running when Gears last stopped, once the server is up.</summary>
internal sealed class AppResumeService(AppHostManager hosts, Setup.SetupService setup, IHostApplicationLifetime lifetime, ILogger<AppResumeService> logger) : IHostedService
{
    public Task StartAsync(CancellationToken cancellationToken)
    {
        lifetime.ApplicationStarted.Register(() => _ = Task.Run(async () =>
        {
            try
            {
                // Apps a Gears that was killed left running first, so they don't hold on to their copies.
                hosts.EndLeftovers();
                if (setup.IsComplete)
                    await hosts.ResumeAsync(lifetime.ApplicationStopping);
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "Starting the apps again failed.");
            }
        }));
        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}
