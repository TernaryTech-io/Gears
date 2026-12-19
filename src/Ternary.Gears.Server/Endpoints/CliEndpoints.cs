using System.Security.Claims;
using Microsoft.AspNetCore.Mvc;
using Ternary.Gears.Records;
using Ternary.Gears.Server.Auth;
using Ternary.Gears.Users;

namespace Ternary.Gears.Server.Endpoints;

/// <summary>The Studio's approval of a <c>gears login</c> in the browser.</summary>
/// <param name="RedirectUri">The CLI's loopback address.</param>
/// <param name="CodeChallenge">The CLI's PKCE challenge.</param>
/// <param name="CodeChallengeMethod">Its method: S256.</param>
/// <param name="State">The CLI's state, sent back with the code.</param>
/// <param name="Name">The token's name: the CLI's machine.</param>
/// <param name="Deny">Refuse it: the CLI is told <c>access_denied</c>.</param>
public sealed record CliAuthorizeRequest(string RedirectUri, string CodeChallenge, string? CodeChallengeMethod, string? State, string? Name, bool Deny = false);

/// <summary>A device sign-in's start: what the CLI asks for.</summary>
public sealed record CliDeviceRequest(string? Name);

/// <summary>The Studio's decision on a device code.</summary>
public sealed record CliDeviceDecision(string UserCode, bool Deny = false);

/// <summary>What the CLI trades for a token: a browser code with its PKCE verifier and address, or a device code.</summary>
public sealed record CliTokenRequest(string? Code, string? CodeVerifier, string? RedirectUri, string? DeviceCode);

/// <summary>A device sign-in, as the CLI is told of it.</summary>
public sealed record CliDeviceDto(string DeviceCode, string UserCode, string VerificationUri, string VerificationUriComplete, int Interval, int ExpiresIn);

/// <summary>Where the CLI sends people to approve it: the Studio's pages.</summary>
public sealed record CliPagesDto(string AuthorizeUrl, string DeviceUrl);

/// <summary>The token the CLI gets, and whose it is.</summary>
public sealed record CliTokenDto(string Token, string Email, string Name, DateTime? Expires);

internal static class CliEndpoints
{
    /// <summary>
    /// <c>/api/cli</c>: <c>gears login</c> in the browser or with a device code (Authentication
    /// plan, AU8). Approving needs a Studio session, not an access token: a token can't make
    /// more tokens.
    /// </summary>
    public static RouteGroupBuilder MapCliEndpoints(this RouteGroupBuilder api)
    {
        var cli = api.MapGroup("/cli");

        // Where the Studio's approval pages are: in Development, Vite's server, not this one.
        cli.MapGet("", (HttpContext context) =>
            Results.Ok(new CliPagesDto($"{StudioBase(context)}/cli/authorize", $"{StudioBase(context)}/cli/device"))).AllowAnonymous();

        cli.MapPost("/authorize", (CliAuthorizeRequest request, CliSignIn signIn, HttpContext context) =>
        {
            var user = StudioUser(context);
            if (!CliSignIn.IsLoopback(request.RedirectUri))
                throw new GearsException(GearsError.Validation, "The CLI's address must be http on this machine (127.0.0.1, [::1] or localhost) with a port.");
            var state = string.IsNullOrEmpty(request.State) ? "" : $"&state={Uri.EscapeDataString(request.State)}";
            if (request.Deny)
                return Results.Ok(new { redirect = $"{request.RedirectUri}?error=access_denied{state}" });
            var code = signIn.Authorize(user.Id, request.RedirectUri, request.CodeChallenge, request.CodeChallengeMethod, request.Name);
            return Results.Ok(new { redirect = $"{request.RedirectUri}?code={Uri.EscapeDataString(code)}{state}" });
        }).RequireAuthorization();

        cli.MapPost("/device", (CliDeviceRequest? request, CliSignIn signIn, HttpContext context) =>
        {
            var start = signIn.StartDevice(request?.Name);
            var page = $"{StudioBase(context)}/cli/device";
            context.Response.Headers.CacheControl = "no-store";
            return Results.Ok(new CliDeviceDto(start.DeviceCode, start.UserCode, page,
                $"{page}?code={Uri.EscapeDataString(start.UserCode)}", start.Interval, start.ExpiresIn));
        }).AllowAnonymous().RequireRateLimiting(GearsAuth.SignInRateLimit);

        cli.MapGet("/device", (string? code, CliSignIn signIn, HttpContext context) =>
        {
            StudioUser(context);
            return signIn.FindDevice(code) is { } device
                ? Results.Ok(device)
                : throw new GearsException(GearsError.NotFound, "That code isn't waiting for approval. Check it, or run gears login again for a new one.");
        }).RequireAuthorization();

        cli.MapPost("/device/approve", (CliDeviceDecision request, CliSignIn signIn, HttpContext context) =>
        {
            var user = StudioUser(context);
            var name = signIn.Decide(request.UserCode, user.Id, !request.Deny);
            return Results.Ok(new { name, approved = !request.Deny });
        }).RequireAuthorization();

        cli.MapPost("/token", (CliTokenRequest request, CliSignIn signIn, AccessTokenService tokens, UserService users, SignInLog log, HttpContext context) =>
        {
            context.Response.Headers.CacheControl = "no-store";
            var device = !string.IsNullOrEmpty(request.DeviceCode);
            var (outcome, userId, name) = device
                ? signIn.Poll(request.DeviceCode)
                : signIn.Exchange(request.Code, request.CodeVerifier, request.RedirectUri);
            switch (outcome)
            {
                case CliSignIn.Outcome.Pending:
                    return Problem(StatusCodes.Status400BadRequest, "authorization_pending", "Waiting for the code to be approved.");
                case CliSignIn.Outcome.SlowDown:
                    return Problem(StatusCodes.Status400BadRequest, "slow_down", "Asking too often: wait longer between polls.");
                case CliSignIn.Outcome.Denied:
                    return Problem(StatusCodes.Status403Forbidden, "access_denied", "The sign-in was refused in the browser.");
                case CliSignIn.Outcome.Expired:
                    return Problem(StatusCodes.Status400BadRequest, "expired_token", "The sign-in took too long. Run gears login again.");
                case CliSignIn.Outcome.Invalid:
                    return Problem(StatusCodes.Status400BadRequest, "invalid_grant", "The code isn't valid, or was already used. Run gears login again.");
            }
            GearsUser user;
            try
            {
                user = users.Get(userId!);
            }
            catch (GearsException)
            {
                return Problem(StatusCodes.Status403Forbidden, "access_denied", "The user who approved the sign-in no longer exists.");
            }
            if (user.Disabled)
                return Problem(StatusCodes.Status403Forbidden, "access_denied", "The user who approved the sign-in is disabled.");
            var (record, token) = tokens.Create(user.Id, name!);
            log.Record(user, null, "cli", SignInOutcome.CliSignedIn, context.ClientIp(), context.UserAgent(),
                detail: $"{(device ? "Device code" : "Browser")}: {record.Name}");
            return Results.Ok(new CliTokenDto(token, user.Email, user.Name, record.Expires));
        }).AllowAnonymous();

        return api;
    }

    /// <summary>The Studio's address: <see cref="GearsServerOptions.StudioUrl"/>, or the public one.</summary>
    private static string StudioBase(HttpContext context)
        => context.RequestServices.GetRequiredService<Microsoft.Extensions.Options.IOptions<GearsServerOptions>>().Value.StudioUrl is { Length: > 0 } studio
            ? studio.TrimEnd('/')
            : IdentityProviderSchemes.PublicBase(context);

    /// <summary>The signed-in user, through the Studio's session: an access token can't approve the CLI.</summary>
    private static GearsUser StudioUser(HttpContext context)
    {
        if (context.User.FindFirstValue(GearsAuth.MethodClaim) == "token")
            throw new GearsException(GearsError.Forbidden, "Approve the CLI in the Studio: an access token can't make another.");
        return context.CurrentUser();
    }

    private static IResult Problem(int status, string code, string title)
        => Results.Problem(new ProblemDetails { Status = status, Title = title, Extensions = { ["error"] = code } });
}
