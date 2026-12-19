using System.Text.Json.Serialization;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.AspNetCore.Http.Json;
using Ternary.Gears.Data;
using Ternary.Gears.Licensing;
using Ternary.Gears.Server.Auth;
using Ternary.Gears.Server.Endpoints;
using Ternary.Gears.Setup;

namespace Ternary.Gears.Server;

/// <summary>Server settings, section <c>Gears</c>.</summary>
public sealed class GearsServerOptions
{
    /// <summary>The configuration section.</summary>
    public const string Section = "Gears";

    /// <summary>Where the server keeps its files (Data Protection keys; the default SQLite database and dev key live here too).</summary>
    public string DataPath { get; set; } = "data";

    /// <summary>
    /// The address people reach Gears at (<c>https://gears.example.com</c>), when a proxy hides it:
    /// OAuth 2 sign-in sends people back to it. Unset, the address of each request is used. When
    /// it's HTTPS, every request counts as HTTPS (a proxy in front ends TLS), the sign-in cookie
    /// is always Secure, and responses carry HSTS.
    /// </summary>
    public string? PublicUrl { get; set; }

    /// <summary>
    /// Where the Studio is, when this server isn't what serves it: <c>npm run dev</c>'s
    /// <c>http://localhost:5173</c> in Development. <c>gears login</c> opens its approval pages
    /// there (AU8). Unset, the Studio is at the public address.
    /// </summary>
    public string? StudioUrl { get; set; }

    /// <summary>
    /// The reverse proxies whose <c>X-Forwarded-For</c> and <c>X-Forwarded-Proto</c> Gears trusts:
    /// addresses (<c>10.0.0.5</c>) or networks (<c>172.16.0.0/12</c>, Docker's default range).
    /// Without them, the client's address is the proxy's, so the sign-in rate limit and log see
    /// one address for everyone. Loopback is always trusted.
    /// </summary>
    public string[] TrustedProxies { get; set; } = [];
}

/// <summary>Builds the Gears server.</summary>
public static class GearsServer
{
    /// <summary>Registers Gears, sign-in, licensing check-ins and JSON settings.</summary>
    public static WebApplicationBuilder AddGearsServer(this WebApplicationBuilder builder)
    {
        var services = builder.Services;
        var options = builder.Configuration.GetSection(GearsServerOptions.Section).Get<GearsServerOptions>() ?? new GearsServerOptions();
        services.Configure<GearsServerOptions>(builder.Configuration.GetSection(GearsServerOptions.Section));

        // The connectors shipped with Gears, before anything reads the standard node types.
        Ternary.Gears.Connectors.ShippedConnectors.Add(typeof(Ternary.Gears.Connectors.S3.S3Connector).Assembly);
        Ternary.Gears.Connectors.ShippedConnectors.Add(typeof(Ternary.Gears.Connectors.Smb.SmbConnector).Assembly);
        Ternary.Gears.Connectors.ShippedConnectors.Add(typeof(Ternary.Gears.Connectors.Sftp.SftpConnector).Assembly);
        Ternary.Gears.Connectors.ShippedConnectors.Add(typeof(Ternary.Gears.Connectors.WebDav.WebDavConnector).Assembly);
        services.AddGearsCore(builder.Configuration);
        services.AddSingleton<Workspaces.ISecretProtector, DataProtectionSecretProtector>();
        // Workspace folders default to the data folder.
        services.PostConfigure<Workspaces.WorkspaceOptions>(workspaces =>
        {
            var section = builder.Configuration.GetSection(Workspaces.WorkspaceOptions.Section);
            if (section[nameof(Workspaces.WorkspaceOptions.RepositoriesPath)] is null)
                workspaces.RepositoriesPath = Path.Combine(options.DataPath, "repos");
            if (section[nameof(Workspaces.WorkspaceOptions.EnvironmentsPath)] is null)
                workspaces.EnvironmentsPath = Path.Combine(options.DataPath, "environments");
            if (section[nameof(Workspaces.WorkspaceOptions.DeploymentsPath)] is null)
                workspaces.DeploymentsPath = Path.Combine(options.DataPath, "deployments");
            if (section[nameof(Workspaces.WorkspaceOptions.HostsPath)] is null)
                workspaces.HostsPath = Path.Combine(options.DataPath, "hosts");
            if (section[nameof(Workspaces.WorkspaceOptions.WorkersPath)] is null)
                workspaces.WorkersPath = Path.Combine(options.DataPath, "workers");
            if (section[nameof(Workspaces.WorkspaceOptions.ConnectorsPath)] is null)
                workspaces.ConnectorsPath = Path.Combine(options.DataPath, "connectors");
        });
        services.AddGearsAuth(builder.Configuration);
        services.Configure<ForwardedHeadersOptions>(forwarded =>
        {
            forwarded.ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto;
            foreach (var proxy in options.TrustedProxies.Where(p => !string.IsNullOrWhiteSpace(p)).Select(p => p.Trim()))
            {
                if (proxy.Contains('/'))
                    forwarded.KnownIPNetworks.Add(System.Net.IPNetwork.Parse(proxy));
                else
                    forwarded.KnownProxies.Add(System.Net.IPAddress.Parse(proxy));
            }
        });
        services.AddHostedService<CheckInService>();
        services.AddHostedService<SignInCleanupService>();
        services.AddHostedService<AppResumeService>();
        services.AddHostedService<ViewCleanupService>();
        services.AddHostedService<ScheduleService>();
        services.AddHostedService<FileEventService>();
        services.AddHostedService<StorageCleanupService>();
        services.AddHostedService<OAuth2RefreshService>();
        services.AddHttpForwarder();
        services.AddProblemDetails();
        services.Configure<JsonOptions>(json =>
        {
            json.SerializerOptions.Converters.Add(new JsonStringEnumConverter());
            // Query filters are polymorphic ("kind"); clients needn't write it first.
            json.SerializerOptions.AllowOutOfOrderMetadataProperties = true;
        });

        // Keys for the sign-in cookie: kept on disk so sessions survive restarts.
        services.AddDataProtection()
            .SetApplicationName("Ternary.Gears")
            .PersistKeysToFileSystem(new DirectoryInfo(Path.Combine(options.DataPath, "keys")));
        return builder;
    }

    /// <summary>
    /// The <c>reset-admin</c> command: gives the admin with <paramref name="email"/> a temporary
    /// password, enables them and makes them a break-glass admin, and logs it.
    /// </summary>
    /// <returns>The exit code: 0, or 1 when no admin has the email.</returns>
    public static int ResetAdmin(IServiceProvider services, string email, TextWriter output, TextWriter error)
    {
        services.GetRequiredService<GearsDatabaseBuilder>().EnsureCreated();
        try
        {
            var (admin, temporary) = services.GetRequiredService<Users.UserService>().ResetFromServer(email);
            services.GetRequiredService<Users.SignInLog>().Record(admin, null, "server", Records.SignInOutcome.PasswordReset);
            output.WriteLine($"Temporary password for {admin.Email}: {temporary}");
            output.WriteLine("They must change it when they sign in. Their sessions have been ended.");
            return 0;
        }
        catch (GearsException ex)
        {
            error.WriteLine(ex.Message);
            return 1;
        }
    }

    /// <summary>Creates the Gears database, then maps the API and the Studio.</summary>
    public static WebApplication UseGearsServer(this WebApplication app)
    {
        app.Services.GetRequiredService<GearsDatabaseBuilder>().EnsureCreated();
        var server = app.Services.GetRequiredService<Microsoft.Extensions.Options.IOptions<GearsServerOptions>>().Value;
        // Each enabled identity provider becomes a sign-in scheme (AU3), and follows its changes.
        app.Services.GetRequiredService<IdentityProviderSchemes>().Sync();
        // Groups on the server (AU12): per-environment groups and the mappings to them convert once.
        if (app.Services.GetRequiredService<Users.GroupMigration>().Run() is { Any: true } converted)
            app.Logger.LogWarning("Groups are now the server's: {Groups} environment group(s), {Mappings} provider mapping(s) and {Memberships} provider-given project role(s) were converted. See Administration › Users › Groups.",
                converted.Groups, converted.Mappings, converted.Memberships);
        if (app.Services.GetRequiredService<Users.UserService>().EnsureBreakGlass() is > 0 and var marked)
            app.Logger.LogWarning("{Count} admin(s) with a password became break-glass admins, who always sign in with a password. Change it on the Users page.", marked);

        // Behind a reverse proxy: the client's address and scheme from trusted proxies, and HTTPS
        // when the public address is (the proxy ends TLS, so Gears itself sees HTTP).
        app.UseForwardedHeaders();
        var publicHttps = Uri.TryCreate(server.PublicUrl, UriKind.Absolute, out var publicUri) && publicUri.Scheme == Uri.UriSchemeHttps;
        if (publicHttps)
        {
            app.Use((context, next) =>
            {
                context.Request.Scheme = Uri.UriSchemeHttps;
                return next(context);
            });
            app.UseHsts();
        }

        // Made now, so it hears every environment move to a commit and builds its API documentation.
        app.Services.GetRequiredService<Ternary.Gears.ApiDocs.ApiDocsService>();

        app.UseExceptionHandler(error => error.Run(ErrorHandling.WriteProblemAsync));
        app.UseStatusCodePages();
        // The pages that approve the CLI (AU8) are never shown in another site's frame, where a
        // click on Allow could be stolen (the pages check too, for a copy the service worker serves).
        app.Use((context, next) =>
        {
            if (context.Request.Path.StartsWithSegments("/cli", StringComparison.OrdinalIgnoreCase))
            {
                context.Response.Headers.XFrameOptions = "DENY";
                context.Response.Headers.ContentSecurityPolicy = "frame-ancestors 'none'";
            }
            return next(context);
        });
        app.UseDefaultFiles();
        // The Studio as an installable app: its manifest, and its service worker, which is never cached
        // (a browser checks it for updates; a stale one would stay in charge).
        var types = new Microsoft.AspNetCore.StaticFiles.FileExtensionContentTypeProvider();
        types.Mappings[".webmanifest"] = "application/manifest+json";
        var files = new StaticFileOptions
        {
            ContentTypeProvider = types,
            OnPrepareResponse = file =>
            {
                if (file.File.Name is "sw.js" or "manifest.webmanifest" or "index.html" or "offline.html")
                    file.Context.Response.Headers.CacheControl = "no-cache";
            }
        };
        app.UseStaticFiles(files);
        app.UseMiddleware<FreshSessionOnSignIn>();
        app.UseAuthentication();
        app.UseRateLimiter();
        app.UseMiddleware<SetupGate>();
        app.UseAuthorization();
        app.UseMiddleware<PasswordChangeGate>();

        var api = app.MapGroup("/api");
        api.MapSetupEndpoints();
        api.MapAuthEndpoints();
        api.MapSsoEndpoints();
        api.MapUserEndpoints();
        api.MapGroupEndpoints();
        api.MapTokenEndpoints();
        api.MapCliEndpoints();
        api.MapProjectEndpoints();
        api.MapModelEndpoints();
        api.MapRepositoryEndpoints();
        api.MapQueryEndpoints();
        api.MapHostingEndpoints();
        api.MapWorkerEndpoints();
        api.MapPipelineEndpoints();
        api.MapWorkflowEndpoints();
        api.MapRuntimeEndpoints();
        api.MapAppBuilderEndpoints();
        api.MapApiBuilderEndpoints();
        api.MapApiDocsEndpoints();
        api.MapConverterEndpoints();
        api.MapFileCategoryEndpoints();
        api.MapPageEndpoints();
        api.MapDataSourceEndpoints();
        api.MapFileEndpoints();
        api.MapFileShareEndpoints();
        api.MapVaultEndpoints();
        api.MapConnectorEndpoints();
        api.MapInstalledConnectorEndpoints();
        api.MapOAuth2Callback();
        api.MapStorageEndpoints();
        api.MapMailEndpoints();
        api.MapSharingEndpoints();
        api.MapAiEndpoints();
        api.MapLicenseEndpoints();
        api.MapFallback(() => Results.Problem(statusCode: StatusCodes.Status404NotFound, title: "No such API endpoint."));

        // Provisioning by identity providers (AU9), with their own tokens.
        app.MapScimEndpoints();

        // The projects' apps, through the role-checking proxy.
        app.MapAppProxy();

        // Published API documentation, for anyone.
        app.MapPublicApiDocs();
        app.MapWebHookEndpoints();

        // Everything else is the Studio (a single-page app).
        app.MapFallbackToFile("index.html", files);

        app.Lifetime.ApplicationStarted.Register(() =>
        {
            var address = app.Services.GetService<IServer>()?.Features.Get<IServerAddressesFeature>()?.Addresses.FirstOrDefault();
            app.Services.GetRequiredService<SetupService>().AnnounceIfNeeded(server.PublicUrl is { Length: > 0 } configured ? configured : address);
        });
        return app;
    }
}

/// <summary>Until setup has run, only the setup endpoints (and the Studio) answer.</summary>
internal sealed class SetupGate(RequestDelegate next, SetupService setup)
{
    public async Task InvokeAsync(HttpContext context)
    {
        var path = context.Request.Path;
        if ((path.StartsWithSegments("/api") || path.StartsWithSegments("/apps")) && !path.StartsWithSegments("/api/setup") && !setup.IsComplete)
        {
            await ErrorHandling.WriteAsync(context, new GearsException(GearsError.SetupRequired, "Gears isn't set up yet. Open the setup link from the server's log."));
            return;
        }
        await next(context);
    }
}

/// <summary>
/// A user with a temporary password can only change it, sign out, see who they are, or sign in
/// again (as themselves or someone else: a sign-in must never be refused for the cookie it replaces).
/// Then a break-glass admin this instance requires a second factor of, who has none, can only set
/// one up (AU10).
/// </summary>
internal sealed class PasswordChangeGate(RequestDelegate next)
{
    private static readonly string[] Allowed = ["/api/auth/me", "/api/auth/password", "/api/auth/logout", "/api/auth/login", "/api/setup"];

    public async Task InvokeAsync(HttpContext context)
    {
        var path = context.Request.Path;
        if (context.User.Identity?.IsAuthenticated == true
            && (path.StartsWithSegments("/api") || path.StartsWithSegments("/apps"))
            && !Allowed.Any(a => path.StartsWithSegments(a)))
        {
            try
            {
                var user = context.CurrentUser();
                if (user.MustChangePassword)
                {
                    await ErrorHandling.WriteAsync(context, new GearsException(GearsError.Forbidden, "Change your temporary password first."), "password_change_required");
                    return;
                }
                if (!path.StartsWithSegments("/api/auth/second-factor") && context.RequestServices.GetRequiredService<Users.UserService>().MustSetUpSecondFactor(user))
                {
                    await ErrorHandling.WriteAsync(context, new GearsException(GearsError.Forbidden,
                        "Set up a second factor first: break-glass admins need one here."), "second_factor_setup_required");
                    return;
                }
            }
            catch (GearsException)
            {
                // A stale cookie for a deleted or disabled user: let the endpoint answer 401.
            }
        }
        await next(context);
    }
}

/// <summary>
/// Hourly: deletes ended sessions (past their absolute expiry, or idle too long) and sign-in
/// events older than <see cref="Users.SignInLog.Retention"/>.
/// </summary>
internal sealed class SignInCleanupService(Users.SignInLog log, Users.SessionService sessions,
    Microsoft.Extensions.Options.IOptionsMonitor<SignInOptions> options, ILogger<SignInCleanupService> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            await Task.Delay(TimeSpan.FromMinutes(1), stoppingToken);
            while (!stoppingToken.IsCancellationRequested)
            {
                try
                {
                    sessions.Prune(options.CurrentValue.IdleTimeout);
                    log.Prune();
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    logger.LogWarning(ex, "Ended sessions or old sign-in events couldn't be deleted.");
                }
                await Task.Delay(TimeSpan.FromHours(1), stoppingToken);
            }
        }
        catch (OperationCanceledException)
        {
            // Stopping.
        }
    }
}

/// <summary>Checks in with the Ternary platform on <see cref="LicensingOptions.CheckInInterval"/>.</summary>
internal sealed class CheckInService(LicenseService licenses, SetupService setup, Microsoft.Extensions.Options.IOptions<LicensingOptions> options, ILogger<CheckInService> logger)
    : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        // Give the server a moment to start; then check in when due, and on every interval.
        try
        {
            await Task.Delay(TimeSpan.FromSeconds(30), stoppingToken);
            while (!stoppingToken.IsCancellationRequested)
            {
                if (setup.IsComplete && IsDue())
                    await licenses.CheckInAsync(token: stoppingToken);
                await Task.Delay(TimeSpan.FromHours(1), stoppingToken);
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "The license check-in loop stopped.");
        }
    }

    private bool IsDue()
        => licenses.Instance()?.LastCheckIn is not { } last
           || DateTime.UtcNow - DateTime.SpecifyKind(last, DateTimeKind.Utc) >= options.Value.CheckInInterval;
}
