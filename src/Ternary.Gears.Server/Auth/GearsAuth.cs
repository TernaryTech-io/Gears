using System.Globalization;
using System.Security.Claims;
using System.Text.Encodings.Web;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;
using Ternary.Data;
using Ternary.Gears.Records;
using Ternary.Gears.Users;

namespace Ternary.Gears.Server.Auth;

/// <summary>The authentication schemes and the current-user lookup.</summary>
public static class GearsAuth
{
    /// <summary>Picks <see cref="Token"/> for <c>Authorization: Bearer gears_…</c>, otherwise <see cref="Cookie"/>.</summary>
    public const string Default = "Gears";

    /// <summary>The Studio's sign-in cookie.</summary>
    public const string Cookie = CookieAuthenticationDefaults.AuthenticationScheme;

    /// <summary>Personal access tokens (the CLI).</summary>
    public const string Token = "GearsToken";

    /// <summary>The claim holding how the user signed in: <c>password</c> or <c>token</c>.</summary>
    public const string MethodClaim = "gears:method";

    /// <summary>The claim holding when the user signed in (Unix seconds), for the absolute timeout.</summary>
    public const string SignedInClaim = "gears:signed-in";

    /// <summary>The cookie's name.</summary>
    public const string CookieName = "gears.session";

    /// <summary>
    /// Set in <see cref="HttpContext.Items"/> when a request signs someone in, so
    /// <see cref="FreshSessionOnSignIn"/> ends the browser's old session.
    /// </summary>
    public const string SignedInItem = "gears:signed-in";

    /// <summary>The rate-limit policy of the sign-in, setup and recovery endpoints (<see cref="SignInOptions.RequestsPerMinute"/> an address).</summary>
    public const string SignInRateLimit = "sign-in";

    /// <summary>
    /// Registers both schemes and the selector, the sign-in throttle and rate limit; every endpoint
    /// needs a signed-in user by default.
    /// </summary>
    public static IServiceCollection AddGearsAuth(this IServiceCollection services, IConfiguration configuration)
    {
        services.Configure<SignInOptions>(configuration.GetSection(SignInOptions.Section));
        services.AddSingleton<SignInThrottle>();
        // Sessions on the server (AU2): the cookie carries only a session id.
        services.AddSingleton<GearsTicketStore>();
        services.AddOptions<CookieAuthenticationOptions>(Cookie)
            .PostConfigure<GearsTicketStore>((options, store) => options.SessionStore = store);
        // Identity providers (AU3): one OpenID Connect scheme each, added at runtime.
        services.AddSingleton<SsoStateCache>();
        // gears login in the browser, or with a device code (AU8).
        services.AddSingleton<CliSignIn>();
        services.AddSingleton<SecondFactorChallenges>();
        services.AddSingleton<IdentityProviderSchemes>();
        services.AddSingleton<IConfigureOptions<OpenIdConnectOptions>, ConfigureIdentityProvider>();
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IPostConfigureOptions<OpenIdConnectOptions>, OpenIdConnectPostConfigureOptions>());
        // GitHub (AU7): OAuth 2, one scheme each, added at runtime too.
        services.AddSingleton<IConfigureOptions<Microsoft.AspNetCore.Authentication.OAuth.OAuthOptions>, ConfigureGitHub>();
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IPostConfigureOptions<Microsoft.AspNetCore.Authentication.OAuth.OAuthOptions>,
            Microsoft.Extensions.DependencyInjection.OAuthPostConfigureOptions<Microsoft.AspNetCore.Authentication.OAuth.OAuthOptions,
                Microsoft.AspNetCore.Authentication.OAuth.OAuthHandler<Microsoft.AspNetCore.Authentication.OAuth.OAuthOptions>>>());
        services.AddHttpClient(IdentityProviderSchemes.HttpClientName, client => client.Timeout = TimeSpan.FromSeconds(15));
        services.AddRateLimiter(limiter =>
        {
            limiter.AddPolicy(SignInRateLimit, context =>
            {
                var perMinute = context.RequestServices.GetRequiredService<IOptions<SignInOptions>>().Value.RequestsPerMinute;
                return RateLimitPartition.GetFixedWindowLimiter(context.Connection.RemoteIpAddress?.ToString() ?? string.Empty,
                    _ => new FixedWindowRateLimiterOptions { PermitLimit = Math.Max(perMinute, 1), Window = TimeSpan.FromMinutes(1), QueueLimit = 0 });
            });
            limiter.OnRejected = (rejected, _) => new ValueTask(ErrorHandling.WriteAsync(rejected.HttpContext,
                new GearsException(GearsError.Busy, "Too many sign-in attempts from here. Wait a minute and try again.")));
        });

        // Cookie settings that come from options: the idle timeout, and Secure when Gears' public address is HTTPS.
        services.AddOptions<CookieAuthenticationOptions>(Cookie)
            .PostConfigure<IOptions<SignInOptions>, IOptions<GearsServerOptions>>((options, signIn, server) =>
            {
                options.ExpireTimeSpan = signIn.Value.IdleTimeout;
                if (server.Value.PublicUrl is { } url && url.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
                    options.Cookie.SecurePolicy = CookieSecurePolicy.Always;
            });

        services.AddAuthentication(Default)
            .AddPolicyScheme(Default, "Cookie or access token", options =>
                options.ForwardDefaultSelector = context =>
                    context.Request.Headers.Authorization.ToString().StartsWith("Bearer " + AccessTokenService.TokenPrefix, StringComparison.Ordinal)
                        ? Token
                        : Cookie)
            .AddCookie(Cookie, options =>
            {
                options.Cookie.Name = CookieName;
                options.Cookie.HttpOnly = true;
                // Lax, not Strict: after an identity provider sends someone back (a cross-site
                // navigation), a Strict cookie isn't sent, and they'd look signed out. Lax still
                // keeps it off cross-site POSTs, and the API takes only JSON.
                options.Cookie.SameSite = SameSiteMode.Lax;
                options.Cookie.SecurePolicy = CookieSecurePolicy.SameAsRequest;
                options.SlidingExpiration = true;
                options.Events.OnValidatePrincipal = RejectPastAbsoluteTimeout;
                // An API answers with problem details, not redirects to a login page.
                options.Events.OnRedirectToLogin = context => ErrorHandling.WriteAsync(context.HttpContext, new GearsException(GearsError.Unauthorized, "Sign in first."));
                options.Events.OnRedirectToAccessDenied = context => ErrorHandling.WriteAsync(context.HttpContext, new GearsException(GearsError.Forbidden, "You don't have access to this."));
            })
            .AddScheme<AuthenticationSchemeOptions, AccessTokenHandler>(Token, null);

        // Admin rights are checked against the stored user on each request (RequireAdmin), not a
        // role baked into the cookie, so demoting an admin takes effect immediately.
        services.AddAuthorizationBuilder()
            .SetDefaultPolicy(new Microsoft.AspNetCore.Authorization.AuthorizationPolicyBuilder(Default).RequireAuthenticatedUser().Build());
        return services;
    }

    /// <summary>
    /// Ends a cookie session <see cref="SignInOptions.AbsoluteTimeout"/> after its sign-in, however
    /// active. A cookie from before the claim existed has no sign-in time and ends too.
    /// </summary>
    private static async Task RejectPastAbsoluteTimeout(CookieValidatePrincipalContext context)
    {
        var limit = context.HttpContext.RequestServices.GetRequiredService<IOptions<SignInOptions>>().Value.AbsoluteTimeout;
        var now = context.HttpContext.RequestServices.GetRequiredService<TimeProvider>().GetUtcNow();
        var claim = context.Principal?.FindFirstValue(SignedInClaim);
        if (long.TryParse(claim, NumberStyles.Integer, CultureInfo.InvariantCulture, out var seconds)
            && now - DateTimeOffset.FromUnixTimeSeconds(seconds) < limit)
            return;
        context.RejectPrincipal();
        await context.HttpContext.SignOutAsync(Cookie);
    }

    /// <summary>The signed-in user, who must be an instance admin.</summary>
    /// <exception cref="GearsException"><see cref="GearsError.Unauthorized"/> or <see cref="GearsError.Forbidden"/>.</exception>
    public static GearsUser RequireAdmin(this HttpContext context)
    {
        var user = context.CurrentUser();
        return user.IsAdmin ? user : throw new GearsException(GearsError.Forbidden, "Only instance admins can do this.");
    }

    /// <summary>A principal for <paramref name="user"/>.</summary>
    public static ClaimsPrincipal Principal(GearsUser user, string method, string scheme, DateTimeOffset? signedIn = null)
    {
        List<Claim> claims =
        [
            new(ClaimTypes.NameIdentifier, user.Id.ToString()),
            new(ClaimTypes.Email, user.Email),
            new(ClaimTypes.Name, user.Name),
            new(MethodClaim, method)
        ];
        if (signedIn is { } at)
            claims.Add(new(SignedInClaim, at.ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture)));
        return new ClaimsPrincipal(new ClaimsIdentity(claims, scheme));
    }

    /// <summary>
    /// Signs <paramref name="user"/> in with the cookie, notes the sign-in on the user, and logs it
    /// (<see cref="SignInLog"/>).
    /// </summary>
    /// <param name="context">The request.</param>
    /// <param name="user">Who signed in.</param>
    /// <param name="method">How: <c>password</c>, <c>setup</c>, <c>recovery</c> or <c>sso</c>.</param>
    /// <param name="claims">More claims for the session, such as the identity provider's.</param>
    /// <param name="provider">The identity provider's id, for the log.</param>
    /// <param name="detail">More for the log.</param>
    public static async Task SignInAsync(HttpContext context, GearsUser user, string method, IEnumerable<Claim>? claims = null, string? provider = null, string? detail = null)
    {
        var services = context.RequestServices;
        var now = services.GetRequiredService<TimeProvider>().GetUtcNow();
        var principal = Principal(user, method, Cookie, now);
        if (claims is not null)
            ((ClaimsIdentity)principal.Identity!).AddClaims(claims);
        await context.SignInAsync(Cookie, principal);
        context.Items[SignedInItem] = true;
        services.GetRequiredService<UserService>().SignedIn(user, now.UtcDateTime);
        services.GetRequiredService<SignInLog>().Record(user, null, method, SignInOutcome.Success, context.ClientIp(), context.UserAgent(), provider, detail);
    }

    /// <summary>The id of the session this request belongs to, or <see langword="null"/> (a token, or nobody signed in).</summary>
    public static Key? CurrentSessionId(this HttpContext context)
        => context.User.FindFirstValue(GearsTicketStore.SessionClaim) is { } value && Key.TryParse(value, out var id) ? id : null;

    /// <summary>The client's address, as Gears sees it (through trusted proxies).</summary>
    public static string? ClientIp(this HttpContext context) => context.Connection.RemoteIpAddress?.ToString();

    /// <summary>The browser's user agent.</summary>
    public static string? UserAgent(this HttpContext context)
        => context.Request.Headers.UserAgent.ToString() is { Length: > 0 } agent ? agent : null;

    /// <summary>
    /// The signed-in user, freshly loaded so a disabled user or a changed admin flag takes effect
    /// immediately.
    /// </summary>
    /// <exception cref="GearsException"><see cref="GearsError.Unauthorized"/>.</exception>
    public static GearsUser CurrentUser(this HttpContext context)
    {
        if (context.Items[typeof(GearsUser)] is GearsUser cached)
            return cached;
        var id = context.User.FindFirstValue(ClaimTypes.NameIdentifier);
        if (id is null || !Key.TryParse(id, out var key))
            throw new GearsException(GearsError.Unauthorized, "Sign in first.");
        GearsUser user;
        try
        {
            user = context.RequestServices.GetRequiredService<UserService>().Get(key);
        }
        catch (GearsException)
        {
            throw new GearsException(GearsError.Unauthorized, "Sign in first.");
        }
        if (user.Disabled)
            throw new GearsException(GearsError.Unauthorized, "This account is disabled.");
        context.Items[typeof(GearsUser)] = user;
        return user;
    }
}

/// <summary>Authenticates <c>Authorization: Bearer gears_…</c> personal access tokens.</summary>
public sealed class AccessTokenHandler(
    IOptionsMonitor<AuthenticationSchemeOptions> options,
    ILoggerFactory logger,
    UrlEncoder encoder,
    AccessTokenService tokens,
    UserService users)
    : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
{
    protected override Task<AuthenticateResult> HandleAuthenticateAsync()
    {
        var header = Request.Headers.Authorization.ToString();
        // SCIM's bearer tokens are identity providers', which its endpoints check themselves (AU9).
        if (!header.StartsWith("Bearer ", StringComparison.Ordinal) || Request.Path.StartsWithSegments(Endpoints.ScimEndpoints.BasePath))
            return Task.FromResult(AuthenticateResult.NoResult());
        var record = tokens.Validate(header["Bearer ".Length..].Trim());
        if (record is null)
            return Task.FromResult(AuthenticateResult.Fail("The access token is invalid or expired."));
        GearsUser user;
        try
        {
            user = users.Get(record.UserId);
        }
        catch (GearsException)
        {
            return Task.FromResult(AuthenticateResult.Fail("The access token's user no longer exists."));
        }
        if (user.Disabled)
            return Task.FromResult(AuthenticateResult.Fail("The access token's user is disabled."));
        var principal = GearsAuth.Principal(user, "token", Scheme.Name);
        return Task.FromResult(AuthenticateResult.Success(new AuthenticationTicket(principal, Scheme.Name)));
    }

    protected override Task HandleChallengeAsync(AuthenticationProperties properties)
        => ErrorHandling.WriteAsync(Context, new GearsException(GearsError.Unauthorized, "The access token is invalid or expired."));

    protected override Task HandleForbiddenAsync(AuthenticationProperties properties)
        => ErrorHandling.WriteAsync(Context, new GearsException(GearsError.Forbidden, "You don't have access to this."));
}
