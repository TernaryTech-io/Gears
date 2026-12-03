using System.Text.Json.Nodes;
using Ternary.Gears.Automation;
using Ternary.Gears.Pages;
using Ternary.Gears.Pipelines;
using Ternary.Gears.Records;
using Ternary.Gears.Views;
using Ternary.Gears.Workspaces;

namespace Ternary.Gears.Ai;

/// <summary>
/// The Studio's checks, against an AI turn's draft (AI-Studio-Plan step 2b): a page as the Page
/// Builder checks it (its components and expressions, its data against the draft's models, its
/// links against the draft's pages, its modules, scripts and iframes), a module, the footer, the
/// menu and a workflow; and all of them at once, before the turn is committed.
/// </summary>
public sealed class AiChecker(PageDataService data, WorkflowService workflows)
{
    // ---- Reading the draft ----

    /// <summary>The draft's pages.</summary>
    public static List<PageDocument> Pages(AiDraft draft)
        => [.. draft.Files.Where(f => f.Key.StartsWith(PageRules.Folder + "/", StringComparison.Ordinal)).Select(f => PageRules.Parse(Json(f.Value), f.Key))];

    /// <summary>The draft's modules.</summary>
    public static List<ModuleDocument> Modules(AiDraft draft)
        => [.. draft.Files.Where(f => f.Key.StartsWith(ModuleRules.Folder + "/", StringComparison.Ordinal)).Select(f => ModuleRules.Parse(Json(f.Value), f.Key))];

    /// <summary>The draft's workflows.</summary>
    public static List<PipelineDefinition> Workflows(AiDraft draft)
        => [.. draft.Files.Where(f => f.Key.StartsWith(WorkflowService.WorkflowsFolder + "/", StringComparison.Ordinal)).Select(f => PipelineDefinition.Parse(Json(f.Value)))];

    /// <summary>The draft's menu (an empty one when there's none).</summary>
    public static AppNavigation Navigation(AiDraft draft)
        => AppBuilderRules.Parse<AppNavigation>(draft.Files.TryGetValue(AppBuilderRules.NavigationPath, out var file) ? Json(file) : null, AppBuilderRules.NavigationPath);

    /// <summary>The draft's footer, if it has one.</summary>
    public static PageDocument? Footer(AiDraft draft)
        => draft.Files.TryGetValue(FooterRules.Path, out var file) ? FooterRules.Parse(Json(file)) : null;

    /// <summary>The draft's Application settings.</summary>
    public static AppApplication Application(AiDraft draft)
        => AppBuilderRules.Parse<AppApplication>(draft.Files.TryGetValue(AppBuilderRules.ApplicationPath, out var file) ? Json(file) : null, AppBuilderRules.ApplicationPath);

    /// <summary>A page's file in the draft, by its name in any case.</summary>
    public static string? PageFile(AiDraft draft, string name) => FileIn(draft, PageRules.Folder, name);

    /// <summary>A module's file in the draft, by its name in any case.</summary>
    public static string? ModuleFile(AiDraft draft, string name) => FileIn(draft, ModuleRules.Folder, name);

    /// <summary>A workflow's file in the draft, by its name in any case.</summary>
    public static string? WorkflowFile(AiDraft draft, string name) => FileIn(draft, WorkflowService.WorkflowsFolder, name);

    private static string? FileIn(AiDraft draft, string folder, string name)
        => draft.Files.Keys.FirstOrDefault(k => k.StartsWith(folder + "/", StringComparison.Ordinal) && string.Equals(k[(folder.Length + 1)..], $"{name.Trim()}.json", StringComparison.OrdinalIgnoreCase));

    private static string Json(JsonNode? node) => node?.ToJsonString() ?? "null";

    private static IEnumerable<string> Said(IEnumerable<PageIssue> issues)
        => issues.Select(i => string.IsNullOrEmpty(i.Path) ? i.Message : $"{i.Path}: {i.Message}");

    // ---- One thing ----

    /// <summary>What's wrong with <paramref name="page"/>, as it would be in the draft.</summary>
    public async Task<IReadOnlyList<string>> PageAsync(AiDraft draft, PageDocument page, CancellationToken token = default)
    {
        if (PageRules.Validate(page) is { Count: > 0 } own)
            return [.. Said(own)];
        List<string> issues = [];
        var schema = await data.SchemaAsync(draft.Project, token, draft.Model);
        issues.AddRange(Said(await data.CheckAsync(draft.Project, page, token, schema)));
        var others = Pages(draft).Where(p => !string.Equals(p.Name, page.Name, StringComparison.OrdinalIgnoreCase)).ToList();
        issues.AddRange(Said(PageRules.CheckLinks(page, others)));
        issues.AddRange(Said(PageRules.CheckModules(page, Modules(draft))));
        var application = Application(draft);
        if (application.Scripts == false && PageRules.HasScripts(page))
            issues.Add("Scripts are off for this project (Settings › Options), and the page has a script (Run script, or a data item's transformer).");
        issues.AddRange(Said(PageRules.CheckFrameDomains(page, application.FrameDomains)));
        return issues;
    }

    /// <summary>What's wrong with <paramref name="module"/>, as it would be in the draft.</summary>
    public async Task<IReadOnlyList<string>> ModuleAsync(AiDraft draft, ModuleDocument module, CancellationToken token = default)
    {
        if (ModuleRules.Validate(module) is { Count: > 0 } own)
            return [.. Said(own)];
        List<string> issues = [];
        var schema = await data.SchemaAsync(draft.Project, token, draft.Model);
        issues.AddRange(Said(await data.CheckAsync(draft.Project, module.AsPage(), token, schema)));
        if (Application(draft).Scripts == false && PageRules.HasScripts(module.AsPage()))
            issues.Add("Scripts are off for this project (Settings › Options), and the module has a script.");
        return issues;
    }

    /// <summary>What's wrong with <paramref name="footer"/>, as it would be in the draft.</summary>
    public static IReadOnlyList<string> Footer(AiDraft draft, PageDocument footer)
    {
        if (FooterRules.Validate(footer) is { Count: > 0 } own)
            return [.. Said(own)];
        return [.. Said(PageRules.CheckLinks(new PageDocument { Name = "", Components = footer.Components }, Pages(draft))),
            .. Said(PageRules.CheckFrameDomains(footer, Application(draft).FrameDomains))];
    }

    /// <summary>What's wrong with <paramref name="navigation"/>, against the draft's pages.</summary>
    public static IReadOnlyList<string> Navigation(AiDraft draft, AppNavigation navigation)
        => AppBuilderRules.Validate(navigation, [.. Pages(draft).Select(p => p.Name)]);

    /// <summary>
    /// What's wrong with <paramref name="workflow"/>: errors that stop it being saved (it's broken,
    /// or a node type there isn't), and warnings it's saved with (a setting still to fill in, say).
    /// </summary>
    public async Task<(IReadOnlyList<string> Errors, IReadOnlyList<string> Warnings)> WorkflowAsync(AiDraft draft, PipelineDefinition workflow, CancellationToken token = default)
    {
        var issues = await workflows.CheckAsync(draft.Project, EnvironmentSlug.Development, null, workflow, token);
        return ([.. issues.Where(i => i.Severity == IssueSeverity.Error).Select(Said)], [.. issues.Where(i => i.Severity != IssueSeverity.Error).Select(Said)]);
    }

    private static string Said(PipelineIssue issue) => string.IsNullOrEmpty(issue.Path) ? issue.Message : $"{issue.Path}: {issue.Message}";

    // ---- Everything ----

    /// <summary>
    /// What's wrong with the draft, each said with what it's in; none when it can be committed. It
    /// checks the model, and what the turn changed: what it wrote, and when it changed the model,
    /// the pages and modules that read it (only what the change broke, not what was wrong before).
    /// </summary>
    public async Task<IReadOnlyList<string>> AllAsync(AiDraft draft, CancellationToken token = default)
    {
        List<string> issues = [.. AiChecks.Model(draft)];
        var (written, _) = draft.FileChanges();
        bool Changed(string path) => written.Contains(path);
        var modelChanged = draft.ModelChanged;
        try
        {
            var pages = Pages(draft);
            var modules = Modules(draft);
            PageDataSchema? before = null;
            async Task<IEnumerable<string>> NewOnlyAsync(PageDocument page, IReadOnlyList<string> now)
            {
                if (now.Count == 0)
                    return now;
                before ??= await data.SchemaAsync(draft.Project, token, draft.OriginalModel());
                var was = Said(await data.CheckAsync(draft.Project, page, token, before)).ToHashSet();
                return now.Where(i => !was.Contains(i));
            }
            foreach (var page in pages)
            {
                var path = PageFile(draft, page.Name)!;
                if (Changed(path))
                    issues.AddRange((await PageAsync(draft, page, token)).Select(i => $"Page {page.Name}: {i}"));
                else if (modelChanged)
                {
                    var schema = await data.SchemaAsync(draft.Project, token, draft.Model);
                    var now = Said(await data.CheckAsync(draft.Project, page, token, schema)).ToList();
                    issues.AddRange((await NewOnlyAsync(page, now)).Select(i => $"Page {page.Name}: {i}"));
                }
            }
            foreach (var module in modules)
            {
                var path = ModuleFile(draft, module.Name)!;
                if (Changed(path))
                    issues.AddRange((await ModuleAsync(draft, module, token)).Select(i => $"Module {module.Name}: {i}"));
                else if (modelChanged)
                {
                    var schema = await data.SchemaAsync(draft.Project, token, draft.Model);
                    var now = Said(await data.CheckAsync(draft.Project, module.AsPage(), token, schema)).ToList();
                    issues.AddRange((await NewOnlyAsync(module.AsPage(), now)).Select(i => $"Module {module.Name}: {i}"));
                }
            }
            if (Changed(FooterRules.Path) && Footer(draft) is { } footer)
                issues.AddRange(Footer(draft, footer).Select(i => $"Footer: {i}"));
            // The menu names pages: a page removed or renamed this turn mustn't leave it naming one there isn't.
            if (Changed(AppBuilderRules.NavigationPath) || draft.FileChanges().Delete.Count > 0)
                issues.AddRange(Navigation(draft, Navigation(draft)).Select(i => $"Menu: {i}"));
            foreach (var workflow in Workflows(draft))
                if (WorkflowFile(draft, workflow.Name) is { } path && Changed(path))
                    issues.AddRange((await WorkflowAsync(draft, workflow, token)).Errors.Select(i => $"Workflow {workflow.Name}: {i}"));
            // Sample data, against the model as the turn leaves it.
            var samples = AiSampleFiles.Of(draft.Files);
            var removedSamples = draft.FileChanges().Delete.Any(p => p.StartsWith(AiSampleFiles.Folder + "/", StringComparison.Ordinal));
            foreach (var (model, records) in samples)
                if (modelChanged || removedSamples || Changed(AiSampleFiles.PathOf(model)))
                    issues.AddRange(AiSampleFiles.Check(draft.Model, model, records, samples).Select(i => $"Sample data: {i}"));
        }
        catch (GearsException e) when (e.Error == GearsError.Validation)
        {
            issues.Add(e.Message);
        }
        return issues;
    }
}
