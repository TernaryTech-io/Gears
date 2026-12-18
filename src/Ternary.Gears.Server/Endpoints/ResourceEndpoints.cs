using Microsoft.Extensions.Options;
using Ternary.Data;
using Ternary.Gears.Licensing;
using Ternary.Gears.Projects;
using Ternary.Gears.Records;
using Ternary.Gears.Server.Auth;
using Ternary.Gears.Users;

namespace Ternary.Gears.Server.Endpoints;

internal static class ResourceEndpoints
{
    /// <summary><c>/api/users</c>: instance admins manage users.</summary>
    public static RouteGroupBuilder MapUserEndpoints(this RouteGroupBuilder api)
    {
        var users = api.MapGroup("/users").RequireAuthorization();

        users.MapGet("", (UserService service, HttpContext context) =>
        {
            context.RequireAdmin();
            return Results.Ok(service.List().Select(u => UserDto.From(u, service)));
        });

        // Names and emails of enabled users, for picking project members. Any signed-in user:
        // project Owners who aren't admins need it to add members.
        users.MapGet("/directory", (UserService service) =>
            Results.Ok(service.List().Where(u => !u.Disabled).Select(u => new { id = u.Id.ToString(), u.Email, u.Name })));

        users.MapPost("", (CreateUserRequest request, UserService service, HttpContext context) =>
        {
            context.RequireAdmin();
            var user = service.Create(request.Email, request.Name, request.Password, request.IsAdmin);
            return Results.Created($"/api/users/{user.Id}", UserDto.From(user, service));
        });

        users.MapPatch("/{id}", (string id, UpdateUserRequest request, UserService service, HttpContext context) =>
        {
            var admin = context.RequireAdmin();
            var key = ParseKey(id, "user");
            if (key == admin.Id && (request.Disabled == true || request.IsAdmin == false))
                throw new GearsException(GearsError.Conflict, "You can't disable yourself or remove your own admin rights.");
            var user = service.Update(key, request.Name, request.IsAdmin, request.Disabled, request.BreakGlass);
            return Results.Ok(UserDto.From(user, service));
        });

        users.MapGet("/{id}/sessions", (string id, SessionService sessions, HttpContext context) =>
        {
            context.RequireAdmin();
            var current = context.CurrentSessionId();
            var names = context.RequestServices.GetRequiredService<IdentityProviderService>().List().ToDictionary(p => p.Id.ToString(), p => p.Name);
            return Results.Ok(sessions.List(ParseKey(id, "user")).Select(s => SessionDto.From(s, current, names)));
        });

        // Signs a user out everywhere (their access tokens stay; they're on the user's Account page).
        users.MapDelete("/{id}/sessions", (string id, SessionService sessions, UserService service, SignInLog log, HttpContext context) =>
        {
            context.RequireAdmin();
            var user = service.Get(ParseKey(id, "user"));
            var ended = sessions.EndAll(user.Id);
            if (ended > 0)
                log.Record(user, null, "admin", SignInOutcome.SessionsEnded, context.ClientIp(), context.UserAgent());
            return Results.Ok(new { ended });
        });

        // The sign-in log, newest first: everyone's, or one user's.
        users.MapGet("/sign-ins", (string? user, int? limit, SignInLog log, HttpContext context) =>
        {
            context.RequireAdmin();
            var events = log.Recent(user is null ? null : ParseKey(user, "user"), limit ?? 200);
            var names = context.RequestServices.GetRequiredService<IdentityProviderService>().List().ToDictionary(p => p.Id.ToString(), p => p.Name);
            return Results.Ok(events.Select(e => new
            {
                at = DateTime.SpecifyKind(e.At, DateTimeKind.Utc), userId = e.UserId.Length == 0 ? null : e.UserId, e.Email, e.Method, e.Outcome, e.Ip, e.UserAgent,
                provider = e.Provider is { } p ? names.GetValueOrDefault(p, p) : null, e.Detail
            }));
        });

        users.MapPost("/{id}/reset-password", (string id, UserService service, HttpContext context) =>
        {
            context.RequireAdmin();
            return Results.Ok(new { temporaryPassword = service.ResetPassword(ParseKey(id, "user")) });
        });
        return api;
    }

    /// <summary><c>/api/tokens</c>: the signed-in user's personal access tokens.</summary>
    public static RouteGroupBuilder MapTokenEndpoints(this RouteGroupBuilder api)
    {
        var tokens = api.MapGroup("/tokens").RequireAuthorization();

        tokens.MapGet("", (AccessTokenService service, HttpContext context) =>
            Results.Ok(service.List(context.CurrentUser().Id).Select(TokenDto.From)));

        tokens.MapPost("", (CreateTokenRequest request, AccessTokenService service, HttpContext context) =>
        {
            TimeSpan? lifetime = request.ExpiresInDays is { } days and > 0 ? TimeSpan.FromDays(days) : null;
            var (record, token) = service.Create(context.CurrentUser().Id, request.Name, lifetime);
            return Results.Ok(new { token, record = TokenDto.From(record) });
        });

        tokens.MapDelete("/{id}", (string id, AccessTokenService service, HttpContext context) =>
        {
            service.Revoke(context.CurrentUser().Id, ParseKey(id, "token"));
            return Results.NoContent();
        });
        return api;
    }

    /// <summary><c>/api/projects</c>: projects the signed-in user can see, and their members.</summary>
    public static RouteGroupBuilder MapProjectEndpoints(this RouteGroupBuilder api)
    {
        var projects = api.MapGroup("/projects").RequireAuthorization();

        projects.MapGet("", (ProjectService service, HttpContext context) =>
            Results.Ok(service.List(context.CurrentUser()).Select(ProjectDto.From)));

        projects.MapGet("/providers", () => Results.Ok(ProjectService.ProjectProviders.Select(p => new
        {
            provider = p,
            navigations = p.SupportsNavigations(),
            references = p.SupportsReferences(),
            migrations = p.SupportsMigrations(),
            isDefault = p == DataSourceProvider.PgSql
        })));

        projects.MapPost("", (CreateProjectRequest request, ProjectService service, HttpContext context) =>
        {
            var user = context.CurrentUser();
            var provider = request.Provider ?? DataSourceProvider.PgSql;
            // Without one, the first save can't create the database; file providers have a default.
            if (string.IsNullOrWhiteSpace(request.ConnectionString) && provider is not (DataSourceProvider.Sqlite or DataSourceProvider.LiteDb))
                throw new GearsException(GearsError.Validation, "Enter the Development database's connection string.");
            var project = service.Create(user, request.Name, request.Description, provider, request.ConnectionString);
            return Results.Created($"/api/projects/{project.Id}", ProjectDto.From(service.Get(user, project.Id)));
        });

        projects.MapGet("/{id}", (string id, ProjectService service, HttpContext context) =>
            Results.Ok(ProjectDto.From(service.Get(context.CurrentUser(), ParseKey(id, "project")))));

        projects.MapPatch("/{id}", (string id, UpdateProjectRequest request, ProjectService service, HttpContext context) =>
        {
            var user = context.CurrentUser();
            var project = service.Update(user, ParseKey(id, "project"), request.Name, request.Description);
            return Results.Ok(ProjectDto.From(service.Get(user, project.Id)));
        });

        projects.MapDelete("/{id}", (string id, ProjectService service, HttpContext context) =>
        {
            service.Delete(context.CurrentUser(), ParseKey(id, "project"));
            return Results.NoContent();
        });

        projects.MapGet("/{id}/members", (string id, ProjectService projectService, UserService users, HttpContext context) =>
        {
            var everyone = users.List().ToDictionary(u => u.Id.ToString());
            var providers = context.RequestServices.GetRequiredService<IdentityProviderService>().List().ToDictionary(p => p.Id.ToString(), p => p.Name);
            return Results.Ok(projectService.ListMembers(context.CurrentUser(), ParseKey(id, "project"))
                .Where(m => everyone.ContainsKey(m.UserId.ToString()))
                .Select(m => new MemberDto(m.UserId.ToString(), everyone[m.UserId.ToString()].Email, everyone[m.UserId.ToString()].Name, m.Role,
                    m.Source is { } source ? providers.GetValueOrDefault(source) : null))
                .OrderByDescending(m => m.Role).ThenBy(m => m.Name, StringComparer.OrdinalIgnoreCase));
        });

        projects.MapPut("/{id}/members/{userId}", (string id, string userId, SetMemberRequest request, ProjectService service, UserService users, HttpContext context) =>
        {
            var member = service.SetMember(context.CurrentUser(), ParseKey(id, "project"), ParseKey(userId, "user"), request.Role);
            var user = users.Get(member.UserId);
            return Results.Ok(new MemberDto(user.Id.ToString(), user.Email, user.Name, member.Role));
        });

        projects.MapDelete("/{id}/members/{userId}", (string id, string userId, ProjectService service, HttpContext context) =>
        {
            service.RemoveMember(context.CurrentUser(), ParseKey(id, "project"), ParseKey(userId, "user"));
            return Results.NoContent();
        });

        // User Groups, per environment (File-Storage-Plan S6a): anyone on the project sees them; Owners manage them.
        var groups = projects.MapGroup("/{id}/environments/{kind}/groups");
        groups.MapGet("", (string id, string kind, GroupService service, HttpContext context) =>
            Results.Ok(service.List(context.CurrentUser(), ParseKey(id, "project"), Slug(kind))));
        groups.MapPost("", (string id, string kind, GroupRequest request, GroupService service, HttpContext context) =>
            Results.Ok(service.Add(context.CurrentUser(), ParseKey(id, "project"), Slug(kind), request.Name, request.Description)));
        groups.MapPut("/{groupId}", (string id, string kind, string groupId, GroupRequest request, GroupService service, HttpContext context) =>
            Results.Ok(service.Update(context.CurrentUser(), ParseKey(id, "project"), Slug(kind), ParseKey(groupId, "group"), request.Name, request.Description)));
        groups.MapDelete("/{groupId}", (string id, string kind, string groupId, GroupService service, HttpContext context) =>
        {
            service.Delete(context.CurrentUser(), ParseKey(id, "project"), Slug(kind), ParseKey(groupId, "group"));
            return Results.NoContent();
        });
        groups.MapPut("/{groupId}/members/{userId}", (string id, string kind, string groupId, string userId, GroupService service, HttpContext context) =>
            Results.Ok(service.AddMember(context.CurrentUser(), ParseKey(id, "project"), Slug(kind), ParseKey(groupId, "group"), ParseKey(userId, "user"))));
        groups.MapDelete("/{groupId}/members/{userId}", (string id, string kind, string groupId, string userId, GroupService service, HttpContext context) =>
            Results.Ok(service.RemoveMember(context.CurrentUser(), ParseKey(id, "project"), Slug(kind), ParseKey(groupId, "group"), ParseKey(userId, "user"))));
        return api;
    }

    /// <summary><c>/api/license</c>: the license and usage; admins refresh it or upload an offline file.</summary>
    public static RouteGroupBuilder MapLicenseEndpoints(this RouteGroupBuilder api)
    {
        var license = api.MapGroup("/license").RequireAuthorization();

        license.MapGet("", (LicenseService service, IOptions<LicensingOptions> options) =>
            Results.Ok(LicenseDto.From(service.Status(), service.Instance(), options.Value.Mode)));

        license.MapPost("/refresh", async (LicenseService service, IOptions<LicensingOptions> options, HttpContext context, CancellationToken token) =>
        {
            context.RequireAdmin();
            var status = await service.CheckInAsync(throwOnError: true, token);
            return Results.Ok(LicenseDto.From(status, service.Instance(), options.Value.Mode));
        });

        license.MapPost("/file", (LicenseFileRequest request, LicenseService service, IOptions<LicensingOptions> options, HttpContext context) =>
        {
            context.RequireAdmin();
            var status = service.ApplyLicenseFile(request.License);
            return Results.Ok(LicenseDto.From(status, service.Instance(), options.Value.Mode));
        });
        return api;
    }

    private static EnvironmentSlug Slug(string kind)
        => EnvironmentSlug.TryParse(kind, out var value) ? value : throw new GearsException(GearsError.NotFound, $"No environment {kind}.");

    private static Key ParseKey(string id, string what)
        => Key.TryParse(id, out var key) ? key : throw new GearsException(GearsError.NotFound, $"No such {what}.");
}
