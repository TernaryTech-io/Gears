using Ternary.Data;
using Ternary.Gears.Licensing;
using Ternary.Gears.Records;

namespace Ternary.Gears.Users;

/// <summary>A row for an identity provider's mapping table, as Settings › Sign-in sends it.</summary>
/// <param name="Group">The group's value in the provider's groups claim.</param>
/// <param name="Target">What it gives.</param>
/// <param name="ProjectId">The project, for a role.</param>
/// <param name="Role">The role, for <see cref="GroupMappingTarget.ProjectRole"/>.</param>
/// <param name="UserGroupId">The User Group, for <see cref="GroupMappingTarget.UserGroup"/>.</param>
public sealed record GroupMappingInput(string? Group, GroupMappingTarget Target, string? ProjectId = null, ProjectRole? Role = null, string? UserGroupId = null);

/// <summary>What a sign-in's group sync did.</summary>
/// <param name="User">The user, as saved.</param>
/// <param name="Matched">Whether any of the provider's mappings matched the user's groups.</param>
/// <param name="Applied">What changed.</param>
/// <param name="Skipped">What a mapping asked for but couldn't be given, and why.</param>
public sealed record GroupSyncResult(GearsUser User, bool Matched, IReadOnlyList<string> Applied, IReadOnlyList<string> Skipped)
{
    /// <summary>A line for the sign-in log, or <see langword="null"/> when nothing changed or was skipped.</summary>
    public string? Describe()
    {
        var parts = new List<string>();
        if (Applied.Count > 0)
            parts.Add("Groups: " + string.Join(", ", Applied) + ".");
        if (Skipped.Count > 0)
            parts.Add("Skipped: " + string.Join("; ", Skipped) + ".");
        return parts.Count == 0 ? null : string.Join(" ", parts);
    }
}

/// <summary>
/// Identity providers' group mappings (Authentication plan, AU4): a group in the provider's claim
/// gives instance admin, a project role, or a User Group. At each sign-in the provider's
/// memberships follow the user's groups: what matches is given, and what the provider gave that
/// no longer matches is taken away. What was given by hand (no <c>Source</c>) is never touched,
/// and a provider's membership changed by hand becomes the hand's.
/// </summary>
/// <remarks>
/// A seat the license has no room for is skipped, and the user signs in with what fits. The last
/// enabled admin, and a project's last Owner, stay.
/// </remarks>
public sealed class GroupMappingService(IDataSourceProvider<IGearsRecord, Key> db, LicenseService licenses)
{
    private const int MaxGroup = 256;

    /// <summary>A provider's mappings.</summary>
    public IReadOnlyList<GroupMapping> List(Key providerId)
    {
        var provider = providerId.ToString();
        return [.. db.Find<GroupMapping>(q => q.Where(m => m.Provider == provider).ToList())
            .OrderBy(m => m.Group, StringComparer.Ordinal).ThenBy(m => m.Target)];
    }

    /// <summary>Whether the provider has any mappings.</summary>
    public bool AnyFor(Key providerId) => List(providerId).Count > 0;

    /// <summary>Whether any of the provider's mappings matches one of <paramref name="groups"/>.</summary>
    public bool Matches(Key providerId, IReadOnlyCollection<string> groups) => List(providerId).Any(m => groups.Contains(m.Group));

    /// <summary>Adds a mapping.</summary>
    /// <exception cref="GearsException">It isn't complete, its project or User Group doesn't exist, or it's there already.</exception>
    public GroupMapping Add(Key providerId, GroupMappingInput input)
    {
        licenses.EnsureWritable();
        var group = input.Group?.Trim() ?? string.Empty;
        if (group.Length is 0 or > MaxGroup)
            throw new GearsException(GearsError.Validation, $"Enter the group as the provider sends it (up to {MaxGroup} characters): an id where the provider has ids.");
        var mapping = new GroupMapping { Provider = providerId.ToString(), Group = group, Target = input.Target };
        switch (input.Target)
        {
            case GroupMappingTarget.Admin:
                break;
            case GroupMappingTarget.ProjectRole:
                mapping.ProjectId = ProjectOf(input.ProjectId).Id.ToString();
                mapping.Role = input.Role is { } role && Enum.IsDefined(role)
                    ? role
                    : throw new GearsException(GearsError.Validation, "Choose the role it gives.");
                break;
            case GroupMappingTarget.UserGroup:
                var userGroup = (Key.TryParse(input.UserGroupId ?? string.Empty, out var groupId) ? db.Find<GearsGroup>(q => q.FirstOrDefault(g => g.Id == groupId)) : null)
                    ?? throw new GearsException(GearsError.Validation, "Choose the User Group it gives.");
                mapping.UserGroupId = userGroup.Id.ToString();
                mapping.ProjectId = userGroup.ProjectId.ToString();
                break;
            default:
                throw new GearsException(GearsError.Validation, "Choose what it gives: instance admin, a project role, or a User Group.");
        }
        if (List(providerId).Any(m => m.Group == mapping.Group && m.Target == mapping.Target && m.ProjectId == mapping.ProjectId
                && m.UserGroupId == mapping.UserGroupId && (m.Target != GroupMappingTarget.ProjectRole || m.Role == mapping.Role)))
            throw new GearsException(GearsError.Conflict, "That mapping is there already.");
        return db.Insert(mapping);
    }

    /// <summary>Removes a mapping. What it gave goes at each user's next sign-in.</summary>
    /// <exception cref="GearsException">No such mapping on the provider.</exception>
    public void Delete(Key providerId, Key mappingId)
    {
        licenses.EnsureWritable();
        var mapping = List(providerId).FirstOrDefault(m => m.Id == mappingId)
            ?? throw new GearsException(GearsError.NotFound, "No such mapping.");
        db.Delete(mapping);
    }

    /// <summary>
    /// Forgets a removed provider: its mappings go, and what it gave stays as if given by hand, so
    /// nobody loses access by surprise.
    /// </summary>
    public void Forget(Key providerId)
    {
        var source = providerId.ToString();
        var mappings = db.Find<GroupMapping>(q => q.Where(m => m.Provider == source).ToList()).ToList();
        if (mappings.Count > 0)
            db.Delete<GroupMapping>(mappings);
        foreach (var member in db.Find<ProjectMember>(q => q.Where(m => m.Source == source).ToList()).ToList())
        {
            member.Source = null;
            db.Update(member);
        }
        foreach (var member in db.Find<GearsGroupMember>(q => q.Where(m => m.Source == source).ToList()).ToList())
        {
            member.Source = null;
            db.Update(member);
        }
        foreach (var user in db.Find<GearsUser>(q => q.Where(u => u.AdminSource == source).ToList()).ToList())
        {
            user.AdminSource = null;
            db.Update(user);
        }
    }

    /// <summary>Brings what the provider gave <paramref name="user"/> in line with their <paramref name="groups"/>.</summary>
    public GroupSyncResult Apply(IdentityProvider provider, GearsUser user, IReadOnlyCollection<string> groups)
    {
        var source = provider.Id.ToString();
        var matched = List(provider.Id).Where(m => groups.Contains(m.Group)).ToList();
        List<string> applied = [];
        List<string> skipped = [];
        var projects = db.Find<GearsProject>(q => q.ToList()).ToDictionary(p => p.Id.ToString());
        var userGroups = db.Find<GearsGroup>(q => q.ToList()).ToDictionary(g => g.Id.ToString());
        var members = db.Find<ProjectMember>(q => q.ToList()).ToList();

        user = SyncAdmin(user, source, matched.Any(m => m.Target == GroupMappingTarget.Admin), members, applied, skipped);

        // The role each project should have: the highest mapped, and at least Viewer where a User Group is mapped.
        var desired = new Dictionary<string, ProjectRole>();
        foreach (var m in matched)
        {
            var (project, role) = m.Target switch
            {
                GroupMappingTarget.ProjectRole => (m.ProjectId, m.Role),
                GroupMappingTarget.UserGroup when m.UserGroupId is { } g && userGroups.TryGetValue(g, out var userGroup) => (userGroup.ProjectId.ToString(), ProjectRole.Viewer),
                _ => (null, ProjectRole.Viewer)
            };
            if (project is not null && projects.ContainsKey(project))
                desired[project] = desired.TryGetValue(project, out var other) && other > role ? other : role;
        }

        var userId = user.Id;
        foreach (var (project, role) in desired)
        {
            var name = projects[project].Name;
            var existing = members.FirstOrDefault(m => m.UserId == userId && m.ProjectId.ToString() == project);
            if (existing is { Source: null } || existing?.Role == role)
                continue;
            if (existing?.Role == ProjectRole.Owner && !AnotherOwner(members, existing))
            {
                skipped.Add($"{role} on {name} (they're its only Owner)");
                continue;
            }
            var wanted = new ProjectMember { ProjectId = projects[project].Id, UserId = userId, Role = role, Source = source };
            if (!FitsSeat(user, members, existing, wanted, out var why))
            {
                // A member without a seat can still be in the project's groups.
                skipped.Add($"{role} on {name} ({why})");
                if (existing is not null || !FitsSeat(user, members, null, new ProjectMember { ProjectId = wanted.ProjectId, UserId = userId, Role = ProjectRole.Viewer }, out _))
                    continue;
                wanted.Role = ProjectRole.Viewer;
            }
            if (existing is null)
            {
                members.Add(db.Insert(wanted));
            }
            else
            {
                existing.Role = wanted.Role;
                db.Update(existing);
            }
            applied.Add($"{wanted.Role} on {name}");
        }

        foreach (var member in members.Where(m => m.UserId == userId && m.Source == source && !desired.ContainsKey(m.ProjectId.ToString())).ToList())
        {
            var name = projects.TryGetValue(member.ProjectId.ToString(), out var project) ? project.Name : "a removed project";
            if (member.Role == ProjectRole.Owner && !AnotherOwner(members, member))
            {
                skipped.Add($"leaving {name} (they're its only Owner)");
                continue;
            }
            db.Delete(member);
            members.Remove(member);
            // Off the project, out of its groups.
            var inProject = userGroups.Values.Where(g => g.ProjectId == member.ProjectId).Select(g => g.Id).ToHashSet();
            var inGroups = db.Find<GearsGroupMember>(q => q.Where(m => m.UserId == userId).ToList()).Where(m => inProject.Contains(m.GroupId)).ToList();
            if (inGroups.Count > 0)
                db.Delete<GearsGroupMember>(inGroups);
            applied.Add($"off {name}");
        }

        // User Groups, in projects the user is on.
        var onProjects = members.Where(m => m.UserId == userId).Select(m => m.ProjectId).ToHashSet();
        var wantedGroups = matched.Where(m => m.Target == GroupMappingTarget.UserGroup && m.UserGroupId is not null && userGroups.ContainsKey(m.UserGroupId))
            .Select(m => userGroups[m.UserGroupId!]).Where(g => onProjects.Contains(g.ProjectId)).DistinctBy(g => g.Id).ToList();
        var groupMembers = db.Find<GearsGroupMember>(q => q.Where(m => m.UserId == userId).ToList()).ToList();
        foreach (var group in wantedGroups.Where(g => groupMembers.All(m => m.GroupId != g.Id)))
        {
            db.Insert(new GearsGroupMember { GroupId = group.Id, UserId = userId, Source = source });
            applied.Add($"{group.Name} in {GroupPlace(group, projects)}");
        }
        foreach (var member in groupMembers.Where(m => m.Source == source && wantedGroups.All(g => g.Id != m.GroupId)))
        {
            db.Delete(member);
            if (userGroups.TryGetValue(member.GroupId.ToString(), out var group))
                applied.Add($"out of {group.Name} in {GroupPlace(group, projects)}");
        }
        return new GroupSyncResult(user, matched.Count > 0, applied, skipped);
    }

    private GearsUser SyncAdmin(GearsUser user, string source, bool wanted, List<ProjectMember> members, List<string> applied, List<string> skipped)
    {
        if (wanted && !user.IsAdmin)
        {
            var before = LicenseService.SeatOf(user, members);
            user.IsAdmin = true;
            try
            {
                licenses.EnsureSeatChange(before, LicenseService.SeatOf(user, members));
            }
            catch (GearsException e) when (e.Error is GearsError.LicenseLimit or GearsError.LicenseExpired)
            {
                user.IsAdmin = false;
                skipped.Add($"instance admin ({e.Message})");
                return user;
            }
            user.AdminSource = source;
            applied.Add("instance admin");
            return db.Update(user);
        }
        if (!wanted && user.IsAdmin && user.AdminSource == source)
        {
            if (!db.Find<GearsUser>(q => q.ToList()).Any(u => u.Id != user.Id && u.IsAdmin && !u.Disabled))
            {
                skipped.Add("no longer instance admin (Gears needs at least one enabled admin)");
                return user;
            }
            user.IsAdmin = false;
            user.AdminSource = null;
            applied.Add("no longer instance admin");
            return db.Update(user);
        }
        return user;
    }

    private bool FitsSeat(GearsUser user, List<ProjectMember> members, ProjectMember? existing, ProjectMember wanted, out string why)
    {
        why = string.Empty;
        var before = LicenseService.SeatOf(user, members);
        var after = LicenseService.SeatOf(user, [.. members.Where(m => m != existing), wanted]);
        try
        {
            licenses.EnsureSeatChange(before, after);
            return true;
        }
        catch (GearsException e) when (e.Error is GearsError.LicenseLimit or GearsError.LicenseExpired)
        {
            why = e.Error == GearsError.LicenseLimit ? "no free seat" : "the license is read-only";
            return false;
        }
    }

    private static bool AnotherOwner(List<ProjectMember> members, ProjectMember member)
        => members.Any(m => m.ProjectId == member.ProjectId && m.UserId != member.UserId && m.Role == ProjectRole.Owner);

    private static string GroupPlace(GearsGroup group, Dictionary<string, GearsProject> projects)
        => $"{(projects.TryGetValue(group.ProjectId.ToString(), out var p) ? p.Name : "a removed project")}/{group.Environment}";

    private GearsProject ProjectOf(string? id)
        => (Key.TryParse(id ?? string.Empty, out var key) ? db.Find<GearsProject>(q => q.FirstOrDefault(p => p.Id == key)) : null)
            ?? throw new GearsException(GearsError.Validation, "Choose the project it gives a role on.");
}
