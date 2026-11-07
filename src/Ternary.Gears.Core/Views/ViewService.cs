using Ternary.Gears.Licensing;
using Ternary.Gears.Modeling;
using Ternary.Gears.Records;
using Ternary.Gears.Workspaces;

namespace Ternary.Gears.Views;

/// <summary>A project's views at a commit, and what's wrong with them.</summary>
/// <param name="Commit">The commit they were read at; <see langword="null"/> before the first save.</param>
/// <param name="Views">The views and pages, by name.</param>
/// <param name="Issues">What doesn't fit the model at that commit.</param>
public sealed record ViewSet(string? Commit, IReadOnlyList<ViewDefinition> Views, IReadOnlyList<ViewIssue> Issues);

/// <summary>
/// The view builder's storage: views and pages in <c>.gears/views/</c>, committed to Development
/// like model saves. A save needs no build: views are read by the app runtime at each
/// environment's commit, and promoted with it.
/// </summary>
public sealed class ViewService(ProjectWorkspace workspace, BuildQueue queue, EnvironmentService environments, LicenseService licenses)
{
    /// <summary>The views at the head of Development, checked against its model.</summary>
    public async Task<ViewSet> ListAsync(GearsProject project, CancellationToken token = default)
    {
        if (!workspace.Exists(project))
            return new ViewSet(null, [], []);
        using (await queue.LockAsync(project, TimeSpan.FromSeconds(30)))
            return await HeadAsync(project, token);
    }

    /// <summary>
    /// The model and views an environment's app runs: Development's head, or the commit applied to
    /// Testing or Production. <see langword="null"/> when nothing is deployed there.
    /// </summary>
    public async Task<(ModelDocument Model, ViewSet Views)?> ForEnvironmentAsync(GearsProject project, EnvironmentSlug environment, CancellationToken token = default)
    {
        if (!workspace.Exists(project))
            return null;
        if (environment == EnvironmentSlug.Development)
        {
            using (await queue.LockAsync(project, TimeSpan.FromSeconds(30)))
            {
                var head = await HeadAsync(project, token);
                return (ModelMapper.Read(workspace.ReadSpec(project), head.Commit), head);
            }
        }
        if (environments.Info(project, environment).AppliedCommit is not { } commit)
            return null;
        var model = ModelMapper.Read(await workspace.ReadSpecAtAsync(project, commit, token), commit);
        var files = await workspace.ReadFilesAtAsync(project, commit, ViewRules.Folder, token);
        var views = files.Select(f => ViewRules.Parse(f.Text, f.Path)).ToList();
        return (model, new ViewSet(commit, views, ViewRules.Validate(views, model, project.Provider)));
    }

    /// <summary>
    /// Saves a view or page and commits it to Development: a new one when <paramref name="originalName"/>
    /// is <see langword="null"/>, otherwise the one by that name (renamed if the names differ, and the
    /// views that used it follow).
    /// </summary>
    /// <exception cref="GearsException">The view doesn't fit the model (<see cref="GearsError.Validation"/>), or its name is taken.</exception>
    public async Task<ViewSet> SaveAsync(GearsProject project, GearsUser user, ViewDefinition view, string? originalName, CancellationToken token = default)
    {
        licenses.EnsureWritable();
        view.Name = view.Name.Trim();
        return await ChangeAsync(project, user, views =>
        {
            var replaced = originalName ?? view.Name;
            if (!string.Equals(originalName, view.Name, StringComparison.OrdinalIgnoreCase) && views.Any(v => string.Equals(v.Name, view.Name, StringComparison.OrdinalIgnoreCase)))
                throw new GearsException(GearsError.Conflict, $"There's already a view or page named {view.Name}.");
            // The menu names both builders' pages, so their names can't meet.
            if (Pages.PageService.Names(workspace.Root(project)).Contains(view.Name, StringComparer.OrdinalIgnoreCase))
                throw new GearsException(GearsError.Conflict, $"There's already a page named {view.Name} in the Page Builder.");
            var index = views.FindIndex(v => string.Equals(v.Name, replaced, StringComparison.OrdinalIgnoreCase));
            if (index >= 0)
                views[index] = view;
            else
                views.Add(view);
            Action<string>? then = null;
            if (originalName is not null && !string.Equals(originalName, view.Name, StringComparison.Ordinal))
            {
                Rename(views, originalName, view.Name);
                // A renamed page keeps its place in the Application's menu.
                if (view is PageView)
                    then = root => AppBuilderService.UpdateMenu(root, menu => AppBuilderRules.RenamePage(menu, originalName, view.Name));
            }
            return ([view.Name], $"Save {Describe(view)} {view.Name}", then);
        }, token);
    }

    /// <summary>Deletes a view or page, unless another one uses it.</summary>
    /// <exception cref="GearsException">It doesn't exist, or another view uses it.</exception>
    public async Task<ViewSet> DeleteAsync(GearsProject project, GearsUser user, string name, CancellationToken token = default)
    {
        licenses.EnsureWritable();
        return await ChangeAsync(project, user, views =>
        {
            var view = views.FirstOrDefault(v => string.Equals(v.Name, name, StringComparison.OrdinalIgnoreCase))
                ?? throw new GearsException(GearsError.NotFound, $"There's no view named {name}.");
            var users = views.Where(v => v != view && References(v).Contains(view.Name, StringComparer.OrdinalIgnoreCase)).Select(v => v.Name).ToList();
            if (users.Count > 0)
                throw new GearsException(GearsError.Conflict, $"{string.Join(", ", users)} use{(users.Count == 1 ? "s" : "")} {view.Name}. Change {(users.Count == 1 ? "it" : "them")} first.");
            views.Remove(view);
            // A deleted page leaves the Application's menu; its sub-pages move up.
            Action<string>? then = view is PageView ? root => AppBuilderService.UpdateMenu(root, menu => AppBuilderRules.RemovePage(menu, view.Name)) : null;
            return ([], $"Delete {Describe(view)} {view.Name}", then);
        }, token);
    }

    /// <summary>Adds the default table, form, detail view and page of <paramref name="model"/>, skipping names that are taken.</summary>
    /// <exception cref="GearsException">There's no such model, or it has all its defaults.</exception>
    public async Task<ViewSet> AddDefaultsAsync(GearsProject project, GearsUser user, string model, CancellationToken token = default)
    {
        licenses.EnsureWritable();
        return await ChangeAsync(project, user, views =>
        {
            var document = ModelMapper.Read(workspace.ReadSpec(project));
            var record = document.Models.FirstOrDefault(m => m.Name == model)
                ?? throw new GearsException(GearsError.NotFound, $"There's no model {model}.");
            var added = WithDefaults(views, [record], document, Pages.PageService.Names(workspace.Root(project)));
            if (added.Count == 0)
                throw new GearsException(GearsError.Conflict, $"{model}'s default views exist already.");
            return ([.. added.Select(v => v.Name)], $"Add the default views of {model}", null);
        }, token);
    }

    /// <summary>
    /// Adds the defaults of new models to the working copy's views, inside a model save's run (the
    /// caller holds the lock and commits). Related lists that would name a missing table are left out.
    /// </summary>
    /// <returns>What was added.</returns>
    public IReadOnlyList<ViewDefinition> AddDefaults(GearsProject project, IReadOnlyList<RecordModel> models, ModelDocument document)
    {
        var views = ReadWorkingCopy(project);
        var added = WithDefaults(views, models, document, Pages.PageService.Names(workspace.Root(project)));
        if (added.Count > 0)
            Write(project, views, []);
        return added;
    }

    /// <summary>
    /// Checks the views at <paramref name="commit"/> against its model, for a run's log: a model
    /// change or a push can break views, which then show their problems in the Studio.
    /// </summary>
    public async Task<IReadOnlyList<ViewIssue>> CheckAsync(GearsProject project, string commit, CancellationToken token = default)
    {
        var model = ModelMapper.Read(await workspace.ReadSpecAtAsync(project, commit, token), commit);
        var files = await workspace.ReadFilesAtAsync(project, commit, ViewRules.Folder, token);
        List<ViewDefinition> views = [];
        foreach (var (path, text) in files)
        {
            try
            {
                views.Add(ViewRules.Parse(text, path));
            }
            catch (GearsException e)
            {
                return [new ViewIssue(Path.GetFileNameWithoutExtension(path), "", e.Message)];
            }
        }
        return ViewRules.Validate(views, model, project.Provider);
    }

    private static List<ViewDefinition> WithDefaults(List<ViewDefinition> views, IReadOnlyList<RecordModel> models, ModelDocument document, IEnumerable<string> pages)
    {
        // The Page Builder's page names are taken too: the menu names both.
        var taken = views.Select(v => v.Name).Concat(pages).ToHashSet(StringComparer.OrdinalIgnoreCase);
        List<ViewDefinition> added = [];
        foreach (var model in models)
        {
            var defaults = ViewRules.Defaults(model, document, taken);
            foreach (var view in defaults)
                taken.Add(view.Name);
            added.AddRange(defaults);
        }
        foreach (var detail in added.OfType<DetailView>())
            detail.Related.RemoveAll(r => !taken.Contains(r.View));
        views.AddRange(added);
        return added;
    }

    /// <summary>
    /// Changes the views under the project lock: <paramref name="change"/> edits the list and
    /// returns the names it saved (checked against the model), the commit message, and anything
    /// else to write once the views are (the Application's menu, after a page rename). The result
    /// is written, committed and, when Development was up to date, applied to it.
    /// </summary>
    private async Task<ViewSet> ChangeAsync(GearsProject project, GearsUser user, Func<List<ViewDefinition>, (string[] Saved, string Message, Action<string>? Then)> change, CancellationToken token)
    {
        if (!workspace.Exists(project))
            throw new GearsException(GearsError.Conflict, "The project has no repository yet. Save its model first.");
        using (await queue.LockAsync(project, TimeSpan.FromSeconds(30)))
        {
            var before = await workspace.HeadAsync(project, token);
            var views = ReadWorkingCopy(project);
            var names = views.Select(v => v.Name).ToList();
            var (saved, message, then) = change(views);

            var model = ModelMapper.Read(workspace.ReadSpec(project), before);
            var issues = ViewRules.Validate(views, model, project.Provider).Where(i => saved.Contains(i.View, StringComparer.OrdinalIgnoreCase)).ToList();
            if (issues.Count > 0)
                throw new GearsException(GearsError.Validation, string.Join(" ", issues.Select(i => $"{i.View}: {i.Message}")));

            Write(project, views, names);
            then?.Invoke(workspace.Root(project));
            var commit = await workspace.CommitAsync(project, user, message, null, token);
            // Views need no database change, so Development stays applied if it was.
            if (commit != before && environments.Info(project, EnvironmentSlug.Development).AppliedCommit == before)
                environments.MarkApplied(project, EnvironmentSlug.Development, commit);
            return await HeadAsync(project, token);
        }
    }

    private async Task<ViewSet> HeadAsync(GearsProject project, CancellationToken token)
    {
        var head = await workspace.HeadAsync(project, token);
        var views = ReadWorkingCopy(project);
        var model = ModelMapper.Read(workspace.ReadSpec(project), head);
        return new ViewSet(head, views, ViewRules.Validate(views, model, project.Provider));
    }

    private List<ViewDefinition> ReadWorkingCopy(GearsProject project)
    {
        var folder = Path.Combine(workspace.Root(project), ViewRules.Folder);
        if (!Directory.Exists(folder))
            return [];
        return [.. Directory.EnumerateFiles(folder, "*.json")
            .Order(StringComparer.Ordinal)
            .Select(f => ViewRules.Parse(File.ReadAllText(f), Path.GetRelativePath(workspace.Root(project), f).Replace('\\', '/')))];
    }

    /// <summary>Writes <paramref name="views"/> and deletes the files of names no longer among them.</summary>
    private void Write(GearsProject project, List<ViewDefinition> views, IEnumerable<string> before)
    {
        var root = workspace.Root(project);
        Directory.CreateDirectory(Path.Combine(root, ViewRules.Folder));
        foreach (var gone in before.Where(n => !views.Any(v => v.Name == n)))
            File.Delete(Path.Combine(root, ViewRules.PathOf(gone)));
        foreach (var view in views)
            File.WriteAllText(Path.Combine(root, ViewRules.PathOf(view.Name)), ViewRules.Serialize(view));
    }

    /// <summary>Points the views that used <paramref name="from"/> at <paramref name="to"/>.</summary>
    private static void Rename(List<ViewDefinition> views, string from, string to)
    {
        string? Swap(string? name) => string.Equals(name, from, StringComparison.OrdinalIgnoreCase) ? to : name;
        foreach (var view in views)
        {
            switch (view)
            {
                case TableView table:
                    table.Form = Swap(table.Form);
                    table.Detail = Swap(table.Detail);
                    break;
                case DetailView detail:
                    detail.Form = Swap(detail.Form);
                    foreach (var related in detail.Related)
                        related.View = Swap(related.View)!;
                    break;
                case PageView page:
                    foreach (var item in page.Items)
                    {
                        item.View = Swap(item.View)!;
                        item.Master = Swap(item.Master);
                    }
                    break;
            }
        }
    }

    /// <summary>The other views a view names.</summary>
    private static IEnumerable<string> References(ViewDefinition view) => view switch
    {
        TableView table => new[] { table.Form, table.Detail }.OfType<string>(),
        DetailView detail => detail.Related.Select(r => r.View).Append(detail.Form).OfType<string>(),
        PageView page => page.Items.Select(i => i.View),
        _ => []
    };

    private static string Describe(ViewDefinition view) => view switch
    {
        TableView => "table",
        FormView => "form",
        DetailView => "detail view",
        _ => "page"
    };
}
