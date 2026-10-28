using System.Security.Claims;
using System.Text.Encodings.Web;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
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

    /// <summary>The claim holding how the user signed in: <c>password</c>, <c>ternary</c> or <c>token</c>.</summary>
    public const string MethodClaim = "gears:method";

    /// <summary>The cookie's name.</summary>
    public const string CookieName = "gears.session";

    /// <summary>Registers both schemes and the selector; every endpoint needs a signed-in user by default.</summary>
    public static IServiceCollection AddGearsAuth(this IServiceCollection services)
    {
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
                options.Cookie.SameSite = SameSiteMode.Strict;
                options.Cookie.SecurePolicy = CookieSecurePolicy.SameAsRequest;
                options.ExpireTimeSpan = TimeSpan.FromHours(12);
                options.SlidingExpiration = true;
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

    /// <summary>The signed-in user, who must be an instance admin.</summary>
    /// <exception cref="GearsException"><see cref="GearsError.Unauthorized"/> or <see cref="GearsError.Forbidden"/>.</exception>
    public static GearsUser RequireAdmin(this HttpContext context)
    {
        var user = context.CurrentUser();
        return user.IsAdmin ? user : throw new GearsException(GearsError.Forbidden, "Only instance admins can do this.");
    }

    /// <summary>A principal for <paramref name="user"/>.</summary>
    public static ClaimsPrincipal Principal(GearsUser user, string method, string scheme)
    {
        List<Claim> claims =
        [
            new(ClaimTypes.NameIdentifier, user.Id.ToString()),
            new(ClaimTypes.Email, user.Email),
            new(ClaimTypes.Name, user.Name),
            new(MethodClaim, method)
        ];
        return new ClaimsPrincipal(new ClaimsIdentity(claims, scheme));
    }

    /// <summary>Signs <paramref name="user"/> in with the cookie.</summary>
    public static Task SignInAsync(HttpContext context, GearsUser user, string method)
        => context.SignInAsync(Cookie, Principal(user, method, Cookie));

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
        if (!header.StartsWith("Bearer ", StringComparison.Ordinal))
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
