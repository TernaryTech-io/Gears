using System.Text.Json.Serialization;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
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
    /// OAuth 2 sign-in sends people back to it. Unset, the address of each request is used.
    /// </summary>
    public string? PublicUrl { get; set; }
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
        services.AddGearsAuth();
        services.AddSingleton<TernarySignIn>();
        services.AddHostedService<CheckInService>();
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

    /// <summary>Creates the Gears database, then maps the API and the Studio.</summary>
    public static WebApplication UseGearsServer(this WebApplication app)
    {
        app.Services.GetRequiredService<GearsDatabaseBuilder>().EnsureCreated();
        // Made now, so it hears every environment move to a commit and builds its API documentation.
        app.Services.GetRequiredService<Ternary.Gears.ApiDocs.ApiDocsService>();

        app.UseExceptionHandler(error => error.Run(ErrorHandling.WriteProblemAsync));
        app.UseStatusCodePages();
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
        app.UseAuthentication();
        app.UseMiddleware<SetupGate>();
        app.UseAuthorization();
        app.UseMiddleware<PasswordChangeGate>();

        var api = app.MapGroup("/api");
        api.MapSetupEndpoints();
        api.MapAuthEndpoints();
        api.MapUserEndpoints();
        api.MapTokenEndpoints();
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
            app.Services.GetRequiredService<SetupService>().AnnounceIfNeeded(address);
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
/// </summary>
internal sealed class PasswordChangeGate(RequestDelegate next)
{
    private static readonly string[] Allowed = ["/api/auth/me", "/api/auth/password", "/api/auth/logout", "/api/auth/login", "/api/auth/ternary", "/api/setup"];

    public async Task InvokeAsync(HttpContext context)
    {
        var path = context.Request.Path;
        if (context.User.Identity?.IsAuthenticated == true
            && (path.StartsWithSegments("/api") || path.StartsWithSegments("/apps"))
            && !Allowed.Any(a => path.StartsWithSegments(a)))
        {
            try
            {
                if (context.CurrentUser().MustChangePassword)
                {
                    await ErrorHandling.WriteAsync(context, new GearsException(GearsError.Forbidden, "Change your temporary password first."), "password_change_required");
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
