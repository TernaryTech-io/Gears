using Ternary.Data;
using Ternary.Gears.Projects;
using Ternary.Gears.Records;

namespace Ternary.Gears.Querying;

/// <summary>A saved query as the caller sees it.</summary>
/// <param name="Query">The record.</param>
/// <param name="OwnerName">Its author's name.</param>
/// <param name="Mine">Whether the caller saved it.</param>
/// <param name="CanEdit">Whether the caller may change or delete it: its author, or a project Owner for a shared query.</param>
public sealed record SavedQueryView(SavedQuery Query, string OwnerName, bool Mine, bool CanEdit);

/// <summary>What to save: a new query, or the new state of one.</summary>
/// <param name="Name">Its name.</param>
/// <param name="Shared">Whether every member sees it.</param>
/// <param name="Mode">The builder or the editor.</param>
/// <param name="Definition">Builder JSON or editor text.</param>
public sealed record SavedQueryInput(string Name, bool Shared, SavedQueryMode Mode, string Definition);

/// <summary>
/// Queries saved on a project's query page. Each is its author's until shared; any member sees a
/// shared one, and its author or a project Owner may change it.
/// </summary>
public sealed class SavedQueryService(IDataSourceProvider<IGearsRecord, Key> db, TimeProvider clock)
{
    /// <summary>The caller's queries and the shared ones, by name.</summary>
    public IReadOnlyList<SavedQueryView> List(ProjectAccess access, GearsUser user)
    {
        var owners = db.Find<GearsUser>(q => q.ToList()).ToDictionary(u => u.Id.ToString(), u => u.Name);
        return [.. db.Find<SavedQuery>(q => q.ToList())
            .Where(q => q.ProjectId == access.Project.Id && (q.Shared || q.OwnerId == user.Id))
            .OrderBy(q => q.Name, StringComparer.CurrentCultureIgnoreCase)
            .Select(q => View(q, access, user, owners))];
    }

    /// <summary>The queries a page's components can use: the shared ones made in the builder, by name.</summary>
    public IReadOnlyList<SavedQuery> ForPages(GearsProject project)
        => [.. db.Find<SavedQuery>(q => q.ToList())
            .Where(q => q.ProjectId == project.Id && q.Shared && q.Mode == SavedQueryMode.Builder)
            .OrderBy(q => q.Name, StringComparer.CurrentCultureIgnoreCase)];

    /// <summary>One of <see cref="ForPages"/>; <see langword="null"/> when there's no such query, or it's private or written in the editor.</summary>
    public SavedQuery? ForPage(GearsProject project, string id)
        => Key.TryParse(id, out var key) ? ForPages(project).FirstOrDefault(q => q.Id == key) : null;

    /// <summary>Saves a new query as the caller's.</summary>
    public SavedQueryView Create(ProjectAccess access, GearsUser user, SavedQueryInput input)
    {
        var record = db.Insert(Apply(new SavedQuery { ProjectId = access.Project.Id, OwnerId = user.Id }, input));
        return View(record, access, user, null);
    }

    /// <summary>Saves a query's new state.</summary>
    /// <exception cref="GearsException">It doesn't exist for the caller, or they can't change it.</exception>
    public SavedQueryView Update(ProjectAccess access, GearsUser user, Key queryId, SavedQueryInput input)
    {
        var record = Editable(access, user, queryId);
        db.Update(Apply(record, input));
        return View(record, access, user, null);
    }

    /// <summary>Deletes a query.</summary>
    /// <exception cref="GearsException">It doesn't exist for the caller, or they can't change it.</exception>
    public void Delete(ProjectAccess access, GearsUser user, Key queryId) => db.Delete(Editable(access, user, queryId));

    private SavedQuery Editable(ProjectAccess access, GearsUser user, Key queryId)
    {
        var record = db.Find<SavedQuery>(q => q.ToList())
            .FirstOrDefault(q => q.Id == queryId && q.ProjectId == access.Project.Id && (q.Shared || q.OwnerId == user.Id))
            ?? throw new GearsException(GearsError.NotFound, "No such query.");
        if (!CanEdit(record, access, user))
            throw new GearsException(GearsError.Forbidden, "Only its author or a project owner can change a shared query.");
        return record;
    }

    private SavedQuery Apply(SavedQuery record, SavedQueryInput input)
    {
        if (string.IsNullOrWhiteSpace(input.Name))
            throw new GearsException(GearsError.Validation, "Name the query.");
        if (string.IsNullOrWhiteSpace(input.Definition))
            throw new GearsException(GearsError.Validation, "There's no query to save.");
        record.Name = input.Name.Trim();
        record.Shared = input.Shared;
        record.Mode = input.Mode;
        record.Definition = input.Definition;
        record.Updated = clock.GetUtcNow().UtcDateTime;
        return record;
    }

    private static bool CanEdit(SavedQuery query, ProjectAccess access, GearsUser user)
        => query.OwnerId == user.Id || access.Role == ProjectRole.Owner;

    private SavedQueryView View(SavedQuery query, ProjectAccess access, GearsUser user, Dictionary<string, string>? owners)
    {
        var owner = query.OwnerId == user.Id ? user.Name
            : owners?.GetValueOrDefault(query.OwnerId.ToString()) ?? db.Find<GearsUser>(q => q.ToList()).FirstOrDefault(u => u.Id == query.OwnerId)?.Name ?? "Someone";
        return new SavedQueryView(query, owner, query.OwnerId == user.Id, CanEdit(query, access, user));
    }
}
