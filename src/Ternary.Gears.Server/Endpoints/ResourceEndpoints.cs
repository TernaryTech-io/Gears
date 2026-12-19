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

        // For someone who lost their authenticator and recovery codes (AU10): their second factor
        // goes, and they set one up again if it's required of them.
        users.MapPost("/{id}/reset-second-factor", (string id, UserService service, SecondFactorService factors, SignInLog log, HttpContext context) =>
        {
            context.RequireAdmin();
            var user = factors.Disable(service.Get(ParseKey(id, "user")), byAdmin: true);
            log.Record(user, null, "admin", SignInOutcome.SecondFactorChanged, context.ClientIp(), context.UserAgent(),
                detail: $"Second factor reset by {context.CurrentUser().Email}.");
            return Results.Ok(UserDto.From(user, service));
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

        // The apps the caller can open (AU11), for the Apps page; Studio says whether the Studio is
        // theirs too (an admin, or on a project).
        api.MapGet("/apps", (ProjectService service, Workspaces.EnvironmentService environments, HttpContext context) =>
        {
            var user = context.CurrentUser();
            var apps = service.Apps(user);
            return Results.Ok(new AppsDto(user.IsAdmin || apps.Any(a => a.Member), [.. apps.Select(a =>
            {
                var names = environments.List(a.Project).ToDictionary(e => e.Slug, e => e.Name);
                return new AppListDto(a.Project.Id.ToString(), a.Project.Name, a.Project.Description, a.Member,
                    [.. a.Environments.Select(e => new RuntimeEnvironment(e, names.GetValueOrDefault(e, e.Value)))]);
            })]));
        }).RequireAuthorization();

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
            return Results.Ok(projectService.ListMembers(context.CurrentUser(), ParseKey(id, "project"))
                .Where(m => everyone.ContainsKey(m.UserId.ToString()))
                .Select(m => new MemberDto(m.UserId.ToString(), everyone[m.UserId.ToString()].Email, everyone[m.UserId.ToString()].Name, m.Role, m.Direct, m.Via))
                .OrderByDescending(m => m.Role).ThenBy(m => m.Name, StringComparer.OrdinalIgnoreCase));
        });

        projects.MapPut("/{id}/members/{userId}", (string id, string userId, SetMemberRequest request, ProjectService service, UserService users, HttpContext context) =>
        {
            var member = service.SetMember(context.CurrentUser(), ParseKey(id, "project"), ParseKey(userId, "user"), request.Role);
            var user = users.Get(member.UserId);
            return Results.Ok(new MemberDto(user.Id.ToString(), user.Email, user.Name, member.Role, member.Role));
        });

        projects.MapDelete("/{id}/members/{userId}", (string id, string userId, ProjectService service, HttpContext context) =>
        {
            service.RemoveMember(context.CurrentUser(), ParseKey(id, "project"), ParseKey(userId, "user"));
            return Results.NoContent();
        });

        // Server groups' roles on the project (Authentication plan, AU12): anyone on it sees them; Owners set them.
        projects.MapGet("/{id}/groups", (string id, ProjectService service, HttpContext context) =>
            Results.Ok(service.GroupRoles(context.CurrentUser(), ParseKey(id, "project"))));
        projects.MapPut("/{id}/groups/{groupId}", (string id, string groupId, GroupRoleRequest request, ProjectService service, HttpContext context) =>
            Results.Ok(service.SetGroupRole(context.CurrentUser(), ParseKey(id, "project"), ParseKey(groupId, "group"), request.Role)));
        projects.MapDelete("/{id}/groups/{groupId}", (string id, string groupId, ProjectService service, HttpContext context) =>
        {
            service.RemoveGroupRole(context.CurrentUser(), ParseKey(id, "project"), ParseKey(groupId, "group"));
            return Results.NoContent();
        });

        // Apps given to people who aren't on the project (AU11): anyone on it sees them; Owners give them.
        projects.MapGet("/{id}/app-grants", (string id, ProjectService service, HttpContext context) =>
            Results.Ok(service.AppGrants(context.CurrentUser(), ParseKey(id, "project"))));
        projects.MapPost("/{id}/app-grants", (string id, AppGrantRequest request, ProjectService service, HttpContext context) =>
            Results.Ok(service.AddAppGrant(context.CurrentUser(), ParseKey(id, "project"), HostingEndpoints.Kind(request.Environment ?? string.Empty),
                string.IsNullOrEmpty(request.UserId) ? null : ParseKey(request.UserId, "user"),
                string.IsNullOrEmpty(request.GroupId) ? null : ParseKey(request.GroupId, "group"))));
        projects.MapDelete("/{id}/app-grants/{grantId}", (string id, string grantId, ProjectService service, HttpContext context) =>
        {
            service.RemoveAppGrant(context.CurrentUser(), ParseKey(id, "project"), ParseKey(grantId, "app grant"));
            return Results.NoContent();
        });

        // An environment's group names (AU12): what each stands for there. Anyone on the project
        // sees them, with the names its pages, models and files use; Owners map them.
        var groups = projects.MapGroup("/{id}/environments/{kind}/groups");
        groups.MapGet("", async (string id, string kind, GroupService service, ProjectService projectService, HttpContext context, CancellationToken token) =>
        {
            var user = context.CurrentUser();
            var access = projectService.Get(user, ParseKey(id, "project"));
            var slug = Slug(kind);
            var names = service.InEnvironment(user, access.Project.Id, slug);
            var used = await UsedGroupNamesAsync(access.Project, slug, context, token);
            return Results.Ok(names.Select(n => new EnvironmentGroupDto(n.Name, n.Mapped, n.Groups, n.Members, used.Contains(n.Name)))
                .Concat(used.Where(u => !names.Any(n => string.Equals(n.Name, u, StringComparison.OrdinalIgnoreCase)))
                    .Select(u => new EnvironmentGroupDto(u, false, [], [], true)))
                .OrderBy(n => n.Name, StringComparer.OrdinalIgnoreCase));
        });
        groups.MapPut("/{name}", (string id, string kind, string name, GroupMapRequest request, GroupService service, HttpContext context) =>
            Results.Ok(service.Map(context.CurrentUser(), ParseKey(id, "project"), Slug(kind), name, [.. request.GroupIds.Select(g => ParseKey(g, "group"))])));
        groups.MapDelete("/{name}", (string id, string kind, string name, GroupService service, HttpContext context) =>
        {
            service.Unmap(context.CurrentUser(), ParseKey(id, "project"), Slug(kind), name);
            return Results.NoContent();
        });
        return api;
    }

    /// <summary>
    /// <c>/api/groups</c>: the server's groups (Authentication plan, AU12). Admins manage them and
    /// who's in them; anyone signed in can list their names, for project Owners to pick from.
    /// </summary>
    public static RouteGroupBuilder MapGroupEndpoints(this RouteGroupBuilder api)
    {
        var groups = api.MapGroup("/groups").RequireAuthorization();
        groups.MapGet("", (GroupService service, HttpContext context) => Results.Ok(service.List(context.CurrentUser())));
        groups.MapGet("/names", (GroupService service) => Results.Ok(service.Names()));
        groups.MapPost("", (GroupRequest request, GroupService service, HttpContext context) =>
            Results.Ok(service.Add(context.CurrentUser(), request.Name, request.Description)));
        groups.MapPut("/{groupId}", (string groupId, GroupRequest request, GroupService service, HttpContext context) =>
            Results.Ok(service.Update(context.CurrentUser(), ParseKey(groupId, "group"), request.Name, request.Description)));
        groups.MapDelete("/{groupId}", (string groupId, GroupService service, HttpContext context) =>
        {
            service.Delete(context.CurrentUser(), ParseKey(groupId, "group"));
            return Results.NoContent();
        });
        groups.MapPut("/{groupId}/members/{userId}", (string groupId, string userId, GroupService service, HttpContext context) =>
            Results.Ok(service.AddMember(context.CurrentUser(), ParseKey(groupId, "group"), ParseKey(userId, "user"))));
        groups.MapDelete("/{groupId}/members/{userId}", (string groupId, string userId, GroupService service, HttpContext context) =>
            Results.Ok(service.RemoveMember(context.CurrentUser(), ParseKey(groupId, "group"), ParseKey(userId, "user"))));
        return api;
    }

    /// <summary>The group names an environment's pages, models and file categories use (AU12), case aside.</summary>
    private static async Task<HashSet<string>> UsedGroupNamesAsync(GearsProject project, EnvironmentSlug slug, HttpContext context, CancellationToken token)
    {
        var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var services = context.RequestServices;
        var navigation = await services.GetRequiredService<Views.AppBuilderService>().NavigationAsync(project, slug, token);
        used.UnionWith(navigation.Access.Values.SelectMany(g => g));
        var models = await services.GetRequiredService<ApiBuilder.ModelAccessService>().InAsync(project, slug, token);
        used.UnionWith(models.Models.Values.SelectMany(g => g.Keys));
        var files = await services.GetRequiredService<Files.FileGrantService>().ListAsync(project, slug, token);
        used.UnionWith(files.Categories.SelectMany(c => c.Grants).Where(g => g.Kind == Files.GranteeKind.Group).Select(g => g.Grantee));
        used.RemoveWhere(n => !GroupService.IsName(n));
        return used;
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
