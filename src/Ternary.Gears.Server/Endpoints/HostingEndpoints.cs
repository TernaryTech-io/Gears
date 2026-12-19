using System.Net;
using Ternary.Data;
using Ternary.Data.Query;
using Ternary.Gears.ApiBuilder;
using Ternary.Gears.Hosting;
using Ternary.Gears.Projects;
using Ternary.Gears.Records;
using Ternary.Gears.Server.Auth;
using Ternary.Gears.Users;
using Yarp.ReverseProxy.Forwarder;

namespace Ternary.Gears.Server.Endpoints;

/// <summary>An environment's app, with where to reach it: <c>/apps/{environment}/{stub}/</c>.</summary>
public sealed record AppDto(EnvironmentSlug Kind, AppStatus Status, string? Commit, DateTime? Started, string? Message, bool Wanted, string Address, string Stub)
{
    public static AppDto From(string stub, AppInfo info, bool wanted)
        => new(info.Kind, info.Status, info.Commit, info.Started, info.Message, wanted, $"/apps/{info.Kind.ToString().ToLowerInvariant()}/{stub}/", stub);
}

/// <summary>The app's name in its address, whether it's the default, and the default.</summary>
public sealed record AppStubDto(string Stub, bool IsDefault, string Default);

/// <summary>A new name for the app's address; empty for the default.</summary>
public sealed record AppStubRequest(string? Stub);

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
            return Results.Ok(AppDto.From(projects.AppStub(project), hosts.Info(project, environment), hosts.IsWanted(project, environment)));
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
            return Results.Ok(AppDto.From(projects.AppStub(project), hosts.Info(project, environment), false));
        });

        // The app's name in its address (/apps/{environment}/{stub}/): anyone on the project reads it, Owners set it.
        var stub = api.MapGroup("/projects/{id}/app-stub").RequireAuthorization();
        stub.MapGet("", (string id, ProjectService projects, HttpContext context) =>
        {
            var project = Access(projects, context, id, ProjectRole.Viewer).Project;
            return Results.Ok(new AppStubDto(projects.AppStub(project), projects.HasDefaultStub(project), ProjectService.DefaultStub(project)));
        });
        stub.MapPut("", (string id, AppStubRequest request, ProjectService projects, HttpContext context) =>
        {
            var key = Key.TryParse(id, out var parsed) ? parsed : throw new GearsException(GearsError.NotFound, "No such project.");
            projects.SetAppStub(context.CurrentUser(), key, request.Stub);
            var project = Access(projects, context, id, ProjectRole.Viewer).Project;
            return Results.Ok(new AppStubDto(projects.AppStub(project), projects.HasDefaultStub(project), ProjectService.DefaultStub(project)));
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
/// <c>/apps/{environment}/{stub}/…</c>: forwards to the environment's app (D5), as the Studio's
/// signed-in user (the app's own pages) or an Api Key for the environment (a service, or a user);
/// CLI tokens are refused. Reading (GET, HEAD, OPTIONS, and finding records with
/// <c>POST api/{category}/{model}/query</c>) needs Viewer; anything else Editor. Api Keys reach only
/// the app's API, and only the models and operations the API Builder offers (<see cref="ApiAccess"/>).
/// The app's builder routes (<c>api/{category}/builder</c>: create and drop the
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
        // The address is /apps/{environment}/{stub}/…. One from before stubs, /apps/{project id}/{environment}/…,
        // keeps working: a browser is sent to the new one (308: the method and body are kept); a caller
        // signing in with a header (an Api Key) is answered there, since clients drop the header on a redirect.
        app.Map("/apps/{first}/{second}/{**path}", async (string first, string second, string? path, HttpContext context,
            ProjectService projects, AppHostManager hosts, ApiKeyService keys, UserService users, ApiAccess access, IHttpForwarder forwarder) =>
        {
            Key projectId;
            EnvironmentSlug environment;
            if (System.Text.RegularExpressions.Regex.IsMatch(first, "^[0-9a-fA-F]{24}$") && Key.TryParse(first, out var oldId))
            {
                var moved = projects.Find(oldId);
                environment = HostingEndpoints.Kind(second);
                if (!context.Request.Headers.ContainsKey("Authorization"))
                {
                    context.Response.Redirect($"/apps/{environment.Value}/{projects.AppStub(moved)}/{path}{context.Request.QueryString}", permanent: true, preserveMethod: true);
                    return;
                }
                projectId = moved.Id;
            }
            else
            {
                environment = HostingEndpoints.Kind(first);
                projectId = (projects.FindByStub(second) ?? throw new GearsException(GearsError.NotFound, $"No app is named {second}.")).Id;
            }
            // The address itself, opened in a browser: the app has nothing there (its API is under api/…),
            // so it's sent to the app's pages, which the Studio draws.
            if (string.IsNullOrEmpty(path) && HttpMethods.IsGet(context.Request.Method) && !context.Request.Headers.ContainsKey("Authorization"))
            {
                context.Response.Redirect($"/projects/{projectId}/app/{environment.Value}");
                return;
            }
            await ForwardAsync(context, projectId, environment, (path ?? string.Empty).Split('/', StringSplitOptions.RemoveEmptyEntries),
                projects, hosts, keys, users, access, forwarder);
        }).AllowAnonymous();

        // The short address for Api Keys: /{environment}/api/{interface}/{model}. The key belongs to
        // one project (and one environment), so it names the app; the interface names the data
        // source in it: the project's own (named after the project), a category's, or an External
        // Data Source's. Only Api Keys: the Studio's sign-in reaches the apps by their /apps/ address.
        // (Gears' own /api/… and /apps/… are matched first: a fixed first segment wins.)
        app.Map("/{environment:regex(^[a-z][a-z0-9-]{{0,39}}$)}/api/{**path}", async (string environment, string? path, HttpContext context,
            ProjectService projects, AppHostManager hosts, ApiKeyService keys, UserService users, ApiAccess access, IHttpForwarder forwarder) =>
        {
            var header = context.Request.Headers.Authorization.ToString();
            if (!header.StartsWith("Bearer " + ApiKeyService.Prefix, StringComparison.Ordinal))
                throw new GearsException(GearsError.Unauthorized,
                    $"Send an Api Key as Authorization: Bearer {ApiKeyService.Prefix}…. A Builder makes them in the API Builder, under Api Keys.");
            var key = keys.Validate(header["Bearer ".Length..].Trim())
                ?? throw new GearsException(GearsError.Unauthorized, "The Api Key is invalid or was revoked.");
            await ForwardAsync(context, key.ProjectId, HostingEndpoints.Kind(environment), ["api", .. (path ?? string.Empty).Split('/', StringSplitOptions.RemoveEmptyEntries)],
                projects, hosts, keys, users, access, forwarder);
        }).AllowAnonymous();
        return app;
    }

    /// <summary>
    /// Sends a call on to the environment's app, by whoever's calling (<see cref="Caller"/>): its
    /// path's <paramref name="segments"/> from <c>api</c> on (or the app's own pages'). Keys reach
    /// only the API, and only what the API Builder offers; an External Data Source's models are
    /// answered here.
    /// </summary>
    private static async Task ForwardAsync(HttpContext context, Key projectId, EnvironmentSlug environment, string[] segments,
        ProjectService projects, AppHostManager hosts, ApiKeyService keys, UserService users, ApiAccess access, IHttpForwarder forwarder)
    {
        var read = Reads.Contains(context.Request.Method, StringComparer.OrdinalIgnoreCase) || IsQuery(context.Request.Method, segments);
        // A record created with a form people who only view may submit (AU11): the form is named,
        // and the caller needs only to view (anyone signed in, on a page open to everyone).
        var form = !read && !context.Request.Headers.ContainsKey("Authorization") ? Submissions.Parse(context.Request.Headers[Submissions.Header]) : null;
        var caller = Caller(context, projectId, environment, read || form is not null, projects, keys, users, signedIn: form is not null);

        if (segments.Length >= 3 && segments[0].Equals("api", StringComparison.OrdinalIgnoreCase) && segments[2].Equals("builder", StringComparison.OrdinalIgnoreCase))
            throw new GearsException(GearsError.Forbidden, "Gears manages the database, so the app's builder routes aren't available.");

        // Keys reach only the API, and only what the API Builder offers; the app's own pages reach everything.
        // A file's models aren't in the app: Gears answers them, read only (and a database's, on a commit before their code).
        var call = ApiCall.Of(context.Request.Method, segments);
        if (form is not null && caller.Level < ProjectRole.Editor)
            await SubmittedAsync(context, caller, environment, form, call, segments, access);
        if (caller.ByKey && call is null)
            throw new GearsException(GearsError.NotFound, "Api Keys reach the app's API: /{environment}/api/{interface}/{model}.");
        var external = call is null ? null : await access.CheckAsync(caller.Project, environment, segments[1], call, caller.ByKey, context.RequestAborted);
        // Beside the roles, a model limited to User Groups (File-Storage-Plan S6a step 4).
        if (call is { Operation: not ApiOperation.None } && caller.Level is { } level)
        {
            var grants = context.RequestServices.GetRequiredService<ModelAccessService>();
            foreach (var (model, operation) in await access.ModelsOfAsync(caller.Project, environment, call, context.RequestAborted))
                await grants.EnsureAsync(caller.Project, environment, [model], operation, level, caller.User, context.RequestAborted);
        }
        if (external is not null)
        {
            await ExternalAsync(context, access, caller.Project, environment, external, segments);
            return;
        }

        var target = hosts.Target(caller.Project, environment)
            ?? throw new GearsException(GearsError.Unavailable, $"The {environment} app isn't running. A Builder can start it on the Environments page.");

        context.Request.Path = "/" + string.Join('/', segments);
        context.Request.PathBase = default;
        var error = await forwarder.SendAsync(context, target.Address.ToString(), Client, ForwarderRequestConfig.Empty,
            new Transformer(target, caller.Who, caller.Role, Groups(context, caller, environment)));
        if (error != ForwarderError.None && !context.Response.HasStarted)
            throw new GearsException(GearsError.Unavailable, $"The {environment} app didn't answer.");
        // Record changed: a write the app took starts the workflows listening for it, in the background.
        if (error == ForwarderError.None && context.Response.StatusCode is >= 200 and < 300 && call is { Operation: not (ApiOperation.Read or ApiOperation.None) } written
            && written.Relation is null)
        {
            var change = written.Operation.HasFlag(ApiOperation.Delete) ? Pipelines.Standard.RecordChange.Deleted
                : written.Operation.HasFlag(ApiOperation.Create) ? Pipelines.Standard.RecordChange.Created : Pipelines.Standard.RecordChange.Updated;
            string[] ids = segments.Length == 4 && !segments[3].Equals("upsert", StringComparison.OrdinalIgnoreCase) ? [segments[3]] : [];
            _ = context.RequestServices.GetRequiredService<Ternary.Gears.Automation.AutomationEvents>()
                .RecordChangedAsync(caller.Project, environment, written.Model, change, ids);
        }
    }

    /// <summary>
    /// Who's calling the app: the project, who the app is told it is, their role (or <c>Service</c>),
    /// whether by an Api Key, and the Gears user (none for a service key).
    /// </summary>
    /// <param name="Level">Their role on the project; <see langword="null"/> for a service key.</param>
    private sealed record AppCaller(GearsProject Project, string Who, string Role, bool ByKey = false, Key? User = null, ProjectRole? Level = null,
        AppAudience? Audience = null);

    /// <summary>The most a form's record may be, as the app's API is sent it.</summary>
    private const int MostSubmitted = 1024 * 1024;

    /// <summary>
    /// A record created by someone who only views, with a form that lets them (AU11,
    /// <see cref="Pages.SubmitRules"/>): it must be a create of the form's model, on the page or module
    /// they may open, and only the form's inputs' fields go on to the app.
    /// </summary>
    private static async Task SubmittedAsync(HttpContext context, AppCaller caller, EnvironmentSlug environment, Submissions.Where where, ApiCall? call,
        string[] segments, ApiAccess access)
    {
        if (call is not { Operation: ApiOperation.Create, Relation: null } || segments.Length != 3 || !HttpMethods.IsPost(context.Request.Method))
            throw new GearsException(GearsError.Forbidden, "A form people who only view submit creates a record, and nothing else.");
        var (form, item) = await Submissions.FormAsync(new ProjectAccess(caller.Project, caller.Level!.Value, caller.Audience), environment, where, context,
            context.RequestAborted);
        var models = await access.ModelsOfAsync(caller.Project, environment, call, context.RequestAborted);
        if (models.Count != 1 || !string.Equals(models[0].Model, item.Model, StringComparison.OrdinalIgnoreCase))
            throw new GearsException(GearsError.Forbidden, $"{form.Name} creates {item.Model} records, and nothing else.");
        var body = await PageEndpoints.ReadBodyAsync(context, MostSubmitted, context.RequestAborted);
        if (System.Text.Json.Nodes.JsonNode.Parse(body.Length == 0 ? "{}"u8 : body) is not System.Text.Json.Nodes.JsonObject record)
            throw new GearsException(GearsError.Validation, "Send the record as a JSON object.");
        var fields = Pages.SubmitRules.Fields(form);
        foreach (var name in record.Select(p => p.Key).Where(k => !fields.Contains(k)).ToList())
            record.Remove(name);
        var sent = System.Text.Encoding.UTF8.GetBytes(record.ToJsonString());
        context.Request.Body = new MemoryStream(sent);
        context.Request.ContentLength = sent.Length;
        context.Request.ContentType = "application/json";
    }

    /// <summary>
    /// The caller's User Groups in the environment, as <c>X-Gears-Groups</c> carries them (File-Storage-Plan
    /// S6a step 2): each name URL-encoded, as a name may hold any letter, separated by commas, which no
    /// name holds. A service key is in none; a user key is in its maker's.
    /// </summary>
    private static string Groups(HttpContext context, AppCaller caller, EnvironmentSlug environment)
        => caller.User is not { } user ? ""
            : string.Join(',', context.RequestServices.GetRequiredService<GroupService>().GroupsOf(caller.Project.Id, environment, user).Select(Uri.EscapeDataString));

    /// <summary>
    /// The caller, by tier (Gears-Plan.md, "API Builder"):
    /// <list type="bullet">
    /// <item>an Api Key (<c>Bearer gak_…</c>) for this project and environment: a service key acts as
    /// the service; a user key as its maker, within their current role;</item>
    /// <item>a CLI token (<c>Bearer gears_…</c>) is refused: it signs in to Gears, not to apps;</item>
    /// <item>otherwise the Studio's sign-in: the app's own pages, within the user's role (or as a
    /// Viewer, for someone given the app, AU11).</item>
    /// </list>
    /// Reading needs Viewer and anything else Editor; a service key may do both.
    /// </summary>
    /// <param name="signedIn">Whether anyone signed in may call (a form open to everyone, AU11): checked by the form after.</param>
    private static AppCaller Caller(HttpContext context, Key projectId, EnvironmentSlug environment, bool read,
        ProjectService projects, ApiKeyService keys, UserService users, bool signedIn = false)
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
                return new AppCaller(projects.Find(projectId), $"service:{key.Id}", "Service", true);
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
            return new AppCaller(access.Project, maker.Id.ToString(), access.Role.ToString(), true, maker.Id, access.Role);
        }
        if (header.StartsWith("Bearer " + AccessTokenService.TokenPrefix, StringComparison.Ordinal))
            throw new GearsException(GearsError.Forbidden, "CLI access tokens don't reach apps. Make an Api Key for this environment (Api Builder, Api Keys).");
        // The Studio's sign-in: a member, or someone given the environment's app (AU11), as a Viewer.
        var user = context.CurrentUser();
        var opened = projects.App(user, projectId, environment, minimum, signedIn);
        return new AppCaller(opened.Project, user.Id.ToString(), opened.Role.ToString(), User: user.Id, Level: opened.Role, Audience: opened.App);
    }

    /// <summary>A query on an external model, as the app's <c>POST …/query</c> takes it.</summary>
    private sealed record ExternalQuery(FilterGroup? Filter, List<QuerySort>? Sort, int Skip = 0, int Take = 100);

    /// <summary>
    /// Answers a read of an External Data Source's model, a file's from the environment's load of it
    /// and a database's live: <c>GET {model}</c> (<c>?skip=&amp;take=</c>) lists rows, and
    /// <c>POST {model}/query</c> filters and sorts them (<c>{ items, total }</c>), like the app's API.
    /// There's no fetch by key: a file's rows have none, and a database's come with its generated code.
    /// </summary>
    private static async Task ExternalAsync(HttpContext context, ApiAccess access, GearsProject project, EnvironmentSlug environment, ApiEndpoint model, string[] segments)
    {
        var json = context.RequestServices.GetRequiredService<Microsoft.Extensions.Options.IOptions<Microsoft.AspNetCore.Http.Json.JsonOptions>>().Value.SerializerOptions;
        var token = context.RequestAborted;
        context.Response.Headers.XContentTypeOptions = "nosniff";
        if (segments.Length == 3 && !HttpMethods.IsPost(context.Request.Method))
        {
            if (context.Request.Query.ContainsKey("id"))
                throw new GearsException(GearsError.Validation, $"{model.Model}'s rows aren't fetched by key here. Find them with POST …/{segments[2]}/query.");
            var skip = int.TryParse(context.Request.Query["skip"], out var s) ? s : 0;
            var take = int.TryParse(context.Request.Query["take"], out var t) ? t : 100;
            var page = await access.QueryExternalAsync(project, environment, model, null, null, skip, take, token);
            await context.Response.WriteAsJsonAsync(page.Items, json, token);
            return;
        }
        if (segments.Length == 4 && HttpMethods.IsPost(context.Request.Method))
        {
            ExternalQuery query;
            try
            {
                query = await context.Request.ReadFromJsonAsync<ExternalQuery>(json, token) ?? new ExternalQuery(null, null);
            }
            catch (System.Text.Json.JsonException e)
            {
                throw new GearsException(GearsError.Validation, $"The query isn't valid: {e.Message}", e);
            }
            await context.Response.WriteAsJsonAsync(await access.QueryExternalAsync(project, environment, model, query.Filter, query.Sort, query.Skip, query.Take, token), json, token);
            return;
        }
        throw new GearsException(GearsError.NotFound, $"{model.Model}'s rows aren't fetched by key here. Find them with POST …/{segments[2]}/query.");
    }

    /// <summary>Ternary.Data.Api's query route, which only reads: <c>POST api/{category}/{model}/query</c>.</summary>
    private static bool IsQuery(string method, string[] segments)
        => HttpMethods.IsPost(method) && segments.Length == 4
            && segments[0].Equals("api", StringComparison.OrdinalIgnoreCase) && segments[3].Equals("query", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Swaps the caller's credentials for the app's host key and who's asking (their role and groups);
    /// keeps the app from setting cookies or serving active content on the Studio's origin.
    /// </summary>
    private sealed class Transformer(AppTarget target, string who, string role, string groups) : HttpTransformer
    {
        private static readonly string[] Removed = ["Cookie", "Authorization", AppHostManager.KeyHeader, "X-Gears-User", "X-Gears-Role", "X-Gears-Groups"];

        public override async ValueTask TransformRequestAsync(HttpContext httpContext, HttpRequestMessage proxyRequest, string destinationPrefix, CancellationToken cancellationToken)
        {
            await base.TransformRequestAsync(httpContext, proxyRequest, destinationPrefix, cancellationToken);
            foreach (var header in Removed)
                proxyRequest.Headers.Remove(header);
            proxyRequest.Headers.TryAddWithoutValidation(AppHostManager.KeyHeader, target.Key);
            proxyRequest.Headers.TryAddWithoutValidation("X-Gears-User", who);
            proxyRequest.Headers.TryAddWithoutValidation("X-Gears-Role", role);
            if (groups.Length > 0)
                proxyRequest.Headers.TryAddWithoutValidation("X-Gears-Groups", groups);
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
