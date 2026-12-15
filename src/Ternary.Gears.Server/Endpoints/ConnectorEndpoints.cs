using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Options;
using Ternary.Data;
using Ternary.Gears.Connectors;
using Ternary.Gears.Projects;
using Ternary.Gears.Records;
using Ternary.Gears.Server.Auth;

namespace Ternary.Gears.Server.Endpoints;

/// <summary>A credential to save: its description, its shape, and its fields (a secret left out or blank keeps its value).</summary>
public sealed record CredentialRequest(string? Description, string Shape, JsonObject? Fields);

/// <summary>What a picker asks an options source for: the form's settings so far, what's typed, and the page.</summary>
public sealed record OptionsQuery(JsonObject? Settings, string? Filter, string? Cursor);

internal static class ConnectorEndpoints
{
    /// <summary>
    /// An environment's connectors and credentials:
    /// <list type="bullet">
    /// <item><c>GET /api/projects/{id}/environments/{kind}/connectors</c>: the credential shapes, storage kinds and connectors it can use (anyone on the project);</item>
    /// <item><c>POST …/connectors/options/{source}</c>: a page of an options source's values (Editors and up);</item>
    /// <item><c>GET /api/projects/{id}/environments/{kind}/vault/{name}/credential</c>: a credential's shape and fields, without its secrets (Builders and up);</item>
    /// <item><c>PUT …/vault/{name}/credential</c>: saves a credential's fields as its shape says (Builders and up);</item>
    /// <item><c>POST …/vault/{name}/credential/test</c>: tests it against the outside system (Builders and up);</item>
    /// <item><c>POST …/vault/{name}/credential/connect</c>: starts an OAuth 2 sign-in, returning the provider's address (Builders and up);</item>
    /// <item><c>POST …/vault/{name}/credential/disconnect</c>: forgets its token (Builders and up);</item>
    /// <item><c>POST …/vault/{name}/credential/refresh</c>: refreshes its token now (Builders and up).</item>
    /// </list>
    /// </summary>
    public static RouteGroupBuilder MapConnectorEndpoints(this RouteGroupBuilder api)
    {
        var connectors = api.MapGroup("/projects/{id}/environments/{kind}/connectors");

        connectors.MapGet("", (string id, string kind, ProjectService projects, ProjectConnectors known, HttpContext context) =>
            Results.Ok(known.Known(Project(projects, context, id, ProjectRole.Viewer), Kind(kind))));

        connectors.MapPost("/options/{source}", async (string id, string kind, string source, OptionsQuery query, ProjectService projects,
            ProjectConnectors known, HttpContext context, CancellationToken token) =>
            Results.Ok(await known.OptionsAsync(Project(projects, context, id, ProjectRole.Editor), Kind(kind), source, query.Settings ?? [],
                query.Filter, query.Cursor, token)));

        var credential = api.MapGroup("/projects/{id}/environments/{kind}/vault/{name}/credential");

        credential.MapGet("", (string id, string kind, string name, ProjectService projects, ProjectConnectors known, OAuth2Connections oauth,
            IOptions<GearsServerOptions> options, HttpContext context) =>
        {
            context.Response.Headers.CacheControl = "no-store";
            var project = Project(projects, context, id, ProjectRole.Builder);
            return Results.Ok(View(known, oauth, options, context, project, Kind(kind), name));
        });

        credential.MapPut("", (string id, string kind, string name, CredentialRequest request, ProjectService projects, ProjectConnectors known,
            OAuth2Connections oauth, IOptions<GearsServerOptions> options, HttpContext context) =>
        {
            var project = Project(projects, context, id, ProjectRole.Builder);
            var saved = known.Save(project, context.CurrentUser(), Kind(kind), name, request.Description, request.Shape, request.Fields ?? []);
            return Results.Ok(View(known, oauth, options, context, project, Kind(kind), saved.Name));
        });

        credential.MapPost("/test", async (string id, string kind, string name, ProjectService projects, ProjectConnectors known, HttpContext context,
            CancellationToken token) =>
            Results.Ok(await known.TestAsync(Project(projects, context, id, ProjectRole.Builder), Kind(kind), name, token)));

        credential.MapPost("/connect", (string id, string kind, string name, ProjectService projects, OAuth2Connections oauth,
            IOptions<GearsServerOptions> options, HttpContext context) =>
            Results.Ok(oauth.Start(Project(projects, context, id, ProjectRole.Builder), context.CurrentUser(), Kind(kind), name,
                RedirectUri(options, context))));

        credential.MapPost("/disconnect", (string id, string kind, string name, ProjectService projects, ProjectConnectors known,
            OAuth2Connections oauth, IOptions<GearsServerOptions> options, HttpContext context) =>
        {
            var project = Project(projects, context, id, ProjectRole.Builder);
            oauth.Disconnect(project, Kind(kind), name);
            return Results.Ok(View(known, oauth, options, context, project, Kind(kind), name));
        });

        credential.MapPost("/refresh", async (string id, string kind, string name, ProjectService projects, OAuth2Connections oauth,
            HttpContext context, CancellationToken token) =>
            Results.Ok(await oauth.RefreshAsync(Project(projects, context, id, ProjectRole.Builder), Kind(kind), name, token)));

        return api;
    }

    /// <summary>
    /// <c>GET /api/oauth/callback</c>, for anyone: where a provider sends someone back after an
    /// OAuth 2 sign-in. The state Connect made is what proves the sign-in is Gears'. It answers
    /// a page that tells the Studio window that opened it (<c>postMessage</c>), then closes.
    /// </summary>
    public static RouteGroupBuilder MapOAuth2Callback(this RouteGroupBuilder api)
    {
        api.MapGet("/oauth/callback", async (string? state, string? code, string? error, string? error_description, OAuth2Connections oauth,
            HttpContext context, CancellationToken token) =>
        {
            var finish = await oauth.CompleteAsync(state, code, error, error_description, token);
            context.Response.Headers.CacheControl = "no-store";
            return Results.Content(CallbackPage(finish), "text/html; charset=utf-8");
        }).AllowAnonymous();
        return api;
    }

    /// <summary>Where providers send people back: the server's public address, or this request's.</summary>
    internal static string RedirectUri(IOptions<GearsServerOptions> options, HttpContext context)
    {
        var root = options.Value.PublicUrl is { Length: > 0 } configured
            ? configured.TrimEnd('/')
            : $"{context.Request.Scheme}://{context.Request.Host}{context.Request.PathBase}";
        return root + "/api/oauth/callback";
    }

    private static CredentialView View(ProjectConnectors known, OAuth2Connections oauth, IOptions<GearsServerOptions> options, HttpContext context,
        GearsProject project, EnvironmentSlug slug, string name)
    {
        var view = known.Read(project, slug, name);
        return oauth.Status(project, slug, view.Name) is { } status ? view with { SignIn = status, RedirectUri = RedirectUri(options, context) } : view;
    }

    /// <summary>The page a sign-in ends on: it tells the Studio window that opened it, and closes; or says what happened.</summary>
    private static string CallbackPage(OAuth2Finish finish)
    {
        // JSON in a script: the default encoder escapes <, > and &, so it can't end the script.
        var message = JsonSerializer.Serialize(new { type = "gears-oauth", succeeded = finish.Succeeded, message = finish.Message, name = finish.Name });
        var html = HtmlEncoder.Default;
        return $$"""
            <!DOCTYPE html>
            <html lang="en"><head><meta charset="utf-8"><title>{{(finish.Succeeded ? "Connected" : "Not connected")}} · Gears</title>
            <style>body{font-family:system-ui,sans-serif;margin:3rem auto;max-width:32rem;padding:0 1rem;color:#222}</style></head>
            <body><h1>{{(finish.Succeeded ? "Connected" : "Not connected")}}</h1><p>{{html.Encode(finish.Message)}}</p><p>You can close this window.</p>
            <script>
            // A provider that sends Cross-Origin-Opener-Policy (Google does) leaves no opener: the channel reaches the Studio anyway.
            var message = {{message}};
            if (window.opener) window.opener.postMessage(message, window.location.origin);
            if (window.BroadcastChannel) { var channel = new BroadcastChannel('gears-oauth'); channel.postMessage(message); channel.close(); }
            window.close();
            </script></body></html>
            """;
    }

    private static GearsProject Project(ProjectService projects, HttpContext context, string id, ProjectRole minimum)
        => projects.Get(context.CurrentUser(), Key.TryParse(id, out var key) ? key : throw new GearsException(GearsError.NotFound, "No such project."), minimum).Project;

    private static EnvironmentSlug Kind(string kind)
        => EnvironmentSlug.TryParse(kind, out var value)
            ? value
            : throw new GearsException(GearsError.NotFound, $"No environment {kind}.");
}

/// <summary>
/// Keeps OAuth 2 sign-ins fresh: every minute, refreshes the tokens that are due
/// (<see cref="OAuth2Token.RefreshAt"/>). Only the server refreshes them; the Worker and the
/// app read what it keeps in the Vault.
/// </summary>
internal sealed class OAuth2RefreshService(OAuth2Connections oauth, Setup.SetupService setup, IHostApplicationLifetime lifetime,
    ILogger<OAuth2RefreshService> logger) : BackgroundService
{
    /// <summary>How often it looks for tokens that are due.</summary>
    public static TimeSpan Every { get; } = TimeSpan.FromMinutes(1);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            await Task.Delay(Timeout.Infinite, lifetime.ApplicationStarted).ContinueWith(_ => { }, TaskScheduler.Default);
            using var timer = new PeriodicTimer(Every);
            do
            {
                if (!setup.IsComplete)
                    continue;
                try
                {
                    var refreshed = await oauth.RefreshDueAsync(stoppingToken);
                    if (refreshed > 0)
                        logger.LogDebug("Refreshed {Count} OAuth 2 sign-in(s).", refreshed);
                }
                catch (Exception e) when (e is not OperationCanceledException)
                {
                    logger.LogError(e, "OAuth 2 sign-ins couldn't be refreshed.");
                }
            }
            while (await timer.WaitForNextTickAsync(stoppingToken));
        }
        catch (OperationCanceledException) { }
    }
}
