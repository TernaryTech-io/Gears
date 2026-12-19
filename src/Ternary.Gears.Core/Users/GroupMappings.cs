using Ternary.Data;
using Ternary.Gears.Licensing;
using Ternary.Gears.Records;

namespace Ternary.Gears.Users;

/// <summary>A row for an identity provider's mapping table, as Settings › Sign-in sends it.</summary>
/// <param name="Group">The group's value in the provider's groups claim.</param>
/// <param name="Target">What it gives: instance admin, or membership of a server group.</param>
/// <param name="GroupId">The server group, for <see cref="GroupMappingTarget.Group"/>.</param>
public sealed record GroupMappingInput(string? Group, GroupMappingTarget Target, string? GroupId = null);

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
/// Identity providers' group mappings (Authentication plan, AU4, and AU12): a group in the
/// provider's claim gives instance admin, or membership of a server group, which in turn gives
/// project roles and the group names environments use. At each sign-in the provider's memberships
/// follow the user's groups: what matches is given, and what the provider gave that no longer
/// matches is taken away. What was given by hand (no <c>Source</c>) is never touched, and a
/// provider's membership changed by hand becomes the hand's.
/// </summary>
/// <remarks>
/// A group whose roles need a seat the license has no room for is skipped, and the user signs in
/// with what fits. The last enabled admin, and a project's last Owner, stay.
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
    /// <exception cref="GearsException">It isn't complete, its server group doesn't exist, or it's there already.</exception>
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
            case GroupMappingTarget.Group:
                var serverGroup = (Key.TryParse(input.GroupId ?? string.Empty, out var groupId) ? db.Find<ServerGroup>(q => q.FirstOrDefault(g => g.Id == groupId)) : null)
                    ?? throw new GearsException(GearsError.Validation, "Choose the group it puts people in.");
                mapping.GroupId = serverGroup.Id.ToString();
                break;
            default:
                throw new GearsException(GearsError.Validation,
                    "A provider's group gives instance admin, or a Gears group. Give the Gears group roles on projects from each project's Members page.");
        }
        if (List(providerId).Any(m => m.Group == mapping.Group && m.Target == mapping.Target && m.GroupId == mapping.GroupId))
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
        foreach (var member in db.Find<ServerGroupMember>(q => q.Where(m => m.Source == source).ToList()).ToList())
        {
            member.Source = null;
            db.Update(member);
        }
        foreach (var member in db.Find<ProjectMember>(q => q.Where(m => m.Source == source).ToList()).ToList())
        {
            member.Source = null;
            db.Update(member);
        }
        foreach (var user in db.Find<GearsUser>(q => q.Where(u => u.AdminSource == source).ToList()).ToList())
        {
            user.AdminSource = null;
            db.Update(user);
        }
        // SCIM (AU9): its groups go; users it turned off stay off, as if turned off by hand.
        var groups = db.Find<ScimGroup>(q => q.Where(g => g.Provider == source).ToList()).ToList();
        var ids = groups.Select(g => g.Id).ToHashSet();
        var members = db.Find<ScimGroupMember>(q => q.ToList()).Where(m => ids.Contains(m.ScimGroupId)).ToList();
        if (members.Count > 0)
            db.Delete<ScimGroupMember>(members);
        if (groups.Count > 0)
            db.Delete<ScimGroup>(groups);
        foreach (var user in db.Find<GearsUser>(q => q.Where(u => u.DisabledBy == source).ToList()).ToList())
        {
            user.DisabledBy = null;
            db.Update(user);
        }
    }

    /// <summary>
    /// Whether the provider's SCIM groups decide what its mappings give (AU9): once it provisions
    /// over SCIM and has sent a group. Until then its groups claim does, at sign-in.
    /// </summary>
    public bool ScimDecides(IdentityProvider provider)
    {
        if (provider.ScimTokenHash is null)
            return false;
        var pid = provider.Id.ToString();
        return db.Find<ScimGroup>(q => q.FirstOrDefault(g => g.Provider == pid)) is not null;
    }

    /// <summary>The names and ids of the provider's SCIM groups the user is in, which its mappings match.</summary>
    public IReadOnlyList<string> ScimGroupsOf(IdentityProvider provider, Key userId)
    {
        var pid = provider.Id.ToString();
        var groups = db.Find<ScimGroup>(q => q.Where(g => g.Provider == pid).ToList()).ToDictionary(g => g.Id);
        return [.. db.Find<ScimGroupMember>(q => q.Where(m => m.UserId == userId).ToList())
            .Where(m => groups.ContainsKey(m.ScimGroupId))
            .SelectMany(m => new[] { groups[m.ScimGroupId].DisplayName, groups[m.ScimGroupId].ExternalId })
            .OfType<string>().Distinct()];
    }

    /// <summary>
    /// The groups the provider's mappings go by at sign-in: the token's groups claim, or its SCIM
    /// groups once those decide (AU9).
    /// </summary>
    public IReadOnlyCollection<string> GroupsAtSignIn(IdentityProvider provider, Key userId, IReadOnlyCollection<string> claimed)
        => ScimDecides(provider) ? ScimGroupsOf(provider, userId) : claimed;

    /// <summary>Brings what the provider gave <paramref name="user"/> in line with their <paramref name="groups"/>.</summary>
    public GroupSyncResult Apply(IdentityProvider provider, GearsUser user, IReadOnlyCollection<string> groups)
    {
        var source = provider.Id.ToString();
        var matched = List(provider.Id).Where(m => groups.Contains(m.Group)).ToList();
        List<string> applied = [];
        List<string> skipped = [];
        var serverGroups = db.Find<ServerGroup>(q => q.ToList()).ToDictionary(g => g.Id.ToString());
        var roles = db.Find<ProjectGroupRole>(q => q.ToList()).ToList();
        var direct = db.Find<ProjectMember>(q => q.ToList()).ToList();
        var groupMembers = db.Find<ServerGroupMember>(q => q.ToList()).ToList();
        List<ProjectMember> Memberships() => [.. direct, .. Projects.Memberships.Through(roles, groupMembers)];

        user = SyncAdmin(user, source, matched.Any(m => m.Target == GroupMappingTarget.Admin), Memberships(), applied, skipped);

        var userId = user.Id;
        var wanted = matched.Where(m => m.Target == GroupMappingTarget.Group && m.GroupId is { } g && serverGroups.ContainsKey(g))
            .Select(m => serverGroups[m.GroupId!]).DistinctBy(g => g.Id).OrderBy(g => g.Name, StringComparer.OrdinalIgnoreCase).ToList();
        foreach (var group in wanted.Where(g => !groupMembers.Any(m => m.GroupId == g.Id && m.UserId == userId)))
        {
            var member = new ServerGroupMember { GroupId = group.Id, UserId = userId, Source = source };
            var before = LicenseService.SeatOf(user, Memberships());
            groupMembers.Add(member);
            try
            {
                licenses.EnsureSeatChange(before, LicenseService.SeatOf(user, Memberships()));
            }
            catch (GearsException e) when (e.Error is GearsError.LicenseLimit or GearsError.LicenseExpired)
            {
                groupMembers.Remove(member);
                skipped.Add($"{group.Name} ({(e.Error == GearsError.LicenseLimit ? "no free seat" : "the license is read-only")})");
                continue;
            }
            db.Insert(member);
            applied.Add(group.Name);
        }
        foreach (var member in groupMembers.Where(m => m.UserId == userId && m.Source == source && wanted.All(g => g.Id != m.GroupId)).ToList())
        {
            var name = serverGroups.TryGetValue(member.GroupId.ToString(), out var group) ? group.Name : "a removed group";
            var before = Memberships();
            groupMembers.Remove(member);
            var lost = db.Find<GearsProject>(q => q.ToList()).FirstOrDefault(p => Projects.Memberships.HasOwner(p.Id, before) && !Projects.Memberships.HasOwner(p.Id, Memberships()));
            if (lost is not null)
            {
                groupMembers.Add(member);
                skipped.Add($"leaving {name} ({lost.Name} would have no Owner)");
                continue;
            }
            db.Delete(member);
            applied.Add($"out of {name}");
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
}
