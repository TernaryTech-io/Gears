using System.Text;
using Ternary.Data;
using Ternary.Gears.Licensing;
using Ternary.Gears.Records;

namespace Ternary.Gears.Projects;

/// <summary>A project and the caller's role on it.</summary>
public sealed record ProjectAccess(GearsProject Project, ProjectRole Role);

/// <summary>Projects and their members, within the license's project and seat limits.</summary>
/// <remarks>Instance admins act as Owner on every project.</remarks>
public sealed class ProjectService(
    IDataSourceProvider<IGearsRecord, Key> db,
    LicenseService licenses,
    Workspaces.ProjectWorkspace workspace,
    Workspaces.EnvironmentService environments,
    Hosting.AppHostManager hosts,
    Workspaces.DataSourceFiles files,
    Workspaces.DataSourceLoads loads)
{
    /// <summary>The projects <paramref name="user"/> can see, with their role on each.</summary>
    public IReadOnlyList<ProjectAccess> List(GearsUser user)
    {
        var members = Members();
        return [.. Projects()
            .Select(p => (Project: p, Role: RoleOf(user, p.Id, members)))
            .Where(a => a.Role is not null)
            .Select(a => new ProjectAccess(a.Project, a.Role!.Value))
            .OrderBy(a => a.Project.Name, StringComparer.OrdinalIgnoreCase)];
    }

    /// <summary>A project, if <paramref name="user"/> has at least <paramref name="minimum"/> on it.</summary>
    /// <exception cref="GearsException">Not found (also when the user can't see it), or not allowed.</exception>
    public ProjectAccess Get(GearsUser user, Key projectId, ProjectRole minimum = ProjectRole.Viewer)
    {
        var project = Projects().FirstOrDefault(p => p.Id == projectId);
        var role = project is null ? null : RoleOf(user, project.Id, Members());
        if (project is null || role is null)
            throw new GearsException(GearsError.NotFound, "No such project.");
        if (role < minimum)
            throw new GearsException(GearsError.Forbidden, $"This needs the {minimum} role on {project.Name}.");
        return new ProjectAccess(project, role.Value);
    }

    /// <summary>Creates a project, making <paramref name="creator"/> its Owner.</summary>
    /// <exception cref="GearsException">Invalid input, or the license allows no more projects or seats.</exception>
    public GearsProject Create(GearsUser creator, string name, string? description, DataSourceProvider provider = DataSourceProvider.PgSql, string? connectionString = null)
    {
        licenses.EnsureWritable();
        if (string.IsNullOrWhiteSpace(name))
            throw new GearsException(GearsError.Validation, "Name the project.");
        if (!ProjectProviders.Contains(provider))
            throw new GearsException(GearsError.Validation, $"Projects can use {string.Join(", ", ProjectProviders)}.");
        licenses.EnsureCanAddProject();
        var members = Members();
        licenses.EnsureSeatChange(LicenseService.SeatOf(creator, members), SeatKind.Builder);

        var slug = UniqueSlug(name);
        var project = db.Insert(new GearsProject
        {
            Name = name.Trim(),
            Slug = slug,
            Description = string.IsNullOrWhiteSpace(description) ? null : description.Trim(),
            RootNamespace = RootNamespace(name),
            Provider = provider
        });
        db.Insert(new ProjectMember { ProjectId = project.Id, UserId = creator.Id, Role = ProjectRole.Owner });
        // A new project starts with Development; others are added as the project needs them.
        environments.CreateDevelopment(project);
        if (!string.IsNullOrWhiteSpace(connectionString))
            environments.SetConnectionString(project, EnvironmentSlug.Development, connectionString);
        return project;
    }

    /// <summary>The providers a project's database can use. PgSql is the default.</summary>
    public static IReadOnlyList<DataSourceProvider> ProjectProviders { get; } =
    [
        DataSourceProvider.PgSql, DataSourceProvider.MsSql, DataSourceProvider.MySql,
        DataSourceProvider.MongoDb, DataSourceProvider.LiteDb, DataSourceProvider.Sqlite
    ];

    /// <summary>Renames or redescribes a project. Owners only.</summary>
    public GearsProject Update(GearsUser user, Key projectId, string? name, string? description)
    {
        licenses.EnsureWritable();
        var project = Get(user, projectId, ProjectRole.Owner).Project;
        if (name is not null)
        {
            if (string.IsNullOrWhiteSpace(name))
                throw new GearsException(GearsError.Validation, "Name the project.");
            project.Name = name.Trim();
        }
        if (description is not null)
            project.Description = string.IsNullOrWhiteSpace(description) ? null : description.Trim();
        return db.Update(project);
    }

    // ---- The app's address ----

    /// <summary>The longest app stub.</summary>
    public const int MaxStubLength = 60;

    /// <summary>
    /// The app's name in its address, <c>/apps/{environment}/{stub}/</c>: the one an Owner set, or
    /// the project's name in kebab case (Risk App, RiskApp → <c>risk-app</c>).
    /// </summary>
    public string AppStub(GearsProject project) => StubOf(project, StubSettings());

    /// <summary>Whether the project's stub is its default (none was set).</summary>
    public bool HasDefaultStub(GearsProject project) => StubSettings().All(s => s.ProjectId != project.Id || s.AppStub is null);

    /// <summary>A project's default app stub: its name in kebab case, else its slug.</summary>
    public static string DefaultStub(GearsProject project)
    {
        var words = System.Text.RegularExpressions.Regex.Replace(project.Name, "(?<=[a-z0-9])(?=[A-Z])", " ");
        var stub = System.Text.RegularExpressions.Regex.Replace(words.ToLowerInvariant(), "[^a-z0-9]+", "-").Trim('-');
        if (stub.Length > MaxStubLength)
            stub = stub[..MaxStubLength].TrimEnd('-');
        return IsStub(stub) ? stub : project.Slug;
    }

    /// <summary>Whether text can be an app stub: lowercase letters, digits and single dashes, at most 60 characters, and not 24 hex digits (an old address's project id).</summary>
    public static bool IsStub(string stub)
        => stub.Length is > 0 and <= MaxStubLength && System.Text.RegularExpressions.Regex.IsMatch(stub, "^[a-z0-9]+(-[a-z0-9]+)*$")
            && !System.Text.RegularExpressions.Regex.IsMatch(stub, "^[0-9a-f]{24}$");

    /// <summary>
    /// The project an app address names, by its stub: one that set it, else the oldest whose
    /// default it is. <see langword="null"/> when none.
    /// </summary>
    public GearsProject? FindByStub(string stub)
    {
        var settings = StubSettings();
        var named = Projects().Where(p => StubOf(p, settings) == stub).ToList();
        return named.FirstOrDefault(p => settings.Any(s => s.ProjectId == p.Id && s.AppStub == stub))
            ?? named.OrderBy(p => p.Version.CreatedAt).FirstOrDefault();
    }

    /// <summary>Sets the app's stub (Owners); empty goes back to the default.</summary>
    /// <exception cref="GearsException">It isn't a stub, or another project's app has it.</exception>
    public string SetAppStub(GearsUser user, Key projectId, string? stub)
    {
        licenses.EnsureWritable();
        var project = Get(user, projectId, ProjectRole.Owner).Project;
        var value = string.IsNullOrWhiteSpace(stub) ? null : stub.Trim();
        if (value is not null && !IsStub(value))
            throw new GearsException(GearsError.Validation,
                $"The app's address name is lowercase letters, digits and single dashes (such as risk-app), at most {MaxStubLength} characters.");
        var settings = StubSettings();
        var wanted = value ?? DefaultStub(project);
        if (Projects().FirstOrDefault(p => p.Id != project.Id && StubOf(p, settings) == wanted) is { } other)
            throw new GearsException(GearsError.Conflict, $"{other.Name}'s app has the address name {wanted}. Choose another.");
        var mine = settings.FirstOrDefault(s => s.ProjectId == project.Id);
        if (mine is null)
            db.Insert(new GearsProjectSettings { ProjectId = project.Id, AppStub = value });
        else
        {
            mine.AppStub = value;
            db.Update(mine);
        }
        return wanted;
    }

    private static string StubOf(GearsProject project, List<GearsProjectSettings> settings)
        => settings.FirstOrDefault(s => s.ProjectId == project.Id)?.AppStub ?? DefaultStub(project);

    private List<GearsProjectSettings> StubSettings() => [.. db.Find<GearsProjectSettings>(q => q.ToList())];

    /// <summary>Deletes a project, its memberships and its saved queries. Owners only.</summary>
    /// <remarks>The repository is moved to the repositories folder's <c>.deleted/</c>, not deleted; environment databases are left as they are.</remarks>
    public void Delete(GearsUser user, Key projectId)
    {
        licenses.EnsureWritable();
        var project = Get(user, projectId, ProjectRole.Owner).Project;
        hosts.Remove(project);
        workspace.Archive(project);
        environments.DeleteAll(project);
        files.DeleteAll(project);
        loads.UnloadAll(project);
        var memberships = Members().Where(m => m.ProjectId == project.Id).ToList();
        if (memberships.Count > 0)
            db.Delete<ProjectMember>(memberships);
        // Identity providers' mappings to it (AU4).
        var projectKey = project.Id.ToString();
        var mappings = db.Find<GroupMapping>(q => q.Where(m => m.ProjectId == projectKey).ToList()).ToList();
        if (mappings.Count > 0)
            db.Delete<GroupMapping>(mappings);
        // Its User Groups, in every environment, and their members.
        var groups = db.Find<GearsGroup>(q => q.ToList()).Where(g => g.ProjectId == project.Id).ToList();
        var inGroups = db.Find<GearsGroupMember>(q => q.ToList()).Where(m => groups.Any(g => g.Id == m.GroupId)).ToList();
        if (inGroups.Count > 0)
            db.Delete<GearsGroupMember>(inGroups);
        if (groups.Count > 0)
            db.Delete<GearsGroup>(groups);
        var queries = db.Find<SavedQuery>(q => q.ToList()).Where(q => q.ProjectId == project.Id).ToList();
        if (queries.Count > 0)
            db.Delete<SavedQuery>(queries);
        var keys = db.Find<ApiKey>(q => q.ToList()).Where(k => k.ProjectId == project.Id).ToList();
        if (keys.Count > 0)
            db.Delete<ApiKey>(keys);
        var specs = db.Find<GearsApiSpec>(q => q.ToList()).Where(k => k.ProjectId == project.Id).ToList();
        if (specs.Count > 0)
            db.Delete<GearsApiSpec>(specs);
        var shares = db.Find<GearsFileShare>(q => q.Where(s => s.ProjectId == projectKey).ToList()).ToList();
        if (shares.Count > 0)
            db.Delete<GearsFileShare>(shares);
        var settings = StubSettings().Where(s => s.ProjectId == project.Id).ToList();
        if (settings.Count > 0)
            db.Delete<GearsProjectSettings>(settings);
        db.Delete(project);
    }

    /// <summary>
    /// A project by id, without a user's access check: for a service key, which acts for no user
    /// and was checked against its own project.
    /// </summary>
    /// <exception cref="GearsException">Not found (<see cref="GearsError.NotFound"/>).</exception>
    public GearsProject Find(Key projectId)
        => Projects().FirstOrDefault(p => p.Id == projectId) ?? throw new GearsException(GearsError.NotFound, "No such project.");

    /// <summary>A user's role on a project, or <see langword="null"/> when they're not on it.</summary>
    public ProjectRole? RoleOf(GearsUser user, Key projectId) => RoleOf(user, projectId, Members());

    /// <summary>A project's members. Anyone on the project can see them.</summary>
    public IReadOnlyList<ProjectMember> ListMembers(GearsUser user, Key projectId)
    {
        var project = Get(user, projectId).Project;
        return [.. Members().Where(m => m.ProjectId == project.Id)];
    }

    /// <summary>
    /// Adds a member or changes their role. Owners only. A user who gains a seat needs a free one,
    /// and the project keeps at least one Owner.
    /// </summary>
    /// <exception cref="GearsException">Not allowed, no free seat, or it would leave no Owner.</exception>
    public ProjectMember SetMember(GearsUser caller, Key projectId, Key userId, ProjectRole role)
    {
        licenses.EnsureWritable();
        var project = Get(caller, projectId, ProjectRole.Owner).Project;
        var target = db.Find<GearsUser>(q => q.ToList()).FirstOrDefault(u => u.Id == userId)
            ?? throw new GearsException(GearsError.NotFound, "No such user.");
        var members = Members();
        var existing = members.FirstOrDefault(m => m.ProjectId == project.Id && m.UserId == userId);
        var before = LicenseService.SeatOf(target, members);
        var after = LicenseService.SeatOf(target, [.. members.Where(m => m != existing), new ProjectMember { ProjectId = project.Id, UserId = userId, Role = role }]);
        licenses.EnsureSeatChange(before, after);
        if (existing?.Role == ProjectRole.Owner && role != ProjectRole.Owner)
            EnsureAnotherOwner(project.Id, userId, members);

        if (existing is null)
            return db.Insert(new ProjectMember { ProjectId = project.Id, UserId = userId, Role = role });
        existing.Role = role;
        // Set by hand: an identity provider's mapping no longer decides it.
        existing.Source = null;
        return db.Update(existing);
    }

    /// <summary>Removes a member. Owners only, keeping at least one Owner.</summary>
    public void RemoveMember(GearsUser caller, Key projectId, Key userId)
    {
        licenses.EnsureWritable();
        var project = Get(caller, projectId, ProjectRole.Owner).Project;
        var members = Members();
        var existing = members.FirstOrDefault(m => m.ProjectId == project.Id && m.UserId == userId)
            ?? throw new GearsException(GearsError.NotFound, "That user isn't a member of this project.");
        if (existing.Role == ProjectRole.Owner)
            EnsureAnotherOwner(project.Id, userId, members);
        db.Delete(existing);
        // Off the project, out of its groups in every environment.
        var groups = db.Find<GearsGroup>(q => q.ToList()).Where(g => g.ProjectId == project.Id).Select(g => g.Id).ToList();
        var inGroups = db.Find<GearsGroupMember>(q => q.ToList()).Where(m => m.UserId == userId && groups.Contains(m.GroupId)).ToList();
        if (inGroups.Count > 0)
            db.Delete<GearsGroupMember>(inGroups);
    }

    private static void EnsureAnotherOwner(Key projectId, Key leaving, List<ProjectMember> members)
    {
        if (!members.Any(m => m.ProjectId == projectId && m.UserId != leaving && m.Role == ProjectRole.Owner))
            throw new GearsException(GearsError.Conflict, "A project needs at least one Owner. Make someone else Owner first.");
    }

    /// <summary>The user's role on a project: Owner for admins, else their membership, else none.</summary>
    private static ProjectRole? RoleOf(GearsUser user, Key projectId, List<ProjectMember> members)
        => user.IsAdmin ? ProjectRole.Owner : members.FirstOrDefault(m => m.ProjectId == projectId && m.UserId == user.Id)?.Role;

    private List<GearsProject> Projects() => [.. db.Find<GearsProject>(q => q.ToList())];

    private List<ProjectMember> Members() => [.. db.Find<ProjectMember>(q => q.ToList())];

    private string UniqueSlug(string name)
    {
        var builder = new StringBuilder();
        foreach (var c in name.Trim().ToLowerInvariant())
        {
            if (char.IsAsciiLetterOrDigit(c))
                builder.Append(c);
            else if (builder.Length > 0 && builder[^1] != '-')
                builder.Append('-');
        }
        var slug = builder.ToString().Trim('-');
        if (slug.Length == 0)
            slug = "project";
        var taken = Projects().Select(p => p.Slug).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var candidate = slug;
        for (var i = 2; taken.Contains(candidate); i++)
            candidate = $"{slug}-{i}";
        return candidate;
    }

    /// <summary>A C# namespace from the name: PascalCase words, letters and digits only, never starting with a digit.</summary>
    internal static string RootNamespace(string name)
    {
        var builder = new StringBuilder();
        var upper = true;
        foreach (var c in name)
        {
            if (char.IsAsciiLetterOrDigit(c))
            {
                builder.Append(upper ? char.ToUpperInvariant(c) : c);
                upper = false;
            }
            else
                upper = true;
        }
        var result = builder.ToString();
        return result.Length == 0 ? "GearsApp" : char.IsAsciiDigit(result[0]) ? $"App{result}" : result;
    }
}
