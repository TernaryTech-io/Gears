using Ternary.Gears.Licensing;
using Ternary.Gears.Records;
using Ternary.Gears.Views;
using Ternary.Gears.Workspaces;

namespace Ternary.Gears.Pages;

/// <summary>A project's Page Builder pages at a commit, and what's wrong with them.</summary>
/// <param name="Commit">The commit they were read at; <see langword="null"/> before the project has a repository.</param>
/// <param name="Pages">The pages that could be read, by name.</param>
/// <param name="Issues">What's wrong with them, including files that aren't pages.</param>
public sealed record PageSet(string? Commit, IReadOnlyList<PageDocument> Pages, IReadOnlyList<PageIssue> Issues);

/// <summary>The Application's footer at a commit (<see cref="FooterRules"/>).</summary>
/// <param name="Footer">The footer; <see langword="null"/> when it hasn't been built (or its file isn't a page).</param>
/// <param name="Issues">What's wrong with it.</param>
public sealed record FooterState(string? Commit, PageDocument? Footer, IReadOnlyList<PageIssue> Issues);

/// <summary>
/// The Page Builder's storage: pages in <c>.gears/pages/</c>, committed to Development like the
/// rest of the App Builder. A save needs no build; environments get pages when they're promoted.
/// </summary>
public sealed class PageService(ProjectWorkspace workspace, BuildQueue queue, EnvironmentService environments, LicenseService licenses, PageDataService data)
{
    /// <summary>The pages at the head of Development.</summary>
    public async Task<PageSet> ListAsync(GearsProject project, CancellationToken token = default)
    {
        if (!workspace.Exists(project))
            return new PageSet(null, [], []);
        using (await queue.LockAsync(project, TimeSpan.FromSeconds(30)))
            return Read(await workspace.HeadAsync(project, token), workspace.Root(project));
    }

    /// <summary>One page at the head of Development.</summary>
    /// <exception cref="GearsException">There's no such page (<see cref="GearsError.NotFound"/>), or its file isn't a page.</exception>
    public async Task<(string Commit, PageDocument Page)> GetAsync(GearsProject project, string name, CancellationToken token = default)
    {
        if (!workspace.Exists(project))
            throw new GearsException(GearsError.NotFound, $"There's no page named {name}.");
        using (await queue.LockAsync(project, TimeSpan.FromSeconds(30)))
        {
            var root = workspace.Root(project);
            var file = FileOf(root, name) ?? throw new GearsException(GearsError.NotFound, $"There's no page named {name}.");
            return (await workspace.HeadAsync(project, token), PageRules.Parse(await File.ReadAllTextAsync(file, token), Relative(root, file)));
        }
    }

    /// <summary>
    /// A data item of a page as <paramref name="environment"/> has it (at the head of Development, or
    /// at another environment's commit): the page's, or with <paramref name="component"/> the one
    /// that component reads, from its containers' and panels' data or the page's.
    /// </summary>
    /// <exception cref="GearsException">There's no such page, component or data item there (<see cref="GearsError.NotFound"/>), or the component doesn't read it.</exception>
    public async Task<DataItem> DataItemAsync(GearsProject project, EnvironmentSlug environment, string page, string item, string? component = null,
        CancellationToken token = default)
        => FindDataItem(await PageInAsync(project, environment, page, token), item, component, environment);

    /// <summary>A saved page as <paramref name="environment"/> has it (Development's head, or another environment's commit).</summary>
    /// <exception cref="GearsException">There's no such page there (<see cref="GearsError.NotFound"/>).</exception>
    public async Task<PageDocument> PageInAsync(GearsProject project, EnvironmentSlug environment, string page, CancellationToken token = default)
    {
        PageDocument? found;
        if (environment.IsDevelopment)
            found = (await GetAsync(project, page, token)).Page;
        else
        {
            var commit = environments.Info(project, environment).AppliedCommit
                ?? throw new GearsException(GearsError.NotFound, $"{environment} has nothing deployed yet.");
            found = (await AtCommitAsync(project, commit, token)).Pages.FirstOrDefault(p => string.Equals(p.Name, page, StringComparison.OrdinalIgnoreCase));
        }
        return found ?? throw new GearsException(GearsError.NotFound, $"There's no page named {page} in {environment}.");
    }

    /// <summary>The app's footer as <paramref name="environment"/> has it; null when there's none.</summary>
    public async Task<PageDocument?> FooterInAsync(GearsProject project, EnvironmentSlug environment, CancellationToken token = default)
    {
        if (environment.IsDevelopment)
            return (await FooterAsync(project, token)).Footer;
        return environments.Info(project, environment).AppliedCommit is { } commit ? (await FooterAtAsync(project, commit, token)).Footer : null;
    }

    /// <summary>
    /// A data item of a page (or a module as one): the page's, or with <paramref name="component"/>
    /// the one that component reads, from its containers' and panels' data or the page's.
    /// </summary>
    /// <exception cref="GearsException">There's no such component or data item, or the component doesn't read it.</exception>
    public static DataItem FindDataItem(PageDocument found, string item, string? component, EnvironmentSlug environment)
    {
        if (string.IsNullOrEmpty(component))
            return found.Data.FirstOrDefault(i => i.Name == item)
                ?? throw new GearsException(GearsError.NotFound, $"{found.Name} has no data item {item} in {environment}.");
        var (reader, visible, _) = PageRules.Scopes(found).FirstOrDefault(s => s.Component.Name == component);
        if (reader is null)
            throw new GearsException(GearsError.NotFound, $"{found.Name} has no component {component} in {environment}.");
        // It reads the item through one of its data properties, or holds it (a container's or panel's own, for its total).
        var reads = reader.Data.Any(i => i.Name == item) || ComponentCatalog.Find(reader.Type)?.Properties.Where(p => p.Kind == PropertyKind.Data)
            .Any(p => PageDataService.BindingOf(reader.Props.GetValueOrDefault(p.Key))?.Item == item) == true;
        if (!reads)
            throw new GearsException(GearsError.Validation, $"{component} doesn't read {item}.");
        return visible.FirstOrDefault(i => i.Name == item)
            ?? throw new GearsException(GearsError.NotFound, $"{component} can't read a data item {item} in {environment}.");
    }

    /// <summary>The pages at <paramref name="commit"/>, for an environment's Application.</summary>
    public async Task<PageSet> AtCommitAsync(GearsProject project, string commit, CancellationToken token = default)
    {
        var files = await workspace.ReadFilesAtAsync(project, commit, PageRules.Folder, token);
        return Parse(commit, files.Where(f => f.Path.EndsWith(".json", StringComparison.OrdinalIgnoreCase)));
    }

    /// <summary>
    /// Saves a page and commits it to Development: a new one when <paramref name="originalName"/> is
    /// <see langword="null"/>, otherwise the one by that name (renamed if the names differ, keeping its
    /// place in the menu).
    /// </summary>
    /// <exception cref="GearsException">It doesn't fit the component types or the schema (<see cref="GearsError.Validation"/>), its name is taken, or the original doesn't exist.</exception>
    public async Task<PageSet> SaveAsync(GearsProject project, GearsUser user, PageDocument page, string? originalName, CancellationToken token = default)
    {
        page.Name = page.Name.Trim();
        // One sent as it was read before an upgrade (a builder left open) is brought up to date.
        PageRules.Upgrade(page);
        page.Version = PageRules.Version;
        if (PageRules.Validate(page) is { Count: > 0 } issues)
            throw new GearsException(GearsError.Validation, Describe(issues));
        // Its data components' bindings, against the models and queries as they are now.
        if (await data.CheckAsync(project, page, token) is { Count: > 0 } bindings)
            throw new GearsException(GearsError.Validation, Describe(bindings));
        // Its Go to handlers, against the other pages as they are now.
        var others = (await ListAsync(project, token)).Pages
            .Where(p => !string.Equals(p.Name, originalName, StringComparison.OrdinalIgnoreCase) && !string.Equals(p.Name, page.Name, StringComparison.OrdinalIgnoreCase)).ToList();
        if (PageRules.CheckLinks(page, others) is { Count: > 0 } links)
            throw new GearsException(GearsError.Validation, Describe(links));
        return await ChangeAsync(project, user, root =>
        {
            // Its scripts, when the project allows them.
            if (Views.AppBuilderRules.ReadApplication(root).Scripts == false && PageRules.HasScripts(page))
                throw new GearsException(GearsError.Validation, "Scripts are off for this project (Settings › Options), and the page has a script (Run script, or a data item's transformer).");
            // Its modules, against those there are.
            if (PageRules.CheckModules(page, ModuleService.ReadAll(root)) is { Count: > 0 } placed)
                throw new GearsException(GearsError.Validation, Describe(placed));
            // Its iframes, against the sites the project lets them show.
            if (PageRules.CheckFrameDomains(page, Views.AppBuilderRules.ReadApplication(root).FrameDomains) is { Count: > 0 } framed)
                throw new GearsException(GearsError.Validation, Describe(framed));
            var existing = originalName is null ? null : FileOf(root, originalName)
                ?? throw new GearsException(GearsError.NotFound, $"There's no page named {originalName}.");
            var renamed = existing is not null && !string.Equals(Path.GetFileNameWithoutExtension(existing), page.Name, StringComparison.Ordinal);
            if (existing is null || renamed)
            {
                // A new name can't be another page's (only a change of case of this one's).
                if (FileOf(root, page.Name) is { } other && other != existing)
                    throw new GearsException(GearsError.Conflict, $"There's already a page named {page.Name}.");
            }
            if (existing is not null)
                File.Delete(existing);
            var folder = Path.Combine(root, PageRules.Folder);
            Directory.CreateDirectory(folder);
            File.WriteAllText(Path.Combine(root, PageRules.PathOf(page.Name)), PageRules.Serialize(page));
            if (renamed)
            {
                var from = Path.GetFileNameWithoutExtension(existing)!;
                AppBuilderService.UpdateMenu(root, menu => AppBuilderRules.RenamePage(menu, from, page.Name));
                return $"Rename the page {from} to {page.Name}";
            }
            return existing is null ? $"Add the page {page.Name}" : $"Save the page {page.Name}";
        }, token);
    }

    /// <summary>Deletes a page, and takes it out of the menu (its sub-pages move up).</summary>
    /// <exception cref="GearsException">There's no such page.</exception>
    public Task<PageSet> DeleteAsync(GearsProject project, GearsUser user, string name, CancellationToken token = default)
        => ChangeAsync(project, user, root =>
        {
            var file = FileOf(root, name) ?? throw new GearsException(GearsError.NotFound, $"There's no page named {name}.");
            var actual = Path.GetFileNameWithoutExtension(file);
            File.Delete(file);
            AppBuilderService.UpdateMenu(root, menu => AppBuilderRules.RemovePage(menu, actual));
            return $"Delete the page {actual}";
        }, token);

    /// <summary>The footer at the head of Development.</summary>
    public async Task<FooterState> FooterAsync(GearsProject project, CancellationToken token = default)
    {
        if (!workspace.Exists(project))
            return new FooterState(null, null, []);
        using (await queue.LockAsync(project, TimeSpan.FromSeconds(30)))
            return ReadFooter(await workspace.HeadAsync(project, token), workspace.Root(project));
    }

    /// <summary>The footer at <paramref name="commit"/>, for an environment's Application.</summary>
    public async Task<FooterState> FooterAtAsync(GearsProject project, string commit, CancellationToken token = default)
    {
        var files = await workspace.ReadFilesAtAsync(project, commit, FooterRules.Path, token);
        return ParseFooter(commit, files.FirstOrDefault(f => f.Path == FooterRules.Path).Text);
    }

    /// <summary>Saves the footer and commits it to Development.</summary>
    /// <exception cref="GearsException">It holds what a footer doesn't, or links to a page there isn't (<see cref="GearsError.Validation"/>).</exception>
    public async Task<FooterState> SaveFooterAsync(GearsProject project, GearsUser user, PageDocument footer, CancellationToken token = default)
    {
        PageRules.Upgrade(footer);
        footer.Version = PageRules.Version;
        if (FooterRules.Validate(footer) is { Count: > 0 } issues)
            throw new GearsException(GearsError.Validation, Describe(issues));
        // Its links, against the pages (unnamed, so none of them is taken for the footer itself).
        var pages = (await ListAsync(project, token)).Pages;
        if (PageRules.CheckLinks(new PageDocument { Name = "", Components = footer.Components }, pages) is { Count: > 0 } links)
            throw new GearsException(GearsError.Validation, Describe([.. links.Select(l => l with { Page = FooterRules.Name })]));
        // What its record() calls read (Related-Records-Plan step 5).
        if (await data.CheckAsync(project, new PageDocument { Name = FooterRules.Name, Components = footer.Components }, token) is { Count: > 0 } bindings)
            throw new GearsException(GearsError.Validation, Describe(bindings));
        return await ChangeAsync(project, user, root =>
        {
            if (PageRules.CheckFrameDomains(footer, Views.AppBuilderRules.ReadApplication(root).FrameDomains) is { Count: > 0 } framed)
                throw new GearsException(GearsError.Validation, Describe(framed));
            var file = Path.Combine(root, FooterRules.Path);
            var existed = File.Exists(file);
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            File.WriteAllText(file, PageRules.Serialize(footer));
            return existed ? "Save the footer" : "Add the footer";
        }, ReadFooter, token);
    }

    /// <summary>Deletes the footer (the theme's switch stays as it is: on, it shows nothing until one is built).</summary>
    /// <exception cref="GearsException">There's no footer (<see cref="GearsError.NotFound"/>).</exception>
    public Task<FooterState> DeleteFooterAsync(GearsProject project, GearsUser user, CancellationToken token = default)
        => ChangeAsync(project, user, root =>
        {
            var file = Path.Combine(root, FooterRules.Path);
            if (!File.Exists(file))
                throw new GearsException(GearsError.NotFound, "There's no footer.");
            File.Delete(file);
            return "Delete the footer";
        }, ReadFooter, token);

    private static FooterState ReadFooter(string commit, string root)
    {
        var file = Path.Combine(root, FooterRules.Path);
        return ParseFooter(commit, File.Exists(file) ? File.ReadAllText(file) : null);
    }

    /// <summary>Reads the footer's file, keeping what's wrong with it (a push can bring anything) as issues.</summary>
    private static FooterState ParseFooter(string commit, string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
            return new FooterState(commit, null, []);
        try
        {
            var footer = FooterRules.Parse(text);
            return new FooterState(commit, footer, FooterRules.Validate(footer));
        }
        catch (GearsException e)
        {
            return new FooterState(commit, null, [new(FooterRules.Name, "", e.Message)]);
        }
    }

    /// <summary>The names of the pages in a working copy (for the menu's checks).</summary>
    public static IReadOnlyList<string> Names(string root)
    {
        var folder = Path.Combine(root, PageRules.Folder);
        return Directory.Exists(folder)
            ? [.. Directory.EnumerateFiles(folder, "*.json").Select(f => Path.GetFileNameWithoutExtension(f)!).Order(StringComparer.Ordinal)]
            : [];
    }

    /// <summary>The pages in a working copy (those that read).</summary>
    public static IReadOnlyList<PageDocument> ReadAll(string root) => Read("", root).Pages;

    /// <summary>
    /// Changes the pages under the project lock: <paramref name="change"/> writes them and returns
    /// the commit message. The result is committed and, when Development was up to date, applied.
    /// </summary>
    private Task<PageSet> ChangeAsync(GearsProject project, GearsUser user, Func<string, string> change, CancellationToken token)
        => ChangeAsync(project, user, change, Read, token);

    private async Task<T> ChangeAsync<T>(GearsProject project, GearsUser user, Func<string, string> change, Func<string, string, T> read, CancellationToken token)
    {
        licenses.EnsureWritable();
        if (!workspace.Exists(project))
            throw new GearsException(GearsError.Conflict, "The project has no repository yet. Save its model first.");
        using (await queue.LockAsync(project, TimeSpan.FromSeconds(30)))
        {
            var before = await workspace.HeadAsync(project, token);
            var message = change(workspace.Root(project));
            var commit = await workspace.CommitAsync(project, user, message, null, token);
            // Pages need no build or database change, so Development stays applied if it was.
            if (commit != before && environments.Info(project, EnvironmentSlug.Development).AppliedCommit == before)
                environments.MarkApplied(project, EnvironmentSlug.Development, commit);
            return read(commit, workspace.Root(project));
        }
    }

    private static PageSet Read(string commit, string root)
    {
        var folder = Path.Combine(root, PageRules.Folder);
        if (!Directory.Exists(folder))
            return new PageSet(commit, [], []);
        return Parse(commit, Directory.EnumerateFiles(folder, "*.json").Select(f => (Relative(root, f), File.ReadAllText(f))));
    }

    /// <summary>Reads page files, keeping what's wrong with them (a push can bring anything) as issues.</summary>
    private static PageSet Parse(string commit, IEnumerable<(string Path, string Text)> files)
    {
        List<PageDocument> pages = [];
        List<PageIssue> issues = [];
        foreach (var (path, text) in files.OrderBy(f => f.Path, StringComparer.Ordinal))
        {
            var name = Path.GetFileNameWithoutExtension(path);
            try
            {
                var page = PageRules.Parse(text, path);
                if (page.Name != name)
                    issues.Add(new(name, "name", $"{path} names the page {page.Name}; it's read as {name}."));
                page.Name = name;
                pages.Add(page);
                issues.AddRange(PageRules.Validate(page));
            }
            catch (GearsException e)
            {
                issues.Add(new(name, "", e.Message));
            }
        }
        return new PageSet(commit, pages, issues);
    }

    /// <summary>A page's file in the working copy, matching the name ignoring case; <see langword="null"/> when there's none.</summary>
    private static string? FileOf(string root, string name)
    {
        var folder = Path.Combine(root, PageRules.Folder);
        return Directory.Exists(folder)
            ? Directory.EnumerateFiles(folder, "*.json").FirstOrDefault(f => string.Equals(Path.GetFileNameWithoutExtension(f), name, StringComparison.OrdinalIgnoreCase))
            : null;
    }

    private static string Relative(string root, string file) => Path.GetRelativePath(root, file).Replace('\\', '/');

    private static string Describe(List<PageIssue> issues)
        => string.Join(" ", issues.Take(10).Select(i => string.IsNullOrEmpty(i.Path) ? i.Message : $"{i.Path}: {i.Message}"))
            + (issues.Count > 10 ? $" And {issues.Count - 10} more." : "");
}
