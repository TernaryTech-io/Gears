using System.Security.Claims;
using System.Text.Encodings.Web;
using Microsoft.AspNetCore.Authentication;
using Microsoft.Extensions.Options;

[assembly: HostingStartup(typeof(GearsApp.Api.GearsHost))]

namespace GearsApp.Api;

/// <summary>
/// Runs when Gears hosts this app (it's loaded as a hosting startup, so <c>Program.cs</c> doesn't
/// call it). Gears starts the app on a local port with <c>Gears:HostKey</c> set, and its proxy
/// adds the key to every request it forwards:
/// <list type="bullet">
/// <item>Requests without the key are refused, so users only reach the app through Gears, which
/// checks their project role.</item>
/// <item>The proxy says who's asking (<c>X-Gears-User</c>, <c>X-Gears-Role</c>) and their User
/// Groups in this environment (<c>X-Gears-Groups</c>); that becomes the request's user, so
/// <c>[Authorize]</c> endpoints work, and the groups are <see cref="GroupClaim"/> claims:
/// <c>User.HasClaim(GearsHost.GroupClaim, "Finance")</c>.</item>
/// </list>
/// Without the setting (running the app yourself), nothing changes.
/// </summary>
/// <remarks>Gears owns this file: it's brought up to the current template when the model is saved.</remarks>
internal sealed class GearsHost : IHostingStartup
{
    public const string KeyHeader = "X-Gears-Host-Key";
    public const string Scheme = "Gears";
    /// <summary>The claim type of a caller's User Groups, one claim a group, by name.</summary>
    public const string GroupClaim = "groups";

    public void Configure(IWebHostBuilder builder)
        => builder.ConfigureServices((context, services) =>
        {
            var key = context.Configuration["Gears:HostKey"];
            if (string.IsNullOrEmpty(key))
                return;
            services.AddSingleton<IStartupFilter>(new KeyFilter(key));
            // Registering these makes the app add the authentication and authorization middleware.
            services.AddAuthentication(Scheme).AddScheme<AuthenticationSchemeOptions, ProxyUser>(Scheme, null);
            services.AddAuthorization();
        });

    private sealed class KeyFilter(string key) : IStartupFilter
    {
        public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next)
            => app =>
            {
                app.Use(async (context, nextMiddleware) =>
                {
                    if (context.Request.Headers[KeyHeader] != key)
                    {
                        context.Response.StatusCode = StatusCodes.Status403Forbidden;
                        return;
                    }
                    context.Request.Headers.Remove(KeyHeader);
                    await nextMiddleware(context);
                });
                next(app);
            };
    }

    /// <summary>
    /// The Gears user the proxy forwarded, with their project role and groups (each name
    /// URL-encoded, separated by commas).
    /// </summary>
    private sealed class ProxyUser(IOptionsMonitor<AuthenticationSchemeOptions> options, ILoggerFactory logger, UrlEncoder encoder)
        : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
    {
        protected override Task<AuthenticateResult> HandleAuthenticateAsync()
        {
            var user = Request.Headers["X-Gears-User"].ToString();
            if (user.Length == 0)
                return Task.FromResult(AuthenticateResult.NoResult());
            var identity = new ClaimsIdentity([
                new Claim(ClaimTypes.NameIdentifier, user),
                new Claim(ClaimTypes.Role, Request.Headers["X-Gears-Role"].ToString()),
                .. Request.Headers["X-Gears-Groups"].ToString().Split(',', StringSplitOptions.RemoveEmptyEntries)
                    .Select(group => new Claim(GroupClaim, Uri.UnescapeDataString(group)))
            ], Scheme.Name);
            return Task.FromResult(AuthenticateResult.Success(new AuthenticationTicket(new ClaimsPrincipal(identity), Scheme.Name)));
        }
    }
}
