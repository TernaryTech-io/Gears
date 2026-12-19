using System.Text;
using System.Text.RegularExpressions;
using Ternary.Data;
using Ternary.Gears.Licensing;
using Ternary.Gears.Records;
using Ternary.Gears.Workspaces;

namespace Ternary.Gears.Projects;

/// <summary>A user in a server group, and who put them there.</summary>
/// <param name="UserId">The user.</param>
/// <param name="Source">The identity provider's id when its mapping put them there; <see langword="null"/> when added by hand.</param>
public sealed record GroupMemberView(string UserId, string? Source);

/// <summary>A project role a server group gives.</summary>
/// <param name="ProjectId">The project.</param>
/// <param name="Name">The project's name.</param>
/// <param name="Role">The role.</param>
public sealed record GroupProjectView(string ProjectId, string Name, ProjectRole Role);

/// <summary>A server group as Administration › Users shows it.</summary>
/// <param name="Id">The group's id.</param>
/// <param name="Name">Its name.</param>
/// <param name="Description">What it's for.</param>
/// <param name="Members">Who's in it.</param>
/// <param name="Projects">The roles it gives on projects.</param>
public sealed record GroupView(string Id, string Name, string? Description, IReadOnlyList<GroupMemberView> Members, IReadOnlyList<GroupProjectView> Projects);

/// <summary>A server group, briefly: what's picked from.</summary>
/// <param name="Id">The group's id.</param>
/// <param name="Name">Its name.</param>
public sealed record GroupRef(string Id, string Name);

/// <summary>A group name in an environment, and the server groups it stands for there.</summary>
/// <param name="Name">The name the project's pages, models and files use.</param>
/// <param name="Mapped">Whether the environment maps it; otherwise it's the group of the same name.</param>
/// <param name="Groups">The server groups it stands for (none: nobody is in it).</param>
/// <param name="Members">The users it holds here.</param>
public sealed record EnvironmentGroupView(string Name, bool Mapped, IReadOnlyList<GroupRef> Groups, IReadOnlyList<string> Members);

/// <summary>
/// Groups (Authentication plan, AU12): the server's groups of users, which admins manage and
/// identity providers fill, and what each project environment makes of them.
/// </summary>
/// <remarks>
/// A project's pages, models and file categories name groups as text (<c>Finance</c>). Each
/// environment maps a name to server groups (Development's Finance can be "Finance testers"); a
/// name it doesn't map is the server group of that name. <see cref="GroupsOf"/> is what a caller's
/// groups are in an environment: what the access checks and the app go by. Projects give groups
/// roles through <see cref="ProjectService.SetGroupRole"/>.
/// </remarks>
public sealed partial class GroupService(IDataSourceProvider<IGearsRecord, Key> db, ProjectService projects, EnvironmentService environments,
    LicenseService licenses)
{
    /// <summary>The longest name.</summary>
    public const int NameLength = 50;

    // ---- Server groups ----

    /// <summary>Every server group, by name, with its members and project roles. Admins only.</summary>
    public IReadOnlyList<GroupView> List(GearsUser caller)
    {
        EnsureAdmin(caller);
        var members = db.Find<ServerGroupMember>(q => q.ToList()).ToLookup(m => m.GroupId.ToString());
        var roles = db.Find<ProjectGroupRole>(q => q.ToList()).ToLookup(r => r.GroupId.ToString());
        var names = db.Find<GearsProject>(q => q.ToList()).ToDictionary(p => p.Id.ToString(), p => p.Name);
        return [.. Groups().OrderBy(g => g.Name, StringComparer.OrdinalIgnoreCase).Select(g => View(g, members[g.Id.ToString()], roles[g.Id.ToString()], names))];
    }

    /// <summary>Every server group's id and name: for project Owners to pick from.</summary>
    public IReadOnlyList<GroupRef> Names() => [.. Groups().OrderBy(g => g.Name, StringComparer.OrdinalIgnoreCase).Select(g => new GroupRef(g.Id.ToString(), g.Name))];

    /// <summary>Makes a server group. Admins only.</summary>
    /// <exception cref="GearsException">Its name isn't acceptable, or a group has it.</exception>
    public GroupView Add(GearsUser caller, string name, string? description)
    {
        EnsureAdmin(caller);
        licenses.EnsureWritable();
        var cleaned = CheckName(name);
        if (Groups().Any(g => string.Equals(g.Name, cleaned, StringComparison.OrdinalIgnoreCase)))
            throw new GearsException(GearsError.Conflict, $"There's a group named {cleaned} already.");
        var group = db.Insert(new ServerGroup { Name = cleaned, Description = Description(description) });
        return Get(caller, group.Id);
    }

    /// <summary>A server group. Admins only.</summary>
    public GroupView Get(GearsUser caller, Key groupId)
        => List(caller).FirstOrDefault(g => g.Id == groupId.ToString()) ?? throw new GearsException(GearsError.NotFound, "No such group.");

    /// <summary>Renames a group, or changes what it's for. Admins only.</summary>
    /// <remarks>Environments that use it under its old name without mapping it no longer find it by that name.</remarks>
    public GroupView Update(GearsUser caller, Key groupId, string name, string? description)
    {
        EnsureAdmin(caller);
        licenses.EnsureWritable();
        var group = Find(groupId);
        var cleaned = CheckName(name);
        if (Groups().Any(g => g.Id != group.Id && string.Equals(g.Name, cleaned, StringComparison.OrdinalIgnoreCase)))
            throw new GearsException(GearsError.Conflict, $"There's a group named {cleaned} already.");
        group.Name = cleaned;
        group.Description = Description(description);
        db.Update(group);
        return Get(caller, group.Id);
    }

    /// <summary>
    /// Deletes a group: its members, the roles it gives, environments' maps to it, and identity
    /// providers' mappings to it. Admins only. A project it leaves with no Owner refuses it.
    /// </summary>
    public void Delete(GearsUser caller, Key groupId)
    {
        EnsureAdmin(caller);
        licenses.EnsureWritable();
        var group = Find(groupId);
        var roles = db.Find<ProjectGroupRole>(q => q.ToList()).ToList();
        EnsureOwners(roles, db.Find<ServerGroupMember>(q => q.ToList()).ToList(), roles.Where(r => r.GroupId != group.Id).ToList(), null);
        var key = group.Id.ToString();
        DeleteAll(db.Find<ServerGroupMember>(q => q.ToList()).Where(m => m.GroupId == group.Id).ToList());
        DeleteAll(roles.Where(r => r.GroupId == group.Id).ToList());
        DeleteAll(db.Find<EnvironmentGroupMap>(q => q.ToList()).Where(m => m.GroupId == group.Id).ToList());
        DeleteAll(db.Find<AppGrant>(q => q.ToList()).Where(g => g.GroupId == key).ToList());
        DeleteAll(db.Find<GroupMapping>(q => q.Where(m => m.GroupId == key).ToList()).ToList());
        db.Delete(group);
    }

    /// <summary>
    /// Puts a user in a group, by hand. Admins only. If an identity provider put them there, it's
    /// the hand's from now on. Someone who gains a seat through the group's roles needs a free one.
    /// </summary>
    public GroupView AddMember(GearsUser caller, Key groupId, Key userId)
    {
        EnsureAdmin(caller);
        licenses.EnsureWritable();
        var group = Find(groupId);
        var user = db.Find<GearsUser>(q => q.FirstOrDefault(u => u.Id == userId)) ?? throw new GearsException(GearsError.NotFound, "No such user.");
        var members = db.Find<ServerGroupMember>(q => q.ToList()).ToList();
        if (members.FirstOrDefault(m => m.GroupId == group.Id && m.UserId == userId) is { } member)
        {
            if (member.Source is not null)
            {
                member.Source = null;
                db.Update(member);
            }
        }
        else
        {
            var wanted = new ServerGroupMember { GroupId = group.Id, UserId = userId };
            var roles = db.Find<ProjectGroupRole>(q => q.ToList()).ToList();
            licenses.EnsureSeatChanges([user], AllMemberships(roles, members), AllMemberships(roles, [.. members, wanted]));
            db.Insert(wanted);
        }
        return Get(caller, group.Id);
    }

    /// <summary>Takes a user out of a group. Admins only. A project it leaves with no Owner refuses it.</summary>
    public GroupView RemoveMember(GearsUser caller, Key groupId, Key userId)
    {
        EnsureAdmin(caller);
        licenses.EnsureWritable();
        var group = Find(groupId);
        var members = db.Find<ServerGroupMember>(q => q.ToList()).ToList();
        if (members.FirstOrDefault(m => m.GroupId == group.Id && m.UserId == userId) is { } member)
        {
            var roles = db.Find<ProjectGroupRole>(q => q.ToList()).ToList();
            EnsureOwners(roles, members, roles, members.Where(m => m != member).ToList());
            db.Delete(member);
        }
        return Get(caller, group.Id);
    }

    /// <summary>The server groups a user is in, by name.</summary>
    public IReadOnlyList<GroupRef> GroupsOfUser(Key userId)
    {
        var mine = db.Find<ServerGroupMember>(q => q.Where(m => m.UserId == userId).ToList()).Select(m => m.GroupId.ToString()).ToHashSet();
        return [.. Groups().Where(g => mine.Contains(g.Id.ToString())).OrderBy(g => g.Name, StringComparer.OrdinalIgnoreCase).Select(g => new GroupRef(g.Id.ToString(), g.Name))];
    }

    // ---- Environments ----

    /// <summary>
    /// The group names of an environment: the ones it maps, then every server group under its own
    /// name. Anyone on the project sees them.
    /// </summary>
    public IReadOnlyList<EnvironmentGroupView> InEnvironment(GearsUser user, Key projectId, EnvironmentSlug slug)
    {
        var project = projects.Get(user, projectId).Project;
        environments.Info(project, slug);
        var groups = Groups();
        var byId = groups.ToDictionary(g => g.Id.ToString());
        var members = db.Find<ServerGroupMember>(q => q.ToList()).ToLookup(m => m.GroupId.ToString());
        var maps = Maps(project.Id, slug);
        List<EnvironmentGroupView> views = [];
        foreach (var map in maps.GroupBy(m => m.Name, StringComparer.OrdinalIgnoreCase))
        {
            var mapped = map.Select(m => m.GroupId.ToString()).Where(byId.ContainsKey).Distinct().ToList();
            views.Add(new EnvironmentGroupView(map.First().Name, true, [.. mapped.Select(id => new GroupRef(id, byId[id].Name))],
                [.. mapped.SelectMany(id => members[id]).Select(m => m.UserId.ToString()).Distinct()]));
        }
        foreach (var group in groups.Where(g => !maps.Any(m => string.Equals(m.Name, g.Name, StringComparison.OrdinalIgnoreCase))))
            views.Add(new EnvironmentGroupView(group.Name, false, [new GroupRef(group.Id.ToString(), group.Name)],
                [.. members[group.Id.ToString()].Select(m => m.UserId.ToString())]));
        return [.. views.OrderBy(v => v.Name, StringComparer.OrdinalIgnoreCase)];
    }

    /// <summary>
    /// Maps a group name in an environment to server groups, replacing what it mapped to. Owners
    /// only. No groups maps it to nobody, so the name's group of the same name doesn't count here.
    /// </summary>
    public EnvironmentGroupView Map(GearsUser caller, Key projectId, EnvironmentSlug slug, string name, IReadOnlyList<Key> groupIds)
    {
        var project = Owned(caller, projectId, slug);
        var cleaned = CheckName(name);
        var groups = Groups();
        var wanted = groupIds.Distinct().Select(id => groups.FirstOrDefault(g => g.Id == id) ?? throw new GearsException(GearsError.Validation, "Choose groups there are.")).ToList();
        DeleteAll(Maps(project.Id, slug).Where(m => string.Equals(m.Name, cleaned, StringComparison.OrdinalIgnoreCase)).ToList());
        if (wanted.Count == 0)
            // Nobody: a map to no group, so the name's own group doesn't stand in.
            db.Insert(new EnvironmentGroupMap { ProjectId = project.Id, Environment = slug.Value, Name = cleaned, GroupId = Key.NewKey() });
        foreach (var group in wanted)
            db.Insert(new EnvironmentGroupMap { ProjectId = project.Id, Environment = slug.Value, Name = cleaned, GroupId = group.Id });
        return InEnvironment(caller, project.Id, slug).First(v => string.Equals(v.Name, cleaned, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>Takes away an environment's map of a name: it's the group of the same name again. Owners only.</summary>
    public void Unmap(GearsUser caller, Key projectId, EnvironmentSlug slug, string name)
    {
        var project = Owned(caller, projectId, slug);
        DeleteAll(Maps(project.Id, slug).Where(m => string.Equals(m.Name, name.Trim(), StringComparison.OrdinalIgnoreCase)).ToList());
    }

    /// <summary>
    /// The group names a user has in an environment: what the access checks go by, and what the
    /// proxy tells the app. A mapped name holds the members of its groups; any other name is the
    /// user's server group of that name.
    /// </summary>
    public IReadOnlyList<string> GroupsOf(Key projectId, EnvironmentSlug slug, Key userId)
    {
        var mine = db.Find<ServerGroupMember>(q => q.Where(m => m.UserId == userId).ToList()).Select(m => m.GroupId.ToString()).ToHashSet();
        var maps = Maps(projectId, slug);
        var names = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var map in maps.Where(m => mine.Contains(m.GroupId.ToString())))
            names.Add(map.Name);
        if (mine.Count > 0)
            foreach (var group in Groups().Where(g => mine.Contains(g.Id.ToString())))
                if (!maps.Any(m => string.Equals(m.Name, group.Name, StringComparison.OrdinalIgnoreCase)))
                    names.Add(group.Name);
        return [.. names];
    }

    // ---- Names ----

    /// <summary>Whether text is a group's name (trimmed): for the pages, models and files given to groups.</summary>
    public static bool IsName(string? name)
        => name is { Length: > 0 and <= NameLength } && name.Trim() == name && NameRule().IsMatch(name);

    /// <summary>
    /// A group's name made from any text, such as a provider's group (<c>acme/ops</c>): what a name
    /// can't have becomes a space, it's cut to length, and a number makes it unique among
    /// <paramref name="taken"/> (which it joins).
    /// </summary>
    public static string NameFrom(string text, ISet<string> taken)
    {
        var builder = new StringBuilder();
        foreach (var c in text)
            builder.Append(char.IsLetterOrDigit(c) || c is ' ' or '_' or '-' ? c : ' ');
        var name = Regex.Replace(builder.ToString(), " {2,}", " ").Trim(' ', '_', '-');
        if (name.Length == 0)
            name = "Group";
        name = name.Length > NameLength ? name[..NameLength].TrimEnd(' ', '_', '-') : name;
        var candidate = name;
        for (var i = 2; taken.Contains(candidate); i++)
        {
            var suffix = $" {i}";
            candidate = (name.Length + suffix.Length > NameLength ? name[..(NameLength - suffix.Length)].TrimEnd() : name) + suffix;
        }
        taken.Add(candidate);
        return candidate;
    }

    private List<ServerGroup> Groups() => [.. db.Find<ServerGroup>(q => q.ToList())];

    private List<EnvironmentGroupMap> Maps(Key projectId, EnvironmentSlug slug)
        => [.. db.Find<EnvironmentGroupMap>(q => q.ToList()).Where(m => m.ProjectId == projectId && m.Environment == slug.Value)];

    private ServerGroup Find(Key groupId) => Groups().FirstOrDefault(g => g.Id == groupId) ?? throw new GearsException(GearsError.NotFound, "No such group.");

    private GearsProject Owned(GearsUser caller, Key projectId, EnvironmentSlug slug)
    {
        licenses.EnsureWritable();
        var project = projects.Get(caller, projectId, ProjectRole.Owner).Project;
        environments.Info(project, slug);
        return project;
    }

    private static void EnsureAdmin(GearsUser caller)
    {
        if (!caller.IsAdmin)
            throw new GearsException(GearsError.Forbidden, "Only instance admins manage groups.");
    }

    /// <summary>Refuses a change of group roles or members that leaves a project with an Owner without one.</summary>
    private void EnsureOwners(List<ProjectGroupRole> roles, List<ServerGroupMember> members, List<ProjectGroupRole> rolesAfter, List<ServerGroupMember>? membersAfter)
    {
        var direct = db.Find<ProjectMember>(q => q.ToList()).ToList();
        List<ProjectMember> before = [.. direct, .. Projects.Memberships.Through(roles, members)];
        List<ProjectMember> after = [.. direct, .. Projects.Memberships.Through(rolesAfter, membersAfter ?? members)];
        foreach (var project in db.Find<GearsProject>(q => q.ToList()))
            if (Projects.Memberships.HasOwner(project.Id, before) && !Projects.Memberships.HasOwner(project.Id, after))
                throw new GearsException(GearsError.Conflict, $"{project.Name} would have no Owner. Make someone else its Owner first.");
    }

    private List<ProjectMember> AllMemberships(List<ProjectGroupRole> roles, List<ServerGroupMember> members)
        => [.. db.Find<ProjectMember>(q => q.ToList()), .. Projects.Memberships.Through(roles, members)];

    private void DeleteAll<T>(List<T> records) where T : RecordBase, IGearsRecord
    {
        if (records.Count > 0)
            db.Delete<T>(records);
    }

    private static GroupView View(ServerGroup group, IEnumerable<ServerGroupMember> members, IEnumerable<ProjectGroupRole> roles, Dictionary<string, string> projectNames)
        => new(group.Id.ToString(), group.Name, group.Description,
            [.. members.Select(m => new GroupMemberView(m.UserId.ToString(), m.Source))],
            [.. roles.Where(r => projectNames.ContainsKey(r.ProjectId.ToString()))
                .Select(r => new GroupProjectView(r.ProjectId.ToString(), projectNames[r.ProjectId.ToString()], r.Role))
                .OrderBy(r => r.Name, StringComparer.OrdinalIgnoreCase)]);

    /// <summary>A group's name: 1 to 50 letters, digits, spaces, dashes and underscores, starting with a letter or digit.</summary>
    private static string CheckName(string? name)
    {
        var cleaned = (name ?? "").Trim();
        if (cleaned.Length is 0 or > NameLength || !NameRule().IsMatch(cleaned))
            throw new GearsException(GearsError.Validation,
                $"A group's name has 1 to {NameLength} letters, digits, spaces, dashes and underscores, starting with a letter or digit.");
        return cleaned;
    }

    private static string? Description(string? text)
    {
        var cleaned = text?.Trim();
        if (cleaned is { Length: > 500 })
            throw new GearsException(GearsError.Validation, "A group's description is at most 500 characters.");
        return string.IsNullOrEmpty(cleaned) ? null : cleaned;
    }

    [GeneratedRegex(@"^[\p{L}\p{N}][\p{L}\p{N} _-]*$")]
    private static partial Regex NameRule();
}
