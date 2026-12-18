using System.Security.Claims;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.Extensions.Options;

namespace Ternary.Gears.Server.Auth;

/// <summary>
/// Makes every sign-in start a new session with a new id. Left alone, a sign-in from a browser
/// that already has a session writes the new ticket into that session under its old id: someone
/// who planted their own session cookie in the browser would then hold the new sign-in (session
/// fixation), and a different user would inherit the old session's row. So on the sign-in
/// endpoints the session cookie is hidden from the request, and once the sign-in succeeds the
/// old session is ended.
/// </summary>
internal sealed class FreshSessionOnSignIn(RequestDelegate next, IOptionsMonitor<CookieAuthenticationOptions> cookies, GearsTicketStore store)
{
    /// <summary>The claim the cookie handler puts the session id in (its private <c>SessionIdClaim</c>).</summary>
    private const string SessionIdClaim = "Microsoft.AspNetCore.Authentication.Cookies-SessionId";

    private static readonly string[] SignInPaths = ["/api/auth/login", "/api/setup/activate/complete", "/api/setup/offline", "/api/setup/recover"];

    public async Task InvokeAsync(HttpContext context)
    {
        if (!HttpMethods.IsPost(context.Request.Method)
            || !SignInPaths.Any(p => context.Request.Path.Equals(p, StringComparison.OrdinalIgnoreCase))
            || !context.Request.Cookies.TryGetValue(GearsAuth.CookieName, out var cookie))
        {
            await next(context);
            return;
        }

        var oldSession = cookies.Get(GearsAuth.Cookie).TicketDataFormat.Unprotect(cookie)?.Principal.FindFirstValue(SessionIdClaim);
        context.Request.Headers.Cookie = string.Join("; ", context.Request.Cookies
            .Where(c => c.Key != GearsAuth.CookieName)
            .Select(c => $"{c.Key}={Uri.EscapeDataString(c.Value)}"));
        await next(context);
        if (oldSession is not null && context.Response.StatusCode is >= 200 and < 300)
            await store.RemoveAsync(oldSession, context, CancellationToken.None);
    }
}
