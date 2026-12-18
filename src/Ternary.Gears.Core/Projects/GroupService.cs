using System.Text.RegularExpressions;
using Ternary.Data;
using Ternary.Gears.Licensing;
using Ternary.Gears.Records;
using Ternary.Gears.Workspaces;

namespace Ternary.Gears.Projects;

/// <summary>A User Group as the Studio shows it: its members' ids, in name order of their users.</summary>
/// <param name="Id">The group's id.</param>
/// <param name="Name">Its name.</param>
/// <param name="Description">What it's for.</param>
/// <param name="Members">Its members' user ids.</param>
public sealed record GroupView(string Id, string Name, string? Description, IReadOnlyList<string> Members);

/// <summary>
/// User Groups (File-Storage-Plan S6a step 1): named sets of a project's members, each
/// environment with its own (decided 2026-11-24). Anyone on the project sees them; Owners make,
/// rename and delete them and change who's in them, as they manage members. A group is given
/// access to pages and models (S6a) and file categories (S6b); the proxy tells the app a caller's
/// groups (<see cref="GroupsOf"/>).
/// </summary>
public sealed partial class GroupService(IDataSourceProvider<IGearsRecord, Key> db, ProjectService projects, EnvironmentService environments,
    LicenseService licenses)
{
    /// <summary>An environment's groups, by name.</summary>
    /// <exception cref="GearsException">No such project or environment, or the user isn't on the project.</exception>
    public IReadOnlyList<GroupView> List(GearsUser user, Key projectId, EnvironmentSlug slug)
    {
        var project = projects.Get(user, projectId).Project;
        environments.Info(project, slug);
        var groups = Groups(project.Id, slug);
        var members = db.Find<GearsGroupMember>(q => q.ToList());
        return [.. groups.OrderBy(g => g.Name, StringComparer.OrdinalIgnoreCase)
            .Select(g => View(g, members.Where(m => m.GroupId == g.Id)))];
    }

    /// <summary>Makes a group in an environment. Owners only.</summary>
    /// <exception cref="GearsException">Its name isn't acceptable, or the environment has a group by that name.</exception>
    public GroupView Add(GearsUser caller, Key projectId, EnvironmentSlug slug, string name, string? description)
    {
        var project = Owned(caller, projectId, slug);
        var cleaned = CheckName(name);
        if (Groups(project.Id, slug).Any(g => string.Equals(g.Name, cleaned, StringComparison.OrdinalIgnoreCase)))
            throw new GearsException(GearsError.Conflict, $"{environments.Info(project, slug).Name} already has a group named {cleaned}.");
        var group = db.Insert(new GearsGroup { ProjectId = project.Id, Environment = slug.Value, Name = cleaned, Description = Description(description) });
        return View(group, []);
    }

    /// <summary>Renames a group, or changes what it's for. Owners only.</summary>
    public GroupView Update(GearsUser caller, Key projectId, EnvironmentSlug slug, Key groupId, string name, string? description)
    {
        var project = Owned(caller, projectId, slug);
        var group = Find(project, slug, groupId);
        var cleaned = CheckName(name);
        if (Groups(project.Id, slug).Any(g => g.Id != group.Id && string.Equals(g.Name, cleaned, StringComparison.OrdinalIgnoreCase)))
            throw new GearsException(GearsError.Conflict, $"{environments.Info(project, slug).Name} already has a group named {cleaned}.");
        group.Name = cleaned;
        group.Description = Description(description);
        db.Update(group);
        return View(group, db.Find<GearsGroupMember>(q => q.ToList()).Where(m => m.GroupId == group.Id));
    }

    /// <summary>Deletes a group and its memberships. Owners only.</summary>
    public void Delete(GearsUser caller, Key projectId, EnvironmentSlug slug, Key groupId)
    {
        var project = Owned(caller, projectId, slug);
        var group = Find(project, slug, groupId);
        var members = db.Find<GearsGroupMember>(q => q.ToList()).Where(m => m.GroupId == group.Id).ToList();
        if (members.Count > 0)
            db.Delete<GearsGroupMember>(members);
        // Identity providers' mappings to it (AU4).
        var groupKey = group.Id.ToString();
        var mappings = db.Find<GroupMapping>(q => q.Where(m => m.UserGroupId == groupKey).ToList()).ToList();
        if (mappings.Count > 0)
            db.Delete<GroupMapping>(mappings);
        db.Delete(group);
    }

    /// <summary>Puts a project member in a group. Owners only.</summary>
    /// <exception cref="GearsException">The user isn't on the project.</exception>
    public GroupView AddMember(GearsUser caller, Key projectId, EnvironmentSlug slug, Key groupId, Key userId)
    {
        var project = Owned(caller, projectId, slug);
        var group = Find(project, slug, groupId);
        if (!projects.ListMembers(caller, project.Id).Any(m => m.UserId == userId))
            throw new GearsException(GearsError.Validation, "Only the project's members can be in its groups: add them as a member first.");
        var members = db.Find<GearsGroupMember>(q => q.ToList()).Where(m => m.GroupId == group.Id).ToList();
        if (members.FirstOrDefault(m => m.UserId == userId) is not { } member)
            members.Add(db.Insert(new GearsGroupMember { GroupId = group.Id, UserId = userId }));
        else if (member.Source is not null)
        {
            // Added by hand: an identity provider's mapping no longer decides it.
            member.Source = null;
            db.Update(member);
        }
        return View(group, members);
    }

    /// <summary>Takes a member out of a group. Owners only.</summary>
    public GroupView RemoveMember(GearsUser caller, Key projectId, EnvironmentSlug slug, Key groupId, Key userId)
    {
        var project = Owned(caller, projectId, slug);
        var group = Find(project, slug, groupId);
        var members = db.Find<GearsGroupMember>(q => q.ToList()).Where(m => m.GroupId == group.Id).ToList();
        if (members.FirstOrDefault(m => m.UserId == userId) is { } member)
        {
            db.Delete(member);
            members.Remove(member);
        }
        return View(group, members);
    }

    /// <summary>The groups a user is in, in an environment, by name: what the proxy tells the app.</summary>
    public IReadOnlyList<string> GroupsOf(Key projectId, EnvironmentSlug slug, Key userId)
    {
        var groups = Groups(projectId, slug);
        var mine = db.Find<GearsGroupMember>(q => q.ToList()).Where(m => m.UserId == userId).Select(m => m.GroupId).ToHashSet();
        return [.. groups.Where(g => mine.Contains(g.Id)).Select(g => g.Name).Order(StringComparer.OrdinalIgnoreCase)];
    }

    /// <summary>Whether text is a group's name (as <see cref="Add"/> takes it, trimmed): for the pages and models given to groups.</summary>
    public static bool IsName(string? name)
        => name is { Length: > 0 and <= GearsGroup.NameLength } && name.Trim() == name && NameRule().IsMatch(name);

    private List<GearsGroup> Groups(Key projectId, EnvironmentSlug slug)
        => [.. db.Find<GearsGroup>(q => q.ToList()).Where(g => g.ProjectId == projectId && g.Environment == slug.Value)];

    private GearsProject Owned(GearsUser caller, Key projectId, EnvironmentSlug slug)
    {
        licenses.EnsureWritable();
        var project = projects.Get(caller, projectId, ProjectRole.Owner).Project;
        environments.Info(project, slug);
        return project;
    }

    private GearsGroup Find(GearsProject project, EnvironmentSlug slug, Key groupId)
        => Groups(project.Id, slug).FirstOrDefault(g => g.Id == groupId) ?? throw new GearsException(GearsError.NotFound, "There's no such group here.");

    private static GroupView View(GearsGroup group, IEnumerable<GearsGroupMember> members)
        => new(group.Id.ToString(), group.Name, group.Description, [.. members.Select(m => m.UserId.ToString())]);

    /// <summary>A group's name: 1 to 50 letters, digits, spaces, dashes and underscores, starting with a letter or digit.</summary>
    private static string CheckName(string? name)
    {
        var cleaned = (name ?? "").Trim();
        if (cleaned.Length is 0 or > GearsGroup.NameLength || !NameRule().IsMatch(cleaned))
            throw new GearsException(GearsError.Validation,
                $"A group's name has 1 to {GearsGroup.NameLength} letters, digits, spaces, dashes and underscores, starting with a letter or digit.");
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
