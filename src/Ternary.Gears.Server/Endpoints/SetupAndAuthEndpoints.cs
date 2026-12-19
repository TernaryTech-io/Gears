using System.Security.Claims;
using Microsoft.AspNetCore.Authentication;
using Microsoft.Extensions.Options;
using Ternary.Gears.Licensing;
using Ternary.Gears.Records;
using Ternary.Gears.Server.Auth;
using Ternary.Gears.Setup;
using Ternary.Gears.Users;

namespace Ternary.Gears.Server.Endpoints;

internal static class SetupAndAuthEndpoints
{
    /// <summary>
    /// <c>/api/setup</c>: state, activation through a Ternary account (device flow), offline
    /// activation, and recovery for an instance whose admins have no password. Each call needs the
    /// setup or recovery code from the server's log.
    /// </summary>
    public static RouteGroupBuilder MapSetupEndpoints(this RouteGroupBuilder api)
    {
        var setup = api.MapGroup("/setup").AllowAnonymous();
        // Each code is 64 random bits, but guessing is slowed anyway; the state (GET) isn't limited.
        var limited = setup.MapGroup("").RequireRateLimiting(GearsAuth.SignInRateLimit);

        setup.MapGet("", (SetupService service, IOptions<LicensingOptions> options) =>
            Results.Ok(new { complete = service.IsComplete, mode = options.Value.Mode, recovery = service.NeedsRecovery }));

        limited.MapPost("/activate", async (StartActivationRequest request, SetupService service, CancellationToken token) =>
            Results.Ok(DeviceDto.From(await service.StartActivationAsync(request.SetupCode, request.InstanceName,
                request.Email ?? string.Empty, request.Name ?? string.Empty, request.Password ?? string.Empty, token))));

        limited.MapPost("/activate/complete", async (CompleteActivationRequest request, SetupService service, HttpContext context, CancellationToken token) =>
        {
            var (status, admin) = await service.CompleteActivationAsync(request.SetupCode, request.DeviceCode, token);
            if (admin is not null)
                await GearsAuth.SignInAsync(context, admin, "setup");
            return Results.Ok(new PollDto(status, admin is null ? null : UserDto.From(admin, context.RequestServices.GetRequiredService<UserService>())));
        });

        limited.MapPost("/offline", async (OfflineSetupRequest request, SetupService service, HttpContext context) =>
        {
            var admin = service.ActivateOffline(request.SetupCode, request.License, request.InstanceName, request.Email, request.Name, request.Password);
            await GearsAuth.SignInAsync(context, admin, "setup");
            return Results.Ok(UserDto.From(admin, context.RequestServices.GetRequiredService<UserService>()));
        });

        limited.MapPost("/recover", async (RecoverRequest request, SetupService service, HttpContext context) =>
        {
            var admin = service.Recover(request.RecoveryCode ?? string.Empty, request.Email ?? string.Empty, request.Password ?? string.Empty);
            await GearsAuth.SignInAsync(context, admin, "recovery");
            return Results.Ok(UserDto.From(admin, context.RequestServices.GetRequiredService<UserService>()));
        });
        return api;
    }

    /// <summary><c>/api/auth</c>: password sign-in, sign-out, the current user, password changes, and your sessions.</summary>
    public static RouteGroupBuilder MapAuthEndpoints(this RouteGroupBuilder api)
    {
        var auth = api.MapGroup("/auth");

        auth.MapPost("/login", async (LoginRequest request, UserService users, SignInThrottle throttle, SignInLog log, HttpContext context) =>
        {
            var email = request.Email ?? string.Empty;
            var ip = context.ClientIp();
            // A locked-out email isn't checked at all, so the right password doesn't get through either.
            if (throttle.IsLockedOut(email, ip))
            {
                log.Record(null, email, "password", SignInOutcome.LockedOut, ip, context.UserAgent());
                throw new GearsException(GearsError.Busy, "Too many failed sign-ins. Try again in a few minutes.");
            }
            var (user, outcome) = users.CheckPassword(email, request.Password ?? string.Empty);
            // The right password, but this instance signs everyone but break-glass admins in through an identity provider.
            if (outcome == SignInOutcome.PasswordNotAllowed)
            {
                log.Record(user, email, "password", outcome, ip, context.UserAgent());
                throttle.Succeeded(email, ip);
                throw new GearsException(GearsError.Forbidden, "Sign in with your identity provider: passwords here are only for break-glass admins.");
            }
            if (outcome != SignInOutcome.Success)
            {
                log.Record(user, email, "password", outcome, ip, context.UserAgent());
                throttle.Failed(email, ip);
                throw new GearsException(GearsError.Unauthorized, "The email or password is wrong.");
            }
            throttle.Succeeded(email, ip);
            await GearsAuth.SignInAsync(context, user!, "password");
            return Results.Ok(Me(context, user!));
        }).AllowAnonymous().RequireRateLimiting(GearsAuth.SignInRateLimit);

        // Through an identity provider set to sign out there too, the answer names its sign-out
        // page, for the Studio to go to (AU5).
        auth.MapPost("/logout", async (HttpContext context, SignInLog log, SessionService sessions) =>
        {
            string? redirect = null;
            if (context.CurrentSessionId() is { } sessionId && sessions.Find(sessionId) is { } session)
                redirect = await ProviderLogout.SignOutAddressAsync(context, session);
            if (context.User.Identity?.IsAuthenticated == true)
            {
                try
                {
                    log.Record(context.CurrentUser(), null, context.User.FindFirstValue(GearsAuth.MethodClaim) ?? "password", SignInOutcome.SignedOut,
                        context.ClientIp(), context.UserAgent());
                }
                catch (GearsException)
                {
                    // A cookie for a user who's gone: nothing to log.
                }
            }
            await context.SignOutAsync(GearsAuth.Cookie);
            return redirect is null ? Results.NoContent() : Results.Ok(new { redirect });
        }).AllowAnonymous();

        auth.MapGet("/me", (HttpContext context) => Results.Ok(Me(context, context.CurrentUser()))).RequireAuthorization();

        auth.MapPatch("/me", (UpdateMeRequest request, UserService users, HttpContext context) =>
            Results.Ok(Me(context, users.Rename(context.CurrentUser().Id, request.Name)))).RequireAuthorization();

        // A new password ends your other sessions: whoever knew the old one is signed out.
        auth.MapPost("/password", (ChangePasswordRequest request, UserService users, SessionService sessions, SignInLog log, HttpContext context) =>
        {
            var user = context.CurrentUser();
            users.ChangePassword(user.Id, request.CurrentPassword, request.NewPassword);
            if (sessions.EndAll(user.Id, keep: context.CurrentSessionId()) > 0)
                log.Record(user, null, "password-change", SignInOutcome.SessionsEnded, context.ClientIp(), context.UserAgent());
            return Results.NoContent();
        }).RequireAuthorization();

        auth.MapGet("/sessions", (SessionService sessions, HttpContext context) =>
        {
            var current = context.CurrentSessionId();
            var names = context.RequestServices.GetRequiredService<IdentityProviderService>().List().ToDictionary(p => p.Id.ToString(), p => p.Name);
            return Results.Ok(sessions.List(context.CurrentUser().Id).Select(s => SessionDto.From(s, current, names)));
        }).RequireAuthorization();

        // Ending the current session signs this browser out too.
        auth.MapDelete("/sessions/{id}", async (string id, SessionService sessions, SignInLog log, HttpContext context) =>
        {
            var user = context.CurrentUser();
            if (!Ternary.Data.Key.TryParse(id, out var key))
                throw new GearsException(GearsError.NotFound, "No such session.");
            sessions.End(user.Id, key);
            log.Record(user, null, "user", SignInOutcome.SessionsEnded, context.ClientIp(), context.UserAgent());
            if (key == context.CurrentSessionId())
                await context.SignOutAsync(GearsAuth.Cookie);
            return Results.NoContent();
        }).RequireAuthorization();

        auth.MapPost("/sessions/end-others", (SessionService sessions, SignInLog log, HttpContext context) =>
        {
            var user = context.CurrentUser();
            var ended = sessions.EndAll(user.Id, keep: context.CurrentSessionId());
            if (ended > 0)
                log.Record(user, null, "user", SignInOutcome.SessionsEnded, context.ClientIp(), context.UserAgent());
            return Results.Ok(new { ended });
        }).RequireAuthorization();
        return api;
    }

    private static UserDto Me(HttpContext context, Records.GearsUser user)
        => UserDto.From(user, context.RequestServices.GetRequiredService<UserService>());
}
