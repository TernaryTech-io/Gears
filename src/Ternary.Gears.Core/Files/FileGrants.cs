using Ternary.Gears.Licensing;
using Ternary.Gears.Projects;
using Ternary.Gears.Records;
using Ternary.Gears.Vault;
using Ternary.Gears.Workspaces;

namespace Ternary.Gears.Files;

/// <summary>Who a grant is given to.</summary>
public enum GranteeKind
{
    /// <summary>A User Group of the environment, by name.</summary>
    Group,
    /// <summary>A role below Builder: Viewer or Editor.</summary>
    Role
}

/// <summary>What a File Category grant allows (File-Storage-Plan S6b decision 2).</summary>
/// <param name="See">List, get and read the category's files, and their links.</param>
/// <param name="Add">Upload files into it, or classify a file into it.</param>
/// <param name="Change">Change its files' metadata, tags, type and links; rename them; replace their content.</param>
/// <param name="Move">Move its files to another folder.</param>
/// <param name="Delete">Delete (hide) and restore its files.</param>
/// <param name="ManageHolds">Put its files on hold and release them (enforced from S9).</param>
public sealed record FilePermissions(bool See, bool Add, bool Change, bool Move, bool Delete, bool ManageHolds)
{
    /// <summary>Whether it allows anything.</summary>
    public bool Any => See || Add || Change || Move || Delete || ManageHolds;
}

/// <summary>A grant: what a group or a role may do with a category's files in an environment.</summary>
/// <param name="Grantee">The group's or role's name.</param>
/// <param name="Kind">A group or a role.</param>
/// <param name="Permissions">What it may do.</param>
/// <param name="UpdatedAt">When it was last changed (UTC); null for one being saved.</param>
/// <param name="UpdatedBy">Who last changed it: their name; null for one being saved.</param>
public sealed record FileGrantView(string Grantee, GranteeKind Kind, FilePermissions Permissions, DateTime? UpdatedAt = null, string? UpdatedBy = null);

/// <summary>A category's grants in an environment.</summary>
/// <param name="Category">The category's name.</param>
/// <param name="Reserved">Whether it's a reserved category.</param>
/// <param name="Known">Whether the environment has the category (at its commit); grants for one it doesn't have are kept but do nothing.</param>
/// <param name="Grants">Its grants; none means roles alone decide.</param>
public sealed record CategoryGrants(string Category, bool Reserved, bool Known, IReadOnlyList<FileGrantView> Grants);

/// <summary>An environment's grants, or why they can't be read (no database yet).</summary>
public sealed record FileGrantsState(bool Available, string? Message, IReadOnlyList<CategoryGrants> Categories);

/// <summary>
/// File Category grants per environment (File-Storage-Plan S6b step 3): kept in the
/// environment's Project Database beside the vault (<see cref="FileGrant"/>), so its app reads the
/// same table. Owners give them, as they manage groups; anyone on the project sees them. A category
/// with no grants works by roles alone; with grants they narrow the roles below Builder.
/// </summary>
public sealed class FileGrantService(ProjectVault vault, ProjectWorkspace workspace, EnvironmentService environments, LicenseService licenses,
    Ternary.Data.IDataSourceProvider<IGearsRecord, Ternary.Data.Key> db)
{
    /// <summary>The roles a grant can name.</summary>
    public static IReadOnlyList<ProjectRole> GrantableRoles { get; } = [ProjectRole.Viewer, ProjectRole.Editor];

    /// <summary>The environment's categories (the reserved ones first), each with its grants, and grants for categories it doesn't have.</summary>
    public async Task<FileGrantsState> ListAsync(GearsProject project, EnvironmentSlug slug, CancellationToken token = default)
    {
        var categories = await CategoriesAsync(project, slug, token);
        List<FileGrant> grants;
        try
        {
            grants = Read(project, slug);
        }
        catch (GearsException e) when (e.Error == GearsError.Validation)
        {
            return new FileGrantsState(false, e.Message, [.. categories.Select(c => new CategoryGrants(c, FileCategories.IsReserved(c), true, []))]);
        }
        var names = UserNames();
        List<CategoryGrants> listed = [.. categories.Select(c => new CategoryGrants(c, FileCategories.IsReserved(c), true,
            [.. grants.Where(g => string.Equals(g.Category, c, StringComparison.OrdinalIgnoreCase)).OrderBy(g => g.GranteeKind).ThenBy(g => g.Grantee, StringComparer.OrdinalIgnoreCase).Select(g => View(g, names))]))];
        // Grants for a category this environment doesn't have (renamed or removed): kept, shown, and doing nothing.
        foreach (var orphan in grants.Where(g => !categories.Contains(g.Category, StringComparer.OrdinalIgnoreCase)).GroupBy(g => g.Category, StringComparer.OrdinalIgnoreCase))
            listed.Add(new CategoryGrants(orphan.First().Category, false, false, [.. orphan.Select(g => View(g, names))]));
        return new FileGrantsState(true, null, listed);
    }

    /// <summary>
    /// Sets a category's grants in the environment, replacing those it had. Grants that allow
    /// nothing are dropped; with none left, roles alone decide. The category must be one the
    /// environment has, or one whose grants are kept though it doesn't (to clear them).
    /// </summary>
    /// <exception cref="GearsException">A grant names no group or role it can (<see cref="GearsError.Validation"/>), or there's no such category.</exception>
    public async Task<CategoryGrants> SaveAsync(GearsProject project, GearsUser user, EnvironmentSlug slug, string category, IReadOnlyList<FileGrantView> grants,
        CancellationToken token = default)
    {
        licenses.EnsureWritable();
        category = (category ?? "").Trim();
        var categories = await CategoriesAsync(project, slug, token);
        var known = categories.FirstOrDefault(c => string.Equals(c, category, StringComparison.OrdinalIgnoreCase));
        var kept = known is null ? Read(project, slug).FirstOrDefault(g => string.Equals(g.Category, category, StringComparison.OrdinalIgnoreCase))?.Category : null;
        var name = known ?? kept ?? throw new GearsException(GearsError.NotFound, $"There's no File Category named {category} in {environments.Info(project, slug).Name}.");
        if (known is null && grants.Any(g => g.Permissions.Any))
            throw new GearsException(GearsError.Validation, $"{name} isn't a File Category in {environments.Info(project, slug).Name}: its grants can only be cleared.");

        List<FileGrantView> wanted = [];
        foreach (var grant in grants.Where(g => g.Permissions.Any))
        {
            var grantee = (grant.Grantee ?? "").Trim();
            if (grant.Kind == GranteeKind.Role)
            {
                if (!Enum.TryParse<ProjectRole>(grantee, ignoreCase: true, out var role) || !GrantableRoles.Contains(role))
                    throw new GearsException(GearsError.Validation, $"{grantee} isn't a role a grant can name: Viewer or Editor (Builders and up aren't limited).");
                grantee = role.ToString();
            }
            else if (!GroupService.IsName(grantee))
                throw new GearsException(GearsError.Validation, $"{grantee} isn't a group's name.");
            if (wanted.Any(w => w.Kind == grant.Kind && string.Equals(w.Grantee, grantee, StringComparison.OrdinalIgnoreCase)))
                throw new GearsException(GearsError.Validation, $"{grantee} is given {name} twice: give it one grant.");
            wanted.Add(grant with { Grantee = grantee });
        }

        var now = DateTime.UtcNow;
        vault.Use(project, slug, source =>
        {
            foreach (var old in source.Query<FileGrant>(q => q.ToList()).Where(g => string.Equals(g.Category, name, StringComparison.OrdinalIgnoreCase)).ToList())
                source.Delete(old);
            foreach (var grant in wanted)
                source.Insert(new FileGrant
                {
                    Category = name, Grantee = grant.Grantee, GranteeKind = grant.Kind.ToString(),
                    See = grant.Permissions.See, Add = grant.Permissions.Add, Change = grant.Permissions.Change, Move = grant.Permissions.Move,
                    Delete = grant.Permissions.Delete, ManageHolds = grant.Permissions.ManageHolds, UpdatedAt = now, UpdatedBy = (string)user.Id
                });
            return 0;
        });
        var names = UserNames();
        return new CategoryGrants(name, FileCategories.IsReserved(name), known is not null,
            [.. Read(project, slug).Where(g => g.Category == name).OrderBy(g => g.GranteeKind).ThenBy(g => g.Grantee, StringComparer.OrdinalIgnoreCase).Select(g => View(g, names))]);
    }

    /// <summary>Moves a renamed category's grants in Development (the categories page renames there). Nothing happens before its database exists.</summary>
    public void Rename(GearsProject project, IReadOnlyDictionary<string, string> renames)
    {
        if (renames.Count == 0)
            return;
        try
        {
            vault.Use(project, EnvironmentSlug.Development, source =>
            {
                foreach (var grant in source.Query<FileGrant>(q => q.ToList()).ToList())
                    if (renames.TryGetValue(grant.Category, out var now))
                    {
                        grant.Category = now;
                        source.Update(grant);
                    }
                return 0;
            });
        }
        catch (GearsException e) when (e.Error == GearsError.Validation)
        {
            // No database yet: there are no grants to move.
        }
    }

    /// <summary>
    /// Writes the environment's categories into its Project Database (<see cref="FileCategoryRow"/>,
    /// S6b step 4b), so its app matches file types to grants: those at <paramref name="commit"/>
    /// (an app's start), or at the environment's own (Development's head). Nothing happens before
    /// it has a database. Returns why it couldn't, or null.
    /// </summary>
    public async Task<string?> WriteCategoriesAsync(GearsProject project, EnvironmentSlug slug, string? commit = null, CancellationToken token = default)
    {
        FileCategoriesFile file;
        if (commit is null)
            file = await CategoriesFileAsync(project, slug, token);
        else
        {
            var bytes = await workspace.ReadBytesAtAsync(project, commit, FileCategories.Path, token);
            file = FileCategories.Parse(bytes is null ? null : System.Text.Encoding.UTF8.GetString(bytes));
        }
        try
        {
            vault.Use(project, slug, source =>
            {
                var rows = source.Query<FileCategoryRow>(q => q.ToList()).ToList();
                var wanted = file.Categories.Select(c => (c.Name, Types: string.Join("\n", c.FileTypes))).ToList();
                if (rows.Count == wanted.Count && rows.OrderBy(r => r.Category, StringComparer.Ordinal).Select(r => (r.Category, r.FileTypes))
                        .SequenceEqual(wanted.OrderBy(w => w.Name, StringComparer.Ordinal)))
                    return 0;
                foreach (var row in rows)
                    source.Delete(row);
                foreach (var (name, types) in wanted)
                    source.Insert(new FileCategoryRow { Category = name, FileTypes = types });
                return 0;
            });
            return null;
        }
        catch (GearsException e) when (e.Error == GearsError.Validation)
        {
            return e.Message;
        }
    }

    /// <summary>The environment's grants as stored, for keeping them across a recreate of its database. Empty when they can't be read.</summary>
    internal IReadOnlyList<FileGrant> Keep(GearsProject project, EnvironmentSlug slug)
    {
        try
        {
            return Read(project, slug);
        }
        catch (GearsException)
        {
            return [];
        }
    }

    /// <summary>Writes kept grants back after a recreate. Returns how many were written.</summary>
    internal int PutBack(GearsProject project, EnvironmentSlug slug, IReadOnlyList<FileGrant> kept)
        => kept.Count == 0 ? 0 : vault.Use(project, slug, source =>
        {
            foreach (var grant in kept)
                source.Insert(new FileGrant
                {
                    Category = grant.Category, Grantee = grant.Grantee, GranteeKind = grant.GranteeKind, See = grant.See, Add = grant.Add, Change = grant.Change,
                    Move = grant.Move, Delete = grant.Delete, ManageHolds = grant.ManageHolds, UpdatedAt = ProjectFiles.Utc(grant.UpdatedAt), UpdatedBy = grant.UpdatedBy
                });
            return kept.Count;
        });

    /// <summary>The environment's categories at its commit: the reserved ones, then the project's (Development's at its head).</summary>
    public async Task<IReadOnlyList<string>> CategoriesAsync(GearsProject project, EnvironmentSlug slug, CancellationToken token = default)
        => [.. FileCategories.Reserved.Select(r => r.Name), .. (await CategoriesFileAsync(project, slug, token)).Categories.Select(c => c.Name)];

    /// <summary>The project's categories file as the environment has it: Development's at its head, another's at its applied commit.</summary>
    public async Task<FileCategoriesFile> CategoriesFileAsync(GearsProject project, EnvironmentSlug slug, CancellationToken token = default)
    {
        if (!workspace.Exists(project))
            return new();
        var commit = slug.IsDevelopment ? await workspace.HeadAsync(project, token) : environments.Info(project, slug).AppliedCommit;
        if (commit is null)
            return new();
        var bytes = await workspace.ReadBytesAtAsync(project, commit, FileCategories.Path, token);
        return FileCategories.Parse(bytes is null ? null : System.Text.Encoding.UTF8.GetString(bytes));
    }

    /// <summary>
    /// The catalog rules for <paramref name="caller"/> in the environment (S6b step 4): its
    /// categories and grants. None for no caller (automation, service keys) or a Builder and up.
    /// Before the environment has a database there are no grants, so roles alone decide.
    /// </summary>
    public async Task<Ternary.Data.IFileRules> RulesAsync(GearsProject project, EnvironmentSlug slug, FileCaller? caller, CancellationToken token = default)
    {
        if (caller is null || caller.Role >= ProjectRole.Builder)
            return Ternary.Data.FileRules.None;
        List<FileGrant> stored;
        try
        {
            stored = Read(project, slug);
        }
        catch (GearsException e) when (e.Error == GearsError.Validation)
        {
            stored = [];
        }
        return CategoryRules.For(caller, await CategoriesFileAsync(project, slug, token), stored.Select(g => (g.Category, View(g, Empty))));
    }

    private static readonly IReadOnlyDictionary<string, string> Empty = new Dictionary<string, string>();

    private List<FileGrant> Read(GearsProject project, EnvironmentSlug slug)
        => vault.Use(project, slug, source => source.Query<FileGrant>(q => q.ToList()).ToList());

    private Dictionary<string, string> UserNames()
        => db.Find<GearsUser>(q => q.ToList()).ToDictionary(u => (string)u.Id, u => string.IsNullOrWhiteSpace(u.Name) ? u.Email : u.Name, StringComparer.Ordinal);

    private static FileGrantView View(FileGrant grant, IReadOnlyDictionary<string, string> names)
        => new(grant.Grantee, Enum.TryParse<GranteeKind>(grant.GranteeKind, out var kind) ? kind : GranteeKind.Group,
            new FilePermissions(grant.See, grant.Add, grant.Change, grant.Move, grant.Delete, grant.ManageHolds),
            ProjectFiles.Utc(grant.UpdatedAt), grant.UpdatedBy is { } by && names.TryGetValue(by, out var name) ? name : grant.UpdatedBy);
}
