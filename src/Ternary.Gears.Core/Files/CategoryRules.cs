using Ternary.Data;
using Ternary.Gears.Records;

namespace Ternary.Gears.Files;

/// <summary>Who's using the files: their role in the project and their User Groups in the environment.</summary>
/// <param name="Role">Their role.</param>
/// <param name="Groups">Their groups' names in the environment.</param>
/// <param name="Submitting">
/// Someone who only views, uploading into a form that lets them submit it (Authentication plan
/// AU11): they may add files as well as see them, and nothing more. Category grants still apply.
/// </param>
public sealed record FileCaller(ProjectRole Role, IReadOnlyList<string> Groups, bool Submitting = false);

/// <summary>
/// File Category grants enforced in the catalog (File-Storage-Plan S6b step 4), for one caller.
/// A file's category comes from its type (<see cref="FileCategories.CategoryOf"/>). A category with
/// no grants works by roles alone; with grants, the caller needs one, to their role or a group, and
/// their role still caps it: a Viewer only sees. Builders and up aren't limited, nor is code that
/// opens the catalog with no caller (automation, service keys). Folders have no category: a Viewer
/// changes none, an Editor any.
/// </summary>
public sealed class CategoryRules : IFileRules
{
    private readonly FileCaller _caller;
    private readonly FileCategoriesFile _categories;
    private readonly Dictionary<string, IReadOnlyList<FileGrantView>> _byCategory;
    private readonly HashSet<string> _groups;

    private CategoryRules(FileCaller caller, FileCategoriesFile categories, IReadOnlyList<FileGrantView> grants, IReadOnlyList<string> grantCategories)
    {
        _caller = caller;
        _categories = categories;
        _groups = new HashSet<string>(caller.Groups, StringComparer.OrdinalIgnoreCase);
        _byCategory = new(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < grants.Count; i++)
        {
            var category = grantCategories[i];
            if (!_byCategory.TryGetValue(category, out var list))
                _byCategory[category] = list = new List<FileGrantView>();
            ((List<FileGrantView>)list).Add(grants[i]);
        }
    }

    /// <summary>
    /// The rules for <paramref name="caller"/>, from the environment's categories and grants (each
    /// grant with the category it's for). None for no caller, or one who's a Builder or up.
    /// </summary>
    public static IFileRules For(FileCaller? caller, FileCategoriesFile categories, IEnumerable<(string Category, FileGrantView Grant)> grants)
    {
        if (caller is null || caller.Role >= ProjectRole.Builder)
            return FileRules.None;
        var list = grants.ToList();
        return new CategoryRules(caller, categories, [.. list.Select(g => g.Grant)], [.. list.Select(g => g.Category)]);
    }

    /// <summary>What the caller may do in a category: their grants', capped by their role; with no grants there, their role's.</summary>
    public FilePermissions In(string? category)
    {
        var cap = Cap(_caller);
        if (category is null || !_byCategory.TryGetValue(category, out var grants))
            return cap;
        var role = _caller.Role.ToString();
        var mine = grants.Where(g => g.Kind == GranteeKind.Role ? string.Equals(g.Grantee, role, StringComparison.OrdinalIgnoreCase) : _groups.Contains(g.Grantee))
            .Select(g => g.Permissions).ToList();
        return new FilePermissions(
            cap.See && mine.Any(p => p.See), cap.Add && mine.Any(p => p.Add), cap.Change && mine.Any(p => p.Change),
            cap.Move && mine.Any(p => p.Move), cap.Delete && mine.Any(p => p.Delete), cap.ManageHolds && mine.Any(p => p.ManageHolds));
    }

    /// <summary>A file type's category: a reserved one's, the project's, or null for a type in none (roles alone).</summary>
    public string? CategoryOf(string? fileType) => FileCategories.CategoryOf(_categories, fileType);

    /// <inheritdoc/>
    public void Check(FileChange change)
    {
        // Folders have no category.
        if (change.Target is FolderRecord || change.Action == FileAction.CreateFolder)
        {
            if (_caller.Role < ProjectRole.Editor)
                throw Refused(change, null, "change folders");
            return;
        }
        if (change.Action == FileAction.Purge)
            throw new FileRuleException("Only Builders and up purge files.");
        var category = CategoryOf(change.FileType);
        switch (change.Action)
        {
            case FileAction.Read:
                Need(change, category, In(category).See, "see");
                break;
            case FileAction.Upload:
                Need(change, category, In(category).Add, "add");
                break;
            case FileAction.ChangeDetails when !string.Equals(change.FormerType, change.FileType, StringComparison.Ordinal):
                // A classification: out of its old category, into its new one.
                var former = CategoryOf(change.FormerType);
                Need(change, former, In(former).Change, "change");
                if (!string.Equals(former, category, StringComparison.OrdinalIgnoreCase))
                    Need(change, category, In(category).Add, "add");
                break;
            case FileAction.ChangeDetails or FileAction.Rename or FileAction.Replace or FileAction.Link or FileAction.Unlink:
                Need(change, category, In(category).Change, "change");
                break;
            case FileAction.Move:
                Need(change, category, In(category).Move, "move");
                break;
            case FileAction.Copy:
                // A copy is a new file of the same type: seen where it is, added where it goes.
                Need(change, category, In(category).See, "see");
                Need(change, category, In(category).Add, "add");
                break;
            case FileAction.Transfer:
                // A move to another storage: moved out, and added in.
                Need(change, category, In(category).Move, "move");
                Need(change, category, In(category).Add, "add");
                break;
            case FileAction.Delete or FileAction.Restore:
                Need(change, category, In(category).Delete, "delete");
                break;
        }
    }

    /// <inheritdoc/>
    public FileVisibility Visible(string storage)
    {
        var all = FileCategories.Reserved.Select(r => r.Name).Concat(_categories.Categories.Select(c => c.Name)).ToList();
        if (all.All(c => In(c).See))
            return FileVisibility.All;
        var types = FileCategories.Reserved.Where(r => r.Name != FileCategories.Unclassified && In(r.Name).See).SelectMany(r => r.FileTypes)
            .Concat(_categories.Categories.Where(c => In(c.Name).See).SelectMany(c => c.FileTypes));
        return FileVisibility.Of(types, unclassified: In(FileCategories.Unclassified).See);
    }

    private static FilePermissions Cap(FileCaller caller) => caller.Role >= ProjectRole.Editor
        ? new FilePermissions(true, true, true, true, true, true)
        : new FilePermissions(true, caller.Submitting, false, false, false, false);

    private void Need(FileChange change, string? category, bool allowed, string verb)
    {
        if (!allowed)
            throw Refused(change, category, verb);
    }

    private FileRuleException Refused(FileChange change, string? category, string verb)
    {
        var name = (change.Target as FileRecord)?.FileName;
        var where = category is null ? "" : $" in {category}";
        return _caller.Role < ProjectRole.Editor && verb != "see"
            ? new FileRuleException($"Viewers only see files: you can't {verb} {name ?? "files"}{where}.")
            : new FileRuleException($"Your groups don't let you {verb} {(name is null ? "files" : name)}{where}.");
    }
}
