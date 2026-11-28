using System.ComponentModel;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.AI;
using Ternary.Gears.Pages;
using Ternary.Gears.Pipelines;
using Ternary.Gears.Views;

namespace Ternary.Gears.Ai;

/// <summary>
/// The tools each chat gets (AI-Studio-Plan step 2b), by where it is: the Model Builder's models
/// and datasets; the App Builder's pages, modules, menu and footer; Automations' workflows; and
/// all of them to scaffold a new project. Each change is checked against the turn's draft as the
/// Studio checks it (<see cref="AiChecker"/>) and isn't kept when it doesn't pass.
/// </summary>
public sealed class AiToolset(AiChecker checker)
{
    private static AIFunction Tool(Delegate body, string name, string description)
        => AIFunctionFactory.Create(body, new AIFunctionFactoryOptions { Name = name, Description = description, SerializerOptions = AiSpecs.Json });

    /// <summary>The tools for <paramref name="place"/> (an <see cref="AiReference.Places"/> value).</summary>
    public IReadOnlyList<AIFunction> For(AiDraft draft, string place)
    {
        List<AIFunction> tools = [.. Common(draft)];
        var models = AiTools.Models(draft);
        switch (place)
        {
            case AiReference.Places.ModelBuilder:
                tools.AddRange(models);
                break;
            case AiReference.Places.AppBuilder:
                tools.AddRange(models.Where(t => t.Name is "get_model" or "get_dataset"));
                tools.AddRange(App(draft));
                break;
            case AiReference.Places.Automations:
                tools.AddRange(models.Where(t => t.Name is "get_model" or "get_dataset"));
                tools.AddRange(Workflows(draft));
                break;
            default:
                tools.AddRange(models);
                tools.AddRange(App(draft));
                tools.AddRange(Workflows(draft));
                break;
        }
        return tools;
    }

    /// <summary>The project at a glance, the reference, and the whole check.</summary>
    public IReadOnlyList<AIFunction> Common(AiDraft draft) =>
    [
        Tool(() => AiTools.Overview(draft), "gears_overview",
            "The project at a glance: its models (properties and relations), datasets, pages, modules, workflows and menu, as this turn has them. Read it first."),
        Tool(([Description("A topic: one of " + AiReference.TopicList + "; or a component's or node's type, such as \"component table\" or \"node Email\".")] string topic)
            => AiReference.Topic(topic), "describe",
            "Gears' reference on a topic: how its documents are shaped and what their parts mean. Look a component or node up before you use it."),
        Tool(async (CancellationToken token) => await checker.AllAsync(draft, token) is { Count: > 0 } issues ? (object)issues : "Everything checks.", "check_project",
            "Checks what this turn changed, as Gears will when the turn is saved. Run it before you finish.")
    ];

    // ---- The App Builder ----

    /// <summary>Pages, modules, the menu and the footer.</summary>
    public IReadOnlyList<AIFunction> App(AiDraft draft) =>
    [
        Tool(([Description("The page's name.")] string name) => Read(draft, AiChecker.PageFile(draft, name), $"There's no page named {name}."), "get_page",
            "A page, as Gears keeps it: its data items, components (with their layout, props and events), params and variables."),
        Tool(async ([Description("The page, whole, as describe pages shows.")] JsonElement page, CancellationToken token) => await SavePageAsync(draft, page, token), "save_page",
            "Adds a page, or replaces the one by its name. Send it whole. Components, data items and handlers without an id get one."),
        Tool(([Description("The page's name.")] string name) => RemovePage(draft, name), "remove_page",
            "Removes a page, and takes it out of the menu. Pages that go to it must stop first."),
        Tool(([Description("The module's name.")] string name) => Read(draft, AiChecker.ModuleFile(draft, name), $"There's no module named {name}."), "get_module",
            "A module: its components, data items and inputs."),
        Tool(async ([Description("The module, whole, as describe modules shows.")] JsonElement module, CancellationToken token) => await SaveModuleAsync(draft, module, token),
            "save_module", "Adds a module (components to place on pages, with inputs), or replaces the one by its name."),
        Tool(([Description("The module's name.")] string name) => RemoveModule(draft, name), "remove_module", "Removes a module no page places."),
        Tool(() => draft.Files.TryGetValue(AppBuilderRules.NavigationPath, out var menu) ? (object?)menu : "There's no menu yet: pages show in the order of their names.", "get_menu",
            "The app's menu: the pages in it, in order and nested, and who may open them."),
        Tool(([Description("The menu, whole, as describe menu shows.")] JsonElement menu) => SaveMenu(draft, menu), "save_menu",
            "Replaces the app's menu: the pages in it, in order and nested."),
        Tool(() => draft.Files.TryGetValue(FooterRules.Path, out var footer) ? (object?)footer : "There's no footer.", "get_footer", "The app's footer."),
        Tool(([Description("The footer, whole, as describe footer shows.")] JsonElement footer) => SaveFooter(draft, footer), "save_footer",
            "Adds the app's footer (text, links, images and the like, shown under every page), or replaces it.")
    ];

    private static object Read(AiDraft draft, string? file, string missing) => file is not null ? draft.Files[file]! : missing;

    /// <summary>Gives each component, data item, handler and variable that has none an id.</summary>
    internal static void FillIds(PageDocument page)
    {
        var used = new HashSet<string>(StringComparer.Ordinal);
        string Next(string prefix)
        {
            string id;
            do
                id = $"{prefix}-{Guid.NewGuid().ToString("N")[..8]}";
            while (!used.Add(id));
            return id;
        }
        void Handlers(IEnumerable<ComponentEventHandler> handlers)
        {
            foreach (var handler in handlers)
            {
                if (string.IsNullOrWhiteSpace(handler.Id))
                    handler.Id = Next("h");
                Handlers(handler.OnSuccess);
                Handlers(handler.OnFailure);
            }
        }
        void Items(IEnumerable<DataItem> items)
        {
            foreach (var item in items)
            {
                if (string.IsNullOrWhiteSpace(item.Id))
                    item.Id = Next("d");
                Handlers(item.Events);
            }
        }
        void Components(IEnumerable<PageComponent> components)
        {
            foreach (var component in components)
            {
                if (string.IsNullOrWhiteSpace(component.Id))
                    component.Id = Next("c");
                Handlers(component.Events);
                Items(component.Data);
                foreach (var slot in component.Slots.Values)
                    Components(slot);
            }
        }
        Components(page.Components);
        Components(page.Frames);
        Items(page.Data);
        Handlers(page.Events);
        foreach (var variable in page.Variables.Where(v => string.IsNullOrWhiteSpace(v.Id)))
            variable.Id = Next("v");
    }

    /// <summary>Adds or replaces a page in the draft, if it checks.</summary>
    public async Task<AiChangeResult> SavePageAsync(AiDraft draft, JsonElement json, CancellationToken token = default)
    {
        PageDocument page;
        try
        {
            page = PageRules.Parse(json.GetRawText(), "the page");
        }
        catch (Exception e) when (e is GearsException or JsonException)
        {
            return AiChangeResult.Refused("Not saved.", [e.Message]);
        }
        page.Name = page.Name.Trim();
        PageRules.Upgrade(page);
        page.Version = PageRules.Version;
        FillIds(page);
        if (await checker.PageAsync(draft, page, token) is { Count: > 0 } issues)
            return AiChangeResult.Refused($"The page {page.Name} isn't saved. Fix these and send it again.", issues);
        var existing = AiChecker.PageFile(draft, page.Name);
        if (existing is not null)
            draft.Files.Remove(existing);
        draft.Files[PageRules.PathOf(page.Name)] = JsonNode.Parse(PageRules.Serialize(page));
        draft.Note("page", page.Name, existing is null ? "Add" : "Change");
        var inMenu = Contains(AiChecker.Navigation(draft).Menu, page.Name);
        // How it looks (AI-Build-Quality-Plan step 3): saved, but said, so the next save fixes it.
        var design = PageDesign.Warnings(page, draft.Model);
        string[] warnings =
        [
            .. existing is null && !inMenu && draft.Files.ContainsKey(AppBuilderRules.NavigationPath) ? [$"{page.Name} isn't in the menu: add it with save_menu so people can reach it."] : Array.Empty<string>(),
            .. design.Count > 0 ? [.. design, $"Fix these and save {page.Name} again (describe design has the recipes)."] : Array.Empty<string>()
        ];
        return AiChangeResult.Done(existing is null ? $"Added the page {page.Name}." : $"Saved the page {page.Name}.", warnings);
    }

    private static bool Contains(IEnumerable<AppMenuItem> menu, string name)
        => menu.Any(i => string.Equals(i.Name, name, StringComparison.OrdinalIgnoreCase) || Contains(i.Children, name));

    private static AiChangeResult RemovePage(AiDraft draft, string name)
    {
        if (AiChecker.PageFile(draft, name) is not { } file)
            return AiChangeResult.Refused("Nothing removed.", [$"There's no page named {name}."]);
        var actual = Path.GetFileNameWithoutExtension(file);
        var others = AiChecker.Pages(draft).Where(p => p.Name != actual).ToList();
        var remaining = others;
        var broken = others.SelectMany(p => PageRules.CheckLinks(p, remaining).Select(i => $"{p.Name}: {i.Message}")).ToList();
        var footer = AiChecker.Footer(draft);
        if (footer is not null)
            broken.AddRange(PageRules.CheckLinks(new PageDocument { Name = "", Components = footer.Components }, remaining).Select(i => $"The footer: {i.Message}"));
        if (broken.Count > 0)
            return AiChangeResult.Refused($"{actual} isn't removed: pages go to it.", broken);
        draft.Files.Remove(file);
        if (draft.Files.ContainsKey(AppBuilderRules.NavigationPath))
        {
            var menu = AiChecker.Navigation(draft);
            AppBuilderRules.RemovePage(menu, actual);
            draft.Files[AppBuilderRules.NavigationPath] = JsonNode.Parse(AppBuilderRules.Serialize(menu));
        }
        draft.Note("page", actual, "Remove");
        return AiChangeResult.Done($"Removed the page {actual}, and took it out of the menu.");
    }

    private async Task<AiChangeResult> SaveModuleAsync(AiDraft draft, JsonElement json, CancellationToken token)
    {
        ModuleDocument module;
        try
        {
            module = ModuleRules.Parse(json.GetRawText(), "the module");
        }
        catch (Exception e) when (e is GearsException or JsonException)
        {
            return AiChangeResult.Refused("Not saved.", [e.Message]);
        }
        module.Name = module.Name.Trim();
        ModuleDocument.Upgrade(module);
        if (module.Generated is not null)
            module.Generated.Edited = true;
        FillIds(module.AsPage());
        if (await checker.ModuleAsync(draft, module, token) is { Count: > 0 } issues)
            return AiChangeResult.Refused($"The module {module.Name} isn't saved. Fix these and send it again.", issues);
        var existing = AiChecker.ModuleFile(draft, module.Name);
        if (existing is not null)
            draft.Files.Remove(existing);
        draft.Files[ModuleRules.PathOf(module.Name)] = JsonNode.Parse(ModuleRules.Serialize(module));
        draft.Note("module", module.Name, existing is null ? "Add" : "Change");
        // The pages that place it, against its inputs now.
        var modules = AiChecker.Modules(draft);
        var placing = AiChecker.Pages(draft).SelectMany(p => PageRules.CheckModules(p, modules).Select(i => $"{p.Name}: {i.Message}")).ToList();
        return AiChangeResult.Done(existing is null ? $"Added the module {module.Name}." : $"Saved the module {module.Name}.", [.. placing]);
    }

    private static AiChangeResult RemoveModule(AiDraft draft, string name)
    {
        if (AiChecker.ModuleFile(draft, name) is not { } file)
            return AiChangeResult.Refused("Nothing removed.", [$"There's no module named {name}."]);
        var actual = Path.GetFileNameWithoutExtension(file);
        var modules = AiChecker.Modules(draft).Where(m => m.Name != actual).ToList();
        var placing = AiChecker.Pages(draft).SelectMany(p => PageRules.CheckModules(p, modules).Select(i => $"{p.Name}: {i.Message}")).ToList();
        if (placing.Count > 0)
            return AiChangeResult.Refused($"{actual} isn't removed: pages place it.", placing);
        draft.Files.Remove(file);
        draft.Note("module", actual, "Remove");
        return AiChangeResult.Done($"Removed the module {actual}.");
    }

    private static AiChangeResult SaveMenu(AiDraft draft, JsonElement json)
    {
        AppNavigation menu;
        try
        {
            menu = AppBuilderRules.Parse<AppNavigation>(json.GetRawText(), AppBuilderRules.NavigationPath);
        }
        catch (Exception e) when (e is GearsException or JsonException)
        {
            return AiChangeResult.Refused("Not saved.", [e.Message]);
        }
        // The Files page turned off leaves the menu with it.
        if (menu.Files is null)
            AppBuilderRules.RemovePage(menu, AppBuilderRules.FilesPage);
        if (AiChecker.Navigation(draft, menu) is { Count: > 0 } issues)
            return AiChangeResult.Refused("The menu isn't saved.", issues);
        draft.Files[AppBuilderRules.NavigationPath] = JsonNode.Parse(AppBuilderRules.Serialize(menu));
        draft.Note("menu", "", "Change");
        return AiChangeResult.Done("Saved the menu.");
    }

    private static AiChangeResult SaveFooter(AiDraft draft, JsonElement json)
    {
        PageDocument footer;
        try
        {
            footer = FooterRules.Parse(json.GetRawText());
        }
        catch (Exception e) when (e is GearsException or JsonException)
        {
            return AiChangeResult.Refused("Not saved.", [e.Message]);
        }
        PageRules.Upgrade(footer);
        footer.Version = PageRules.Version;
        FillIds(footer);
        if (AiChecker.Footer(draft, footer) is { Count: > 0 } issues)
            return AiChangeResult.Refused("The footer isn't saved.", issues);
        var existed = draft.Files.ContainsKey(FooterRules.Path);
        draft.Files[FooterRules.Path] = JsonNode.Parse(PageRules.Serialize(footer));
        draft.Note("footer", "", existed ? "Change" : "Add");
        return AiChangeResult.Done("Saved the footer.");
    }

    // ---- Automations ----

    /// <summary>Workflows.</summary>
    public IReadOnlyList<AIFunction> Workflows(AiDraft draft) =>
    [
        Tool(([Description("The workflow's name.")] string name) => Read(draft, AiChecker.WorkflowFile(draft, name), $"There's no workflow named {name}."), "get_workflow",
            "A workflow: its nodes (each with its settings) and the connections between them."),
        Tool(async ([Description("The workflow, whole, as describe workflows shows.")] JsonElement workflow, CancellationToken token) => await SaveWorkflowAsync(draft, workflow, token),
            "save_workflow", "Adds a workflow, or replaces the one by its name. Look up each node's settings with describe first."),
        Tool(([Description("The workflow's name.")] string name) => RemoveWorkflow(draft, name), "remove_workflow", "Removes a workflow.")
    ];

    /// <summary>Adds or replaces a workflow in the draft, unless it has errors; its warnings come back.</summary>
    public async Task<AiChangeResult> SaveWorkflowAsync(AiDraft draft, JsonElement json, CancellationToken token = default)
    {
        PipelineDefinition workflow;
        try
        {
            workflow = PipelineDefinition.Parse(json.GetRawText());
        }
        catch (Exception e) when (e is GearsException or JsonException)
        {
            return AiChangeResult.Refused("Not saved.", [e.Message]);
        }
        workflow.Name = workflow.Name?.Trim() ?? "";
        if (workflow.Name.Length == 0)
            return AiChangeResult.Refused("Not saved.", ["Name the workflow."]);
        var (errors, warnings) = await checker.WorkflowAsync(draft, workflow, token);
        if (errors.Count > 0)
            return AiChangeResult.Refused($"The workflow {workflow.Name} isn't saved. Fix these and send it again.", errors);
        var existing = AiChecker.WorkflowFile(draft, workflow.Name);
        if (existing is not null)
            draft.Files.Remove(existing);
        draft.Files[$"{Automation.WorkflowService.WorkflowsFolder}/{workflow.Name}.json"] = JsonNode.Parse(workflow.ToJson());
        draft.Note("workflow", workflow.Name, existing is null ? "Add" : "Change");
        return AiChangeResult.Done(existing is null ? $"Added the workflow {workflow.Name}." : $"Saved the workflow {workflow.Name}.", [.. warnings]);
    }

    private static AiChangeResult RemoveWorkflow(AiDraft draft, string name)
    {
        if (AiChecker.WorkflowFile(draft, name) is not { } file)
            return AiChangeResult.Refused("Nothing removed.", [$"There's no workflow named {name}."]);
        draft.Files.Remove(file);
        draft.Note("workflow", Path.GetFileNameWithoutExtension(file), "Remove");
        return AiChangeResult.Done($"Removed the workflow {Path.GetFileNameWithoutExtension(file)}.");
    }
}
