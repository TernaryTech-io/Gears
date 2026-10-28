using Microsoft.AspNetCore.Authentication;
using Microsoft.Extensions.Options;
using Ternary.Gears.Licensing;
using Ternary.Gears.Server.Auth;
using Ternary.Gears.Setup;
using Ternary.Gears.Users;

namespace Ternary.Gears.Server.Endpoints;

internal static class SetupAndAuthEndpoints
{
    /// <summary>
    /// <c>/api/setup</c>: state, activation through a Ternary account (device flow), and offline
    /// activation. Each call needs the setup code from the server's log.
    /// </summary>
    public static RouteGroupBuilder MapSetupEndpoints(this RouteGroupBuilder api)
    {
        var setup = api.MapGroup("/setup").AllowAnonymous();

        setup.MapGet("", (SetupService service, IOptions<LicensingOptions> options) =>
            Results.Ok(new { complete = service.IsComplete, mode = options.Value.Mode }));

        setup.MapPost("/activate", async (StartActivationRequest request, SetupService service, CancellationToken token) =>
            Results.Ok(DeviceDto.From(await service.StartActivationAsync(request.SetupCode, request.InstanceName, token))));

        setup.MapPost("/activate/complete", async (CompleteActivationRequest request, SetupService service, HttpContext context, CancellationToken token) =>
        {
            var (status, admin) = await service.CompleteActivationAsync(request.SetupCode, request.DeviceCode, token);
            if (admin is not null)
                await GearsAuth.SignInAsync(context, admin, "ternary");
            return Results.Ok(new PollDto(status, admin is null ? null : UserDto.From(admin, context.RequestServices.GetRequiredService<UserService>())));
        });

        setup.MapPost("/offline", async (OfflineSetupRequest request, SetupService service, HttpContext context) =>
        {
            var admin = service.ActivateOffline(request.SetupCode, request.License, request.InstanceName, request.Email, request.Name, request.Password);
            await GearsAuth.SignInAsync(context, admin, "password");
            return Results.Ok(UserDto.From(admin, context.RequestServices.GetRequiredService<UserService>()));
        });
        return api;
    }

    /// <summary><c>/api/auth</c>: password and Ternary-account sign-in, sign-out, the current user, password changes.</summary>
    public static RouteGroupBuilder MapAuthEndpoints(this RouteGroupBuilder api)
    {
        var auth = api.MapGroup("/auth");

        auth.MapPost("/login", async (LoginRequest request, UserService users, HttpContext context) =>
        {
            var user = users.VerifyPassword(request.Email ?? string.Empty, request.Password ?? string.Empty)
                ?? throw new GearsException(GearsError.Unauthorized, "The email or password is wrong.");
            await GearsAuth.SignInAsync(context, user, "password");
            return Results.Ok(Me(context, user));
        }).AllowAnonymous();

        auth.MapPost("/ternary/start", async (TernarySignIn signIn, CancellationToken token) =>
            Results.Ok(DeviceDto.From(await signIn.StartAsync(token)))).AllowAnonymous();

        auth.MapPost("/ternary/complete", async (DeviceCodeRequest request, TernarySignIn signIn, HttpContext context, CancellationToken token) =>
        {
            var (status, user) = await signIn.CompleteAsync(request.DeviceCode, token);
            if (user is not null)
                await GearsAuth.SignInAsync(context, user, "ternary");
            return Results.Ok(new PollDto(status, user is null ? null : Me(context, user)));
        }).AllowAnonymous();

        auth.MapPost("/logout", async (HttpContext context) =>
        {
            await context.SignOutAsync(GearsAuth.Cookie);
            return Results.NoContent();
        }).AllowAnonymous();

        auth.MapGet("/me", (HttpContext context) => Results.Ok(Me(context, context.CurrentUser()))).RequireAuthorization();

        auth.MapPatch("/me", (UpdateMeRequest request, UserService users, HttpContext context) =>
            Results.Ok(Me(context, users.Rename(context.CurrentUser().Id, request.Name)))).RequireAuthorization();

        auth.MapPost("/password", (ChangePasswordRequest request, UserService users, HttpContext context) =>
        {
            var user = context.CurrentUser();
            users.ChangePassword(user.Id, request.CurrentPassword, request.NewPassword);
            return Results.NoContent();
        }).RequireAuthorization();
        return api;
    }

    private static UserDto Me(HttpContext context, Records.GearsUser user)
        => UserDto.From(user, context.RequestServices.GetRequiredService<UserService>());
}
