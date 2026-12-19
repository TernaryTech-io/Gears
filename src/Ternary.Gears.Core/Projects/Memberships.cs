using Ternary.Data;
using Ternary.Gears.Records;

namespace Ternary.Gears.Projects;

/// <summary>
/// Who is on which project, with what role (Authentication plan, AU12): the users added by hand,
/// and the members of server groups a project gives a role. A user's role is the highest they
/// have; seats count the same way.
/// </summary>
public static class Memberships
{
    /// <summary>The <see cref="ProjectMember.Source"/> of a membership a group gives: <c>group:{id}</c>.</summary>
    public const string GroupSource = "group:";

    /// <summary>Every membership: the ones added by hand, then one per group role and member.</summary>
    public static List<ProjectMember> Effective(IDataSourceProvider<IGearsRecord, Key> db)
    {
        var direct = db.Find<ProjectMember>(q => q.ToList()).ToList();
        var roles = db.Find<ProjectGroupRole>(q => q.ToList()).ToList();
        return roles.Count == 0 ? direct : [.. direct, .. Through(roles, db.Find<ServerGroupMember>(q => q.ToList()))];
    }

    /// <summary>The memberships <paramref name="roles"/> give <paramref name="members"/>.</summary>
    public static IEnumerable<ProjectMember> Through(IEnumerable<ProjectGroupRole> roles, IEnumerable<ServerGroupMember> members)
    {
        var byGroup = members.ToLookup(m => m.GroupId.ToString());
        foreach (var role in roles)
            foreach (var member in byGroup[role.GroupId.ToString()])
                yield return new ProjectMember { ProjectId = role.ProjectId, UserId = member.UserId, Role = role.Role, Source = GroupSource + role.GroupId };
    }

    /// <summary>The highest role <paramref name="userId"/> has on the project, or <see langword="null"/>.</summary>
    public static ProjectRole? RoleOf(Key userId, Key projectId, IEnumerable<ProjectMember> memberships)
        => memberships.Where(m => m.ProjectId == projectId && m.UserId == userId).Select(m => (ProjectRole?)m.Role).Max();

    /// <summary>Whether the project has an Owner, by hand or through a group.</summary>
    public static bool HasOwner(Key projectId, IEnumerable<ProjectMember> memberships)
        => memberships.Any(m => m.ProjectId == projectId && m.Role == ProjectRole.Owner);

    /// <summary>Whether a membership is one a group gives.</summary>
    public static bool ThroughGroup(ProjectMember member) => member.Source?.StartsWith(GroupSource, StringComparison.Ordinal) == true;
}
