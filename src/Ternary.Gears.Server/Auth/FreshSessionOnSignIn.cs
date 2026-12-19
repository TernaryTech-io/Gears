using System.Security.Claims;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.Extensions.Options;

namespace Ternary.Gears.Server.Auth;

/// <summary>
/// Makes every sign-in start a new session with a new id. Left alone, a sign-in from a browser
/// that already has a session writes the new ticket into that session under its old id: someone
/// who planted their own session cookie in the browser would then hold the new sign-in (session
/// fixation), and a different user would inherit the old session's row. So on the sign-in
/// endpoints, and identity providers' callbacks, the session cookie is hidden from the request,
/// and once someone is signed in (<see cref="GearsAuth.SignedInItem"/>) the old session is ended.
/// A callback that only links a provider signs nobody in, so the session stays.
/// </summary>
internal sealed class FreshSessionOnSignIn(RequestDelegate next, IOptionsMonitor<CookieAuthenticationOptions> cookies, GearsTicketStore store)
{
    /// <summary>The claim the cookie handler puts the session id in (its private <c>SessionIdClaim</c>).</summary>
    private const string SessionIdClaim = "Microsoft.AspNetCore.Authentication.Cookies-SessionId";

    private static readonly string[] SignInPaths = ["/api/auth/login", "/api/auth/login/second-factor", "/api/setup/activate/complete", "/api/setup/offline", "/api/setup/recover"];

    public async Task InvokeAsync(HttpContext context)
    {
        if (!IsSignIn(context.Request) || !context.Request.Cookies.TryGetValue(GearsAuth.CookieName, out var cookie))
        {
            await next(context);
            return;
        }

        var oldSession = cookies.Get(GearsAuth.Cookie).TicketDataFormat.Unprotect(cookie)?.Principal.FindFirstValue(SessionIdClaim);
        context.Request.Headers.Cookie = string.Join("; ", context.Request.Cookies
            .Where(c => c.Key != GearsAuth.CookieName)
            .Select(c => $"{c.Key}={Uri.EscapeDataString(c.Value)}"));
        await next(context);
        if (oldSession is not null && context.Items.ContainsKey(GearsAuth.SignedInItem))
            await store.RemoveAsync(oldSession, context, CancellationToken.None);
    }

    /// <summary>A sign-in endpoint (POST), an identity provider's callback (<c>/api/auth/sso/{slug}/callback</c>, by POST or GET), or a SAML provider's assertion consumer service (<c>…/acs</c>, by POST).</summary>
    private static bool IsSignIn(HttpRequest request)
    {
        if (HttpMethods.IsPost(request.Method) && SignInPaths.Any(p => request.Path.Equals(p, StringComparison.OrdinalIgnoreCase)))
            return true;
        var segments = (request.Path.Value ?? string.Empty).ToLowerInvariant().Split('/', StringSplitOptions.RemoveEmptyEntries);
        return ((HttpMethods.IsPost(request.Method) || HttpMethods.IsGet(request.Method)) && segments is ["api", "auth", "sso", _, "callback"])
            || (HttpMethods.IsPost(request.Method) && segments is ["api", "auth", "sso", _, "acs"]);
    }
}
