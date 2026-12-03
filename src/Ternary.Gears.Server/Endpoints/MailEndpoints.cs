using Ternary.Data;
using Ternary.Gears.Mail;
using Ternary.Gears.Projects;
using Ternary.Gears.Records;
using Ternary.Gears.Server.Auth;

namespace Ternary.Gears.Server.Endpoints;

/// <summary>What a test email did.</summary>
public sealed record MailTestResponse(string To, string Server);

internal static class MailEndpoints
{
    /// <summary>
    /// An environment's mail server, at <c>/api/projects/{id}/environments/{kind}/mail</c>: its
    /// settings (anyone on the project; the password is a Vault secret's name), set it up or change
    /// it (<c>PUT</c>), remove it (<c>DELETE</c>), and send a test email to oneself
    /// (<c>POST /test</c>), all Builders and up.
    /// </summary>
    public static RouteGroupBuilder MapMailEndpoints(this RouteGroupBuilder api)
    {
        var mail = api.MapGroup("/projects/{id}/environments/{kind}/mail");

        mail.MapGet("", (string id, string kind, ProjectService projects, MailServers servers, HttpContext context) =>
            Results.Ok(servers.Get(Project(projects, context, id, ProjectRole.Viewer), Kind(kind))));

        mail.MapPut("", (string id, string kind, MailServerSettings request, ProjectService projects, MailServers servers, HttpContext context) =>
            Results.Ok(servers.Save(Project(projects, context, id, ProjectRole.Builder), context.CurrentUser(), Kind(kind), request)));

        mail.MapDelete("", (string id, string kind, ProjectService projects, MailServers servers, HttpContext context) =>
        {
            servers.Delete(Project(projects, context, id, ProjectRole.Builder), Kind(kind));
            return Results.NoContent();
        });

        mail.MapPost("/test", async (string id, string kind, ProjectService projects, MailServers servers, HttpContext context) =>
        {
            var user = context.CurrentUser();
            var sent = await servers.TestAsync(Project(projects, context, id, ProjectRole.Builder), user, Kind(kind), context.RequestAborted);
            return Results.Ok(new MailTestResponse(user.Email, sent.Server));
        });

        return api;
    }

    private static GearsProject Project(ProjectService projects, HttpContext context, string id, ProjectRole minimum)
        => projects.Get(context.CurrentUser(), Key.TryParse(id, out var key) ? key : throw new GearsException(GearsError.NotFound, "No such project."), minimum).Project;

    private static EnvironmentSlug Kind(string kind)
        => EnvironmentSlug.TryParse(kind, out var value)
            ? value
            : throw new GearsException(GearsError.NotFound, $"No environment {kind}.");
}
