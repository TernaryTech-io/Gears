using Ternary.Gears.Ai;
using Ternary.Gears.Server.Auth;

namespace Ternary.Gears.Server.Endpoints;

/// <summary>Settings to test: the form as it is, saved or not (none: the saved settings).</summary>
public sealed record AiTestRequest(AiSettingsInput? Settings);

/// <summary>
/// Administration › AI (AI-Studio-Plan step 1): the install's provider (administrators), its
/// connection test and this month's use, and whether the person asking can use AI (for the Studio
/// to show or hide its chat boxes).
/// </summary>
internal static class AiEndpoints
{
    public static RouteGroupBuilder MapAiEndpoints(this RouteGroupBuilder api)
    {
        var ai = api.MapGroup("/ai").RequireAuthorization();
        ai.MapGet("/status", (GearsAi service, HttpContext context) => Results.Ok(service.Status(context.CurrentUser())));
        ai.MapGet("/settings", (GearsAi service, HttpContext context) =>
        {
            context.RequireAdmin();
            return Results.Ok(service.View());
        });
        ai.MapPut("/settings", (AiSettingsInput request, GearsAi service, HttpContext context) =>
        {
            context.RequireAdmin();
            return Results.Ok(service.Save(request));
        });
        ai.MapPost("/test", async (AiTestRequest request, GearsAi service, HttpContext context, CancellationToken token) =>
            Results.Ok(await service.TestAsync(context.RequireAdmin(), request.Settings, token)));
        ai.MapGet("/usage", (GearsAi service, HttpContext context) =>
        {
            context.RequireAdmin();
            return Results.Ok(service.Usage());
        });
        return api;
    }
}
