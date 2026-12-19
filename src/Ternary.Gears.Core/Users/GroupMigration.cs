using Ternary.Data;
using Ternary.Gears.Projects;
using Ternary.Gears.Records;

namespace Ternary.Gears.Users;

/// <summary>What <see cref="GroupMigration.Run"/> converted.</summary>
/// <param name="Groups">Per-environment User Groups that became server groups.</param>
/// <param name="Mappings">Identity providers' mappings to project roles or User Groups that now point at server groups.</param>
/// <param name="Memberships">Project roles a provider gave by hand-style membership that now come through its group.</param>
public sealed record GroupMigrationResult(int Groups, int Mappings, int Memberships)
{
    /// <summary>Whether anything was converted.</summary>
    public bool Any => Groups + Mappings + Memberships > 0;
}

/// <summary>
/// Converts what came before groups on the server (Authentication plan, AU12), once, at start:
/// nothing that worked stops working.
/// </summary>
/// <remarks>
/// <list type="bullet">
/// <item>Each per-environment User Group becomes a server group with its members (and their
/// sources). It keeps its name when no other group has it; otherwise it's "Finance (Shop,
/// Production)". Its environment maps its name to it.</item>
/// <item>A provider's mapping to a User Group now puts people in that group's server group.</item>
/// <item>A provider's mappings to project roles become one server group per provider group
/// ("Pocket ID engineering"), which has those roles; the mappings put people in it.</item>
/// <item>A project role a provider gave (its <c>Source</c>) moves into that group: the user is
/// put in it by the provider, and the membership by hand goes.</item>
/// </list>
/// What it converts it removes, so running it again does nothing.
/// </remarks>
public sealed class GroupMigration(IDataSourceProvider<IGearsRecord, Key> db)
{
    /// <summary>Converts what's left to convert.</summary>
    public GroupMigrationResult Run()
    {
        var legacy = db.Find<GearsGroup>(q => q.ToList()).ToList();
        var mappings = db.Find<GroupMapping>(q => q.ToList())
            .Where(m => m.Target is GroupMappingTarget.ProjectRole or GroupMappingTarget.UserGroup).ToList();
        var given = db.Find<ProjectMember>(q => q.ToList()).Where(m => m.Source is not null && !Memberships.ThroughGroup(m)).ToList();
        if (legacy.Count == 0 && mappings.Count == 0 && given.Count == 0)
            return new GroupMigrationResult(0, 0, 0);

        var groups = db.Find<ServerGroup>(q => q.ToList()).ToList();
        var taken = groups.Select(g => g.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var projects = db.Find<GearsProject>(q => q.ToList()).ToDictionary(p => p.Id.ToString());
        var providers = db.Find<IdentityProvider>(q => q.ToList()).ToDictionary(p => p.Id.ToString());
        var members = db.Find<ServerGroupMember>(q => q.ToList()).ToList();

        // 1. Per-environment groups, with their members.
        var converted = new Dictionary<string, ServerGroup>();
        var legacyMembers = db.Find<GearsGroupMember>(q => q.ToList()).ToList();
        var clashes = legacy.GroupBy(g => g.Name, StringComparer.OrdinalIgnoreCase).Where(n => n.Count() > 1 || taken.Contains(n.Key))
            .Select(n => n.Key).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var old in legacy)
        {
            var place = projects.TryGetValue(old.ProjectId.ToString(), out var project) ? $"{project.Name}, {Capitalized(old.Environment)}" : Capitalized(old.Environment);
            var name = clashes.Contains(old.Name) ? GroupService.NameFrom($"{old.Name} ({place})", taken) : GroupService.NameFrom(old.Name, taken);
            var group = db.Insert(new ServerGroup { Name = name, Description = old.Description });
            converted[old.Id.ToString()] = group;
            foreach (var member in legacyMembers.Where(m => m.GroupId == old.Id))
                members.Add(db.Insert(new ServerGroupMember { GroupId = group.Id, UserId = member.UserId, Source = member.Source }));
            if (project is not null)
                db.Insert(new EnvironmentGroupMap { ProjectId = old.ProjectId, Environment = old.Environment, Name = old.Name, GroupId = group.Id });
        }

        // 2. Providers' mappings.
        var forRoles = new Dictionary<(string Provider, string Group), ServerGroup>();
        var roles = db.Find<ProjectGroupRole>(q => q.ToList()).ToList();
        foreach (var mapping in mappings)
        {
            ServerGroup? target = null;
            if (mapping.Target == GroupMappingTarget.UserGroup && mapping.UserGroupId is { } old)
                target = converted.GetValueOrDefault(old);
            else if (mapping.Target == GroupMappingTarget.ProjectRole && mapping.ProjectId is { } projectId && projects.TryGetValue(projectId, out var project))
            {
                if (!forRoles.TryGetValue((mapping.Provider, mapping.Group), out target))
                {
                    var provider = providers.TryGetValue(mapping.Provider, out var p) ? p.Name : "Provider";
                    target = db.Insert(new ServerGroup
                    {
                        Name = GroupService.NameFrom($"{provider} {mapping.Group}", taken),
                        Description = $"Made from {provider}'s group {mapping.Group}, which gave roles on projects."
                    });
                    forRoles[(mapping.Provider, mapping.Group)] = target;
                }
                if (roles.FirstOrDefault(r => r.ProjectId == project.Id && r.GroupId == target.Id) is { } role)
                {
                    if (mapping.Role > role.Role)
                    {
                        role.Role = mapping.Role;
                        db.Update(role);
                    }
                }
                else
                    roles.Add(db.Insert(new ProjectGroupRole { ProjectId = project.Id, GroupId = target.Id, Role = mapping.Role }));
            }
            if (target is null)
            {
                db.Delete(mapping);
                continue;
            }
            var key = target.Id.ToString();
            if (db.Find<GroupMapping>(q => q.ToList()).Any(m => m.Id != mapping.Id && m.Provider == mapping.Provider && m.Group == mapping.Group
                    && m.Target == GroupMappingTarget.Group && m.GroupId == key))
            {
                db.Delete(mapping);
                continue;
            }
            mapping.Target = GroupMappingTarget.Group;
            mapping.GroupId = key;
            mapping.ProjectId = null;
            mapping.UserGroupId = null;
            db.Update(mapping);
        }

        // 3. Project roles a provider gave: through the provider's group for that project now.
        var moved = 0;
        foreach (var member in given)
        {
            var candidates = forRoles.Where(f => f.Key.Provider == member.Source)
                .Select(f => (Group: f.Value, Role: roles.FirstOrDefault(r => r.ProjectId == member.ProjectId && r.GroupId == f.Value.Id)?.Role))
                .Where(c => c.Role is not null).ToList();
            if (candidates.Count == 0)
            {
                // No mapping gives it any more: it's kept as if given by hand.
                member.Source = null;
                db.Update(member);
                continue;
            }
            var chosen = candidates.FirstOrDefault(c => c.Role == member.Role);
            if (chosen.Group is null)
                chosen = candidates.OrderByDescending(c => c.Role).First();
            if (!members.Any(m => m.GroupId == chosen.Group.Id && m.UserId == member.UserId))
                members.Add(db.Insert(new ServerGroupMember { GroupId = chosen.Group.Id, UserId = member.UserId, Source = member.Source }));
            db.Delete(member);
            moved++;
        }

        if (legacyMembers.Count > 0)
            db.Delete<GearsGroupMember>(legacyMembers);
        if (legacy.Count > 0)
            db.Delete<GearsGroup>(legacy);
        return new GroupMigrationResult(legacy.Count, mappings.Count, moved);
    }

    private static string Capitalized(string slug) => slug.Length == 0 ? slug : char.ToUpperInvariant(slug[0]) + slug[1..];
}
