using System.Text.Json;
using System.Text.Json.Nodes;
using Ternary.Gears.Licensing;
using Ternary.Gears.Records;
using Ternary.Gears.Workspaces;

namespace Ternary.Gears.Pages;

/// <summary>
/// A module, as saved in <c>.gears/modules/{name}.json</c>: components laid out on its own grid,
/// with its data items and variables, made once and placed on pages with the Module component.
/// Its inputs are variables marked <see cref="PageVariable.Input"/>: a page sets them on each Module
/// component, and its expressions and data items' filters read them by name. The names inside it are
/// its own; a page reads them through the Module component (<c>customerSummary1.ordersTable</c>).
/// </summary>
public sealed class ModuleDocument
{
    /// <summary>The file format's version.</summary>
    public int Version { get; set; } = PageRules.Version;

    /// <summary>Its name: its file, and what Module components name.</summary>
    public string Name { get; set; } = string.Empty;

    /// <summary>What it's for, shown in the Modules tab.</summary>
    public string? Description { get; set; }

    /// <summary>The columns (of 12) and rows a Module component takes when it's placed.</summary>
    public int Width { get; set; } = 12;

    /// <summary>See <see cref="Width"/>.</summary>
    public int Height { get; set; } = 30;

    /// <summary>The components on its grid.</summary>
    public List<PageComponent> Components { get; set; } = [];

    /// <summary>Its data items.</summary>
    public List<DataItem> Data { get; set; } = [];

    /// <summary>Its variables, and its inputs (<see cref="PageVariable.Input"/>).</summary>
    public List<PageVariable> Variables { get; set; } = [];

    /// <summary>When Gears made it from a model (<see cref="ModelForms"/>): which, and whether it still follows it.</summary>
    public GeneratedModule? Generated { get; set; }

    /// <summary>Its inputs.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public IEnumerable<PageVariable> Inputs => Variables.Where(v => v.Input);

    /// <summary>Its data inputs (<see cref="DataItem.Input"/>): the page placing it gives each one of its items.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public IEnumerable<DataItem> DataInputs => Data.Where(i => i.Input);

    /// <summary>It as a page (its components on the canvas, its data and variables), for the page rules and the data checks.</summary>
    public PageDocument AsPage() => new() { Name = Name, Components = Components, Data = Data, Variables = Variables, IsModule = true };

    /// <summary>Brings a module saved in an older format to this one, in place, as a page is (<see cref="PageRules.Upgrade(PageDocument)"/>).</summary>
    public static void Upgrade(ModuleDocument module)
    {
        if (module.Version >= PageRules.Version)
            return;
        var page = module.AsPage();
        page.Version = module.Version;
        PageRules.Upgrade(page);
        module.Components = page.Components;
        module.Version = PageRules.Version;
    }
}

/// <summary>A project's modules at a commit, and what's wrong with them.</summary>
public sealed record ModuleSet(string? Commit, IReadOnlyList<ModuleDocument> Modules, IReadOnlyList<PageIssue> Issues);

/// <summary>Where modules are kept, how they're read and written, and what's checked of them.</summary>
public static class ModuleRules
{
    /// <summary>The modules' folder, beside the pages'.</summary>
    public const string Folder = ".gears/modules";

    /// <summary>The most inputs a module has.</summary>
    public const int MaxInputs = 20;

    /// <summary>A module's file, relative to the working copy.</summary>
    public static string PathOf(string name) => $"{Folder}/{name}.json";

    /// <summary>Reads a module file.</summary>
    /// <exception cref="GearsException">It isn't a module.</exception>
    public static ModuleDocument Parse(string json, string file)
    {
        try
        {
            var module = JsonSerializer.Deserialize<ModuleDocument>(json, PageRules.Json) ?? throw new JsonException("Empty.");
            if (module.Version > PageRules.Version)
                throw new GearsException(GearsError.Validation, $"{file} is from a newer Gears (module format {module.Version}).");
            ModuleDocument.Upgrade(module);
            return module;
        }
        catch (Exception e) when (e is JsonException or NotSupportedException)
        {
            throw new GearsException(GearsError.Validation, $"{file} isn't a module: {e.Message}", e);
        }
    }

    /// <summary>A module as its file's text.</summary>
    public static string Serialize(ModuleDocument module) => JsonSerializer.Serialize(module, PageRules.Json) + "\n";

    /// <summary>
    /// What's wrong with a module: what's wrong with it as a page (its components, data items,
    /// variables, handlers and expressions), and its name, size and inputs. A module can't hold another, yet.
    /// </summary>
    public static List<PageIssue> Validate(ModuleDocument module)
    {
        List<PageIssue> issues = [.. PageRules.Validate(module.AsPage()).Select(i => i with { Page = module.Name })];
        void Add(string path, string message) => issues.Add(new(module.Name, path, message));
        if (!PageRules.IsValidPageName(module.Name))
            Add("name", "Name it with a letter or digit, then letters, digits, spaces, - or _ (at most 80).");
        if (module.Description is { Length: > 500 })
            Add("description", "Its description can be at most 500 characters.");
        if (module.Width is < 1 or > 12)
            Add("width", "Its width is 1 to 12 columns.");
        if (module.Height is < 1 or > 400)
            Add("height", "Its height is 1 to 400 rows.");
        if (module.Inputs.Count() + module.DataInputs.Count() > MaxInputs)
            Add("variables", $"A module has at most {MaxInputs} inputs, data inputs with them.");
        foreach (var (component, _) in PageRules.All(module.AsPage()).Where(c => c.Component.Type == ComponentCatalog.Module))
            Add(component.Name, "A module can't hold another module, yet.");
        // Its inputs are the page's to set.
        foreach (var (component, _) in PageRules.All(module.AsPage()))
            foreach (var handler in PageRules.Flatten(component.Events).Where(h => h.Action == ComponentCatalog.SetVariable))
                if (module.Inputs.Any(i => i.Name == handler.Target))
                    Add($"{component.Name}.events", $"{handler.Target} is an input: the page sets it. Use a variable of the module's own.");
        return issues;
    }
}

/// <summary>
/// The Module Builder's storage: modules in <c>.gears/modules/</c>, committed to Development like
/// pages and promoted with them. Renaming a module renames it on the pages that place it; one a page
/// places can't be deleted.
/// </summary>
public sealed class ModuleService(ProjectWorkspace workspace, BuildQueue queue, EnvironmentService environments, LicenseService licenses, PageDataService data)
{
    /// <summary>The modules at the head of Development.</summary>
    public async Task<ModuleSet> ListAsync(GearsProject project, CancellationToken token = default)
    {
        if (!workspace.Exists(project))
            return new ModuleSet(null, [], []);
        using (await queue.LockAsync(project, TimeSpan.FromSeconds(30)))
            return Read(await workspace.HeadAsync(project, token), workspace.Root(project));
    }

    /// <summary>The modules at <paramref name="commit"/>, for an environment's Application.</summary>
    public async Task<ModuleSet> AtCommitAsync(GearsProject project, string commit, CancellationToken token = default)
    {
        var files = await workspace.ReadFilesAtAsync(project, commit, ModuleRules.Folder, token);
        return Parse(commit, files.Where(f => f.Path.EndsWith(".json", StringComparison.OrdinalIgnoreCase)));
    }

    /// <summary>The modules as an environment has them: Development's head, or another's commit (none before it's deployed).</summary>
    public async Task<IReadOnlyList<ModuleDocument>> InAsync(GearsProject project, EnvironmentSlug environment, CancellationToken token = default)
    {
        if (environment.IsDevelopment)
            return (await ListAsync(project, token)).Modules;
        return environments.Info(project, environment).AppliedCommit is { } commit ? (await AtCommitAsync(project, commit, token)).Modules : [];
    }

    /// <summary>A data item of a module as <paramref name="environment"/> has it (with <paramref name="component"/>, the one it reads).</summary>
    /// <exception cref="GearsException">There's no such module, component or data item there, or the component doesn't read it.</exception>
    public async Task<(DataItem Item, DataItem? Parent)> DataItemAsync(GearsProject project, EnvironmentSlug environment, string module, string item, string? component, CancellationToken token = default)
    {
        var found = (await InAsync(project, environment, token)).FirstOrDefault(m => string.Equals(m.Name, module, StringComparison.OrdinalIgnoreCase))
            ?? throw new GearsException(GearsError.NotFound, $"There's no module named {module} in {environment}.");
        return PageService.FindDataItem(found.AsPage(), item, component, environment);
    }

    /// <summary>
    /// Saves a module and commits it to Development: a new one when <paramref name="originalName"/> is
    /// <see langword="null"/>, otherwise the one by that name (renamed, with the pages that place it).
    /// </summary>
    /// <exception cref="GearsException">It isn't a valid module, its name is taken, or the original doesn't exist.</exception>
    public async Task<ModuleSet> SaveAsync(GearsProject project, GearsUser user, ModuleDocument module, string? originalName, CancellationToken token = default)
    {
        module.Name = module.Name.Trim();
        ModuleDocument.Upgrade(module);
        // One Gears made is someone's own once it's edited: it stops following its model.
        if (module.Generated is not null)
            module.Generated.Edited = true;
        if (ModuleRules.Validate(module) is { Count: > 0 } issues)
            throw new GearsException(GearsError.Validation, Describe(issues));
        if (await data.CheckAsync(project, module.AsPage(), token) is { Count: > 0 } bindings)
            throw new GearsException(GearsError.Validation, Describe(bindings));
        return await ChangeAsync(project, user, root =>
        {
            if (Views.AppBuilderRules.ReadApplication(root).Scripts == false && PageRules.HasScripts(module.AsPage()))
                throw new GearsException(GearsError.Validation, "Scripts are off for this project (Settings › Options), and the module has a script (Run script, or a data item's transformer).");
            var existing = originalName is null ? null : FileOf(root, originalName)
                ?? throw new GearsException(GearsError.NotFound, $"There's no module named {originalName}.");
            var renamed = existing is not null && !string.Equals(Path.GetFileNameWithoutExtension(existing), module.Name, StringComparison.Ordinal);
            if ((existing is null || renamed) && FileOf(root, module.Name) is { } other && other != existing)
                throw new GearsException(GearsError.Conflict, $"There's already a module named {module.Name}.");
            if (existing is not null)
                File.Delete(existing);
            Directory.CreateDirectory(Path.Combine(root, ModuleRules.Folder));
            File.WriteAllText(Path.Combine(root, ModuleRules.PathOf(module.Name)), ModuleRules.Serialize(module));
            if (renamed)
            {
                // The pages that place it follow its new name.
                var from = Path.GetFileNameWithoutExtension(existing)!;
                RenameOnPages(root, from, module.Name);
                return $"Rename the module {from} to {module.Name}";
            }
            return existing is null ? $"Add the module {module.Name}" : $"Save the module {module.Name}";
        }, token);
    }

    /// <summary>Deletes a module that no page places.</summary>
    /// <exception cref="GearsException">There's no such module, or a page places it.</exception>
    public Task<ModuleSet> DeleteAsync(GearsProject project, GearsUser user, string name, CancellationToken token = default)
        => ChangeAsync(project, user, root =>
        {
            var file = FileOf(root, name) ?? throw new GearsException(GearsError.NotFound, $"There's no module named {name}.");
            var actual = Path.GetFileNameWithoutExtension(file);
            var users = PageService.ReadAll(root).Where(p => PageRules.All(p).Any(c => c.Component.Type == ComponentCatalog.Module
                && string.Equals(c.Component.Props.GetValueOrDefault("module")?.GetValue<string>(), actual, StringComparison.OrdinalIgnoreCase))).Select(p => p.Name).ToList();
            if (users.Count > 0)
                throw new GearsException(GearsError.Conflict, $"{actual} is on {string.Join(", ", users)}. Take it off (or detach it) there first.");
            File.Delete(file);
            return $"Delete the module {actual}";
        }, token);

    /// <summary>Points the pages' Module components placing <paramref name="from"/> at <paramref name="to"/>, in a working copy.</summary>
    public static void RenameOnPages(string root, string from, string to)
    {
        foreach (var page in PageService.ReadAll(root))
        {
            var placed = PageRules.All(page).Where(c => c.Component.Type == ComponentCatalog.Module
                && string.Equals(c.Component.Props.GetValueOrDefault("module")?.GetValue<string>(), from, StringComparison.OrdinalIgnoreCase)).ToList();
            if (placed.Count == 0)
                continue;
            foreach (var (component, _) in placed)
                component.Props["module"] = to;
            File.WriteAllText(Path.Combine(root, PageRules.PathOf(page.Name)), PageRules.Serialize(page));
        }
    }

    /// <summary>The modules in a working copy (those that read).</summary>
    public static IReadOnlyList<ModuleDocument> ReadAll(string root) => Read("", root).Modules;

    private async Task<ModuleSet> ChangeAsync(GearsProject project, GearsUser user, Func<string, string> change, CancellationToken token)
    {
        licenses.EnsureWritable();
        if (!workspace.Exists(project))
            throw new GearsException(GearsError.Conflict, "The project has no repository yet. Save its model first.");
        using (await queue.LockAsync(project, TimeSpan.FromSeconds(30)))
        {
            var before = await workspace.HeadAsync(project, token);
            var message = change(workspace.Root(project));
            var commit = await workspace.CommitAsync(project, user, message, null, token);
            // Modules need no build or database change, so Development stays applied if it was.
            if (commit != before && environments.Info(project, EnvironmentSlug.Development).AppliedCommit == before)
                environments.MarkApplied(project, EnvironmentSlug.Development, commit);
            return Read(commit, workspace.Root(project));
        }
    }

    private static ModuleSet Read(string commit, string root)
    {
        var folder = Path.Combine(root, ModuleRules.Folder);
        if (!Directory.Exists(folder))
            return new ModuleSet(commit, [], []);
        return Parse(commit, Directory.EnumerateFiles(folder, "*.json").Select(f => (Path.GetRelativePath(root, f).Replace('\\', '/'), File.ReadAllText(f))));
    }

    private static ModuleSet Parse(string commit, IEnumerable<(string Path, string Text)> files)
    {
        List<ModuleDocument> modules = [];
        List<PageIssue> issues = [];
        foreach (var (path, text) in files.OrderBy(f => f.Path, StringComparer.Ordinal))
        {
            var name = Path.GetFileNameWithoutExtension(path);
            try
            {
                var module = ModuleRules.Parse(text, path);
                module.Name = name;
                modules.Add(module);
                issues.AddRange(ModuleRules.Validate(module));
            }
            catch (GearsException e)
            {
                issues.Add(new(name, "", e.Message));
            }
        }
        return new ModuleSet(commit, modules, issues);
    }

    private static string? FileOf(string root, string name)
    {
        var folder = Path.Combine(root, ModuleRules.Folder);
        return Directory.Exists(folder)
            ? Directory.EnumerateFiles(folder, "*.json").FirstOrDefault(f => string.Equals(Path.GetFileNameWithoutExtension(f), name, StringComparison.OrdinalIgnoreCase))
            : null;
    }

    private static string Describe(List<PageIssue> issues)
        => string.Join(" ", issues.Take(10).Select(i => string.IsNullOrEmpty(i.Path) ? i.Message : $"{i.Path}: {i.Message}"))
            + (issues.Count > 10 ? $" And {issues.Count - 10} more." : "");
}
