using Ternary.Gears.Licensing;
using Ternary.Gears.Modeling;
using Ternary.Gears.Records;
using Ternary.Gears.Workspaces;

namespace Ternary.Gears.Files;

/// <summary>The project's File Categories at a commit.</summary>
/// <param name="Commit">The commit they were read at; null before the project has a repository.</param>
/// <param name="Categories">The project's own categories, each with its file types.</param>
/// <param name="Reserved">The reserved categories, with the system's file types.</param>
/// <param name="Unplaced">File type models in no category yet (made before categories): the Model Builder places them.</param>
public sealed record FileCategoriesState(string? Commit, IReadOnlyList<FileCategory> Categories, IReadOnlyList<ReservedFileCategory> Reserved, IReadOnlyList<string> Unplaced);

/// <summary>A save: the categories as they are now, or what's wrong with those given (nothing saved).</summary>
public sealed record FileCategoriesSave(FileCategoriesState State, IReadOnlyList<ModelIssue> Issues);

/// <summary>
/// The File Categories page (File-Storage-Plan S6b step 2): the project's categories in
/// <c>.gears/file-categories.json</c>. Like the Converters, a save commits to Development without a
/// build, and environments get it when promoted. The page names and describes categories; the
/// Model Builder puts file types in them.
/// </summary>
public sealed class FileCategoryService(ProjectWorkspace workspace, BuildQueue queue, EnvironmentService environments, LicenseService licenses, FileGrantService grants)
{
    /// <summary>The categories at the head of Development; none before the project has a repository.</summary>
    public async Task<FileCategoriesState> GetAsync(GearsProject project, CancellationToken token = default)
    {
        if (!workspace.Exists(project))
            return new FileCategoriesState(null, [], FileCategories.Reserved, []);
        using (await queue.LockAsync(project, TimeSpan.FromSeconds(30)))
        {
            var file = FileCategories.Read(workspace.Root(project));
            return new FileCategoriesState(await workspace.HeadAsync(project, token), file.Categories, FileCategories.Reserved, Unplaced(project, file));
        }
    }

    /// <summary>
    /// Saves <paramref name="categories"/> as the project's own, in that order. A renamed category
    /// (its <see cref="FileCategory.OriginalName"/>) keeps its file types; one that still holds file
    /// types can't be removed. The file types given are ignored: they're the Model Builder's.
    /// </summary>
    /// <remarks>A project with no repository yet gets one, so its categories can come before its first file type.</remarks>
    public async Task<FileCategoriesSave> SaveAsync(GearsProject project, GearsUser user, IReadOnlyList<FileCategory> categories, CancellationToken token = default)
    {
        licenses.EnsureWritable();
        using (await queue.LockAsync(project, TimeSpan.FromSeconds(30)))
        {
            // Categories can come before the first model save: a file type needs one to be saved.
            await workspace.EnsureCreatedAsync(project, user, null, token);
            var root = workspace.Root(project);
            var head = await workspace.HeadAsync(project, token);
            var current = FileCategories.Read(root);
            FileCategoriesState Unchanged() => new(head, current.Categories, FileCategories.Reserved, Unplaced(project, current));

            // Each keeps the file types of the category it was read as.
            var next = FileCategories.Normalize(new FileCategoriesFile { Categories = [.. categories] });
            Dictionary<string, string> renames = new(StringComparer.Ordinal);
            HashSet<string> kept = new(StringComparer.Ordinal);
            foreach (var category in next.Categories)
            {
                var from = current.Categories.FirstOrDefault(c => c.Name == (string.IsNullOrWhiteSpace(category.OriginalName) ? category.Name : category.OriginalName.Trim()));
                category.FileTypes = from is null ? [] : [.. from.FileTypes];
                category.OriginalName = null;
                if (from is null)
                    continue;
                kept.Add(from.Name);
                if (from.Name != category.Name)
                    renames[from.Name] = category.Name;
            }
            var issues = FileCategories.Validate(next);
            foreach (var removed in current.Categories.Where(c => !kept.Contains(c.Name) && c.FileTypes.Count > 0))
                issues.Add(new("categories", $"{removed.Name} still holds {string.Join(", ", removed.FileTypes)}: give {(removed.FileTypes.Count == 1 ? "it" : "them")} another category in the Model Builder first."));
            if (issues.Count > 0)
                return new FileCategoriesSave(Unchanged(), issues);

            var lines = FileCategories.Describe(current, next, renames);
            if (lines.Count == 0 && FileCategories.Same(current, next))
                return new FileCategoriesSave(Unchanged(), []);
            FileCategories.Write(root, next);
            var title = lines.Count == 1 ? $"File Categories: {lines[0]}" : "Save the File Categories";
            var message = lines.Count <= 1 ? title : $"{title}\n\n{string.Join("\n", lines.Select(l => $"- {l}"))}";
            var commit = await workspace.CommitAsync(project, user, message, null, token);
            // Like the Converters, these need no build or database change.
            if (commit != head && environments.Info(project, EnvironmentSlug.Development).AppliedCommit == head)
                environments.MarkApplied(project, EnvironmentSlug.Development, commit);
            // Development's grants follow a renamed category. Another environment's keep the old name once
            // it's promoted: shown there as for a category it doesn't have, for an Owner to give again.
            grants.Rename(project, renames);
            // Development's app reads the categories from its database, so it's in step at once (S6b step 4b).
            await grants.WriteCategoriesAsync(project, EnvironmentSlug.Development, commit, token);
            return new FileCategoriesSave(new(commit, next.Categories, FileCategories.Reserved, Unplaced(project, next)), []);
        }
    }

    /// <summary>The file type models in no category.</summary>
    private List<string> Unplaced(GearsProject project, FileCategoriesFile file)
    {
        if (!File.Exists(Path.Combine(workspace.Root(project), ProjectWorkspace.SpecPath)))
            return [];
        var placed = file.Categories.SelectMany(c => c.FileTypes).ToHashSet(StringComparer.Ordinal);
        return [.. ModelMapper.Read(workspace.ReadSpec(project)).Models.Where(m => m.FileType && !placed.Contains(m.Name)).Select(m => m.Name).Order(StringComparer.Ordinal)];
    }
}
