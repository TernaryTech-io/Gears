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

        auth.MapPost("/login", async (LoginRequest request, UserService users, SignInThrottle throttle, SignInLog log, SecondFactorChallenges challenges,
            HttpContext context) =>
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
            // With a second factor (AU10), the right password gives a challenge to send its code
            // with; failures aren't forgiven until the code is right.
            if (user!.TotpSecret is not null)
                return Results.Ok(new SecondFactorChallengeDto(true, challenges.Create(user.Id, user.Email)));
            throttle.Succeeded(email, ip);
            await GearsAuth.SignInAsync(context, user, "password");
            return Results.Ok(Me(context, user));
        }).AllowAnonymous().RequireRateLimiting(GearsAuth.SignInRateLimit);

        // The second factor's code (AU10): the authenticator's, or a recovery code.
        auth.MapPost("/login/second-factor", async (SecondFactorLoginRequest request, UserService users, SecondFactorService factors,
            SecondFactorChallenges challenges, SignInThrottle throttle, SignInLog log, HttpContext context) =>
        {
            var ip = context.ClientIp();
            if (challenges.Find(request.Challenge) is not { } pending)
                throw new GearsException(GearsError.Unauthorized, "The sign-in expired. Enter your password again.");
            if (throttle.IsLockedOut(pending.Email, ip))
            {
                challenges.Done(request.Challenge!);
                log.Record(null, pending.Email, "password", SignInOutcome.LockedOut, ip, context.UserAgent());
                throw new GearsException(GearsError.Busy, "Too many failed sign-ins. Try again in a few minutes.");
            }
            GearsUser user;
            try
            {
                user = users.Get(pending.UserId);
            }
            catch (GearsException)
            {
                challenges.Done(request.Challenge!);
                throw new GearsException(GearsError.Unauthorized, "The sign-in expired. Enter your password again.");
            }
            if (user.Disabled)
            {
                challenges.Done(request.Challenge!);
                log.Record(user, null, "password", SignInOutcome.Disabled, ip, context.UserAgent());
                throw new GearsException(GearsError.Unauthorized, "The email or password is wrong.");
            }
            var (ok, recovery) = factors.Verify(user, request.Code);
            if (!ok)
            {
                throttle.Failed(pending.Email, ip);
                log.Record(user, null, "password", SignInOutcome.WrongCode, ip, context.UserAgent());
                var again = challenges.Failed(request.Challenge!);
                throw new GearsException(GearsError.Unauthorized, again ? "That code isn't right." : "That code isn't right. Enter your password again.");
            }
            challenges.Done(request.Challenge!);
            throttle.Succeeded(pending.Email, ip);
            user = users.Get(user.Id);
            await GearsAuth.SignInAsync(context, user, "password",
                detail: recovery ? $"With a recovery code ({factors.Status(user).RecoveryCodesLeft} left)." : "With an authenticator code.");
            return Results.Ok(Me(context, user));
        }).AllowAnonymous().RequireRateLimiting(GearsAuth.SignInRateLimit);

        // Your second factor (AU10), from Account. Changing it needs a signed-in session, not an
        // access token: a leaked token mustn't swap someone's authenticator.
        var factor = auth.MapGroup("/second-factor").RequireAuthorization();
        factor.MapGet("", (SecondFactorService factors, HttpContext context) => Results.Ok(factors.Status(context.CurrentUser())));
        factor.MapPost("/start", (SecondFactorService factors, LicenseService licenses, HttpContext context) =>
        {
            var user = SessionUser(context);
            if (user.TotpSecret is not null)
                throw new GearsException(GearsError.Conflict, "You have an authenticator. Turn it off first to set up another.");
            return Results.Ok(factors.Start(user, licenses.Instance()?.Name is { Length: > 0 } name ? $"Gears ({name})" : "Gears"));
        });
        factor.MapPost("/confirm", (SecondFactorCodeRequest request, SecondFactorService factors, SignInLog log, HttpContext context) =>
        {
            var user = SessionUser(context);
            if (user.TotpSecret is not null)
                throw new GearsException(GearsError.Conflict, "You have an authenticator. Turn it off first to set up another.");
            var codes = factors.Confirm(user, request.Code, context.CurrentSessionId());
            log.Record(user, null, "password", SignInOutcome.SecondFactorChanged, context.ClientIp(), context.UserAgent(), detail: "Set up an authenticator.");
            return Results.Ok(new RecoveryCodesDto(codes));
        });
        factor.MapPost("/recovery-codes", (SecondFactorCodeRequest request, SecondFactorService factors, SignInLog log, HttpContext context) =>
        {
            var user = SessionUser(context);
            var codes = factors.RenewRecoveryCodes(user, request.Code);
            log.Record(user, null, "password", SignInOutcome.SecondFactorChanged, context.ClientIp(), context.UserAgent(), detail: "New recovery codes.");
            return Results.Ok(new RecoveryCodesDto(codes));
        });
        factor.MapPost("/disable", (SecondFactorDisableRequest request, UserService users, SecondFactorService factors, SignInLog log, HttpContext context) =>
        {
            var user = SessionUser(context);
            if (user.PasswordHash is null || users.VerifyPassword(user.Email, request.Password ?? string.Empty) is null)
                throw new GearsException(GearsError.Validation, "That password isn't right.");
            factors.Disable(users.Get(user.Id));
            log.Record(user, null, "password", SignInOutcome.SecondFactorChanged, context.ClientIp(), context.UserAgent(), detail: "Turned the second factor off.");
            return Results.Ok(factors.Status(users.Get(user.Id)));
        });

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

    /// <summary>The signed-in user, from a Studio session: an access token can't change a second factor.</summary>
    private static GearsUser SessionUser(HttpContext context)
        => context.User.FindFirstValue(GearsAuth.MethodClaim) == "token"
            ? throw new GearsException(GearsError.Forbidden, "Change your second factor from the Studio, not with an access token.")
            : context.CurrentUser();

    private static UserDto Me(HttpContext context, Records.GearsUser user)
        => UserDto.From(user, context.RequestServices.GetRequiredService<UserService>());
}
