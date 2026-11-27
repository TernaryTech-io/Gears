using System.ComponentModel;
using System.Text;
using Microsoft.Extensions.AI;
using Ternary.Gears.Modeling;
using Ternary.Gears.Sharing;

namespace Ternary.Gears.Ai;

/// <summary>
/// The AI's tools (AI-Studio-Plan step 2): Gears' own operations over a turn's draft, so it builds
/// in the framework rather than writing code. Each change is checked as the Studio checks it; one
/// that doesn't pass isn't kept, and what's wrong comes back for the model to fix. Reading tools
/// see the draft, so a turn sees its own changes.
/// </summary>
public static class AiTools
{
    private static AIFunctionFactoryOptions Options(string name, string description) => new() { Name = name, Description = description, SerializerOptions = AiSpecs.Json };

    private static AIFunction Tool(Delegate body, string name, string description) => AIFunctionFactory.Create(body, Options(name, description));

    /// <summary>The tools every chat has: the project at a glance, the reference, and the whole check.</summary>
    public static IReadOnlyList<AIFunction> Common(AiDraft draft) =>
    [
        Tool(() => Overview(draft), "gears_overview",
            "The project at a glance: its models (properties and relations), datasets, pages, modules, workflows and menu, as this turn has them. Read it first."),
        Tool(([Description("A topic: one of " + AiReference.TopicList + ".")] string topic) => AiReference.Topic(topic), "describe",
            "Gears' reference on a topic: how its documents are shaped and what their parts mean."),
        Tool(() => Check(draft), "check_project",
            "Checks the whole project as this turn has it, as Gears will when the turn is saved. Run it before you finish.")
    ];

    /// <summary>The Model Builder's tools: models and datasets, and renaming them.</summary>
    public static IReadOnlyList<AIFunction> Models(AiDraft draft) =>
    [
        Tool(([Description("The model's name.")] string name) => GetModel(draft, name), "get_model", "A model: its properties and relations."),
        Tool(([Description("The model, whole: properties and relations left out are removed.")] AiModel model) => SaveModel(draft, model), "save_model",
            "Adds a model, or replaces the one by its name. Send it whole: properties and relations left out are removed, with their data at the next build. Save the models a relation targets first."),
        Tool(([Description("The model's name.")] string name) => RemoveModel(draft, name), "remove_model",
            "Removes a model; its records go at the next build. Relations to it must go first."),
        Tool(([Description("Its name now.")] string from, [Description("Its new name.")] string to) => RenameModel(draft, from, to), "rename_model",
            "Renames a model, keeping its records; relations to it follow."),
        Tool(([Description("The model.")] string model, [Description("The property's (or relation's) name now.")] string from, [Description("Its new name.")] string to)
            => RenameField(draft, model, from, to), "rename_property",
            "Renames a property or relation of a model, keeping its values."),
        Tool(([Description("The dataset's name.")] string name) => GetDataset(draft, name), "get_dataset", "A dataset (a pick list) and its values."),
        Tool(([Description("The dataset, whole.")] AiDataset dataset) => SaveDataset(draft, dataset), "save_dataset",
            "Adds a dataset (a pick list, such as statuses), or replaces the one by its name. A model uses it through a HasOne relation to it."),
        Tool(([Description("The dataset's name.")] string name) => RemoveDataset(draft, name), "remove_dataset", "Removes a dataset. Relations to it must go first.")
    ];

    // ---- The project at a glance ----

    /// <summary>The project at a glance, as the turn has it.</summary>
    public static string Overview(AiDraft draft)
    {
        var text = new StringBuilder();
        text.Append("Project ").Append(draft.Project.Name).Append(" (database: ").Append(draft.Project.Provider).AppendLine(").");
        var models = draft.Model.Models.Where(m => !m.Shape).ToList();
        text.AppendLine(models.Count == 0 ? "Models: none yet." : "Models:");
        foreach (var model in models)
        {
            text.Append("- ").Append(model.Name);
            if (Kind(model) is { } kind)
                text.Append(" [").Append(kind).Append(']');
            text.Append(": ").AppendJoin(", ", model.Properties.Select(p => $"{p.Name} ({p.Type}{(p.Array ? " list" : "")}{(p.Required ? ", required" : "")})"));
            if (model.Relations.Count > 0)
                text.Append("; relations: ").AppendJoin(", ", model.Relations.Select(r => $"{r.Name} ({r.Kind} {r.Target})"));
            text.AppendLine();
        }
        if (draft.Model.Datasets.Count > 0)
        {
            text.AppendLine("Datasets:");
            foreach (var dataset in draft.Model.Datasets)
                text.Append("- ").Append(dataset.Name).Append(" (").Append(dataset.ValueType).Append(dataset.Multiple ? ", several" : "").Append("): ")
                    .AppendJoin(", ", dataset.Values.Select(v => v.Display is null ? v.Value : $"{v.Value} \"{v.Display}\"")).AppendLine();
        }
        var shapes = draft.Model.Models.Where(m => m.Shape).Select(m => m.Name).ToList();
        if (shapes.Count > 0)
            text.Append("Shapes (structures for automations): ").AppendJoin(", ", shapes).AppendLine();
        foreach (var (kind, label) in new[] { ("page", "Pages"), ("module", "Modules"), ("workflow", "Workflows") })
        {
            var names = draft.Files.Keys.Select(ProjectImport.FolderItem).Where(i => i?.Kind == kind).Select(i => i!.Value.Name).ToList();
            text.Append(label).Append(": ").Append(names.Count == 0 ? "none yet" : string.Join(", ", names)).AppendLine(".");
        }
        return text.ToString();
    }

    /// <summary>What kind of model it is, when it isn't the project's own plain kind.</summary>
    private static string? Kind(RecordModel model)
        => model.View ? "view" : model.Source is { Length: > 0 } source ? $"from the data source {source}" : model.FileType ? "file type" : model.Embedded ? "embedded" : null;

    /// <summary>Why the AI can't change a model, if it can't: its schema is a data source's.</summary>
    private static string? Fixed(RecordModel model)
        => model.View ? $"{model.Name} is a view: its columns are its query's."
            : model.Source is { Length: > 0 } source ? $"{model.Name} comes from the data source {source}: its schema is the source's." : null;

    // ---- Models ----

    private static object GetModel(AiDraft draft, string name)
        => draft.Model.Models.FirstOrDefault(m => AiSpecs.Same(m.Name, name)) is { } model ? AiSpecs.Of(model) : $"There's no model named {name}.";

    /// <summary>Adds or replaces a model in the draft, if the whole model document still checks.</summary>
    public static AiChangeResult SaveModel(AiDraft draft, AiModel spec)
    {
        if (string.IsNullOrWhiteSpace(spec.Name))
            return AiChangeResult.Refused("Not saved.", ["Name the model."]);
        var existing = draft.Model.Models.FirstOrDefault(m => AiSpecs.Same(m.Name, spec.Name));
        if (existing is not null && Fixed(existing) is { } why)
            return AiChangeResult.Refused("Not saved.", [why]);
        var document = AiSpecs.Clone(draft.Model);
        var model = AiSpecs.Apply(spec, existing);
        var at = existing is null ? -1 : draft.Model.Models.IndexOf(existing);
        if (at >= 0)
            document.Models[at] = model;
        else
            document.Models.Add(model);
        if (AiChecks.Model(document, draft.Project.Provider) is { Count: > 0 } issues)
            return AiChangeResult.Refused($"{model.Name} isn't saved. Fix these and send it again.", issues);

        var dropped = existing is null ? [] : existing.Properties.Where(p => !model.Properties.Any(n => AiSpecs.Same(n.Name, p.Name))).Select(p => p.Name)
            .Concat(existing.Relations.Where(r => !model.Relations.Any(n => AiSpecs.Same(n.Name, r.Name))).Select(r => r.Name)).ToList();
        draft.Model = document;
        draft.Note("model", model.Name, existing is null ? "Add" : "Change");
        return AiChangeResult.Done(existing is null ? $"Added the model {model.Name}." : $"Saved the model {model.Name}.",
            dropped.Count == 0 ? [] : [$"This removes {string.Join(", ", dropped)} from {model.Name}: their values go at the next build."]);
    }

    private static AiChangeResult RemoveModel(AiDraft draft, string name)
    {
        var existing = draft.Model.Models.FirstOrDefault(m => AiSpecs.Same(m.Name, name));
        if (existing is null)
            return AiChangeResult.Refused("Nothing removed.", [$"There's no model named {name}."]);
        var document = AiSpecs.Clone(draft.Model);
        document.Models.RemoveAt(draft.Model.Models.IndexOf(existing));
        if (AiChecks.Model(document, draft.Project.Provider) is { Count: > 0 } issues)
            return AiChangeResult.Refused($"{existing.Name} isn't removed.", issues);
        draft.Model = document;
        draft.Note("model", existing.Name, "Remove");
        return AiChangeResult.Done($"Removed the model {existing.Name}.", $"{existing.Name}'s records go at the next build.");
    }

    private static AiChangeResult RenameModel(AiDraft draft, string from, string to)
    {
        var existing = draft.Model.Models.FirstOrDefault(m => AiSpecs.Same(m.Name, from));
        if (existing is null)
            return AiChangeResult.Refused("Nothing renamed.", [$"There's no model named {from}."]);
        if (Fixed(existing) is { } why)
            return AiChangeResult.Refused("Nothing renamed.", [why]);
        var document = AiSpecs.Clone(draft.Model);
        var oldName = existing.Name;
        foreach (var model in document.Models)
        {
            if (model.Name == oldName)
                model.Name = to.Trim();
            foreach (var relation in model.Relations.Where(r => r.Target == oldName))
                relation.Target = to.Trim();
        }
        if (AiChecks.Model(document, draft.Project.Provider) is { Count: > 0 } issues)
            return AiChangeResult.Refused($"{oldName} isn't renamed.", issues);
        draft.Model = document;
        draft.Renamed("model", oldName, to.Trim());
        return AiChangeResult.Done($"Renamed the model {oldName} to {to.Trim()}; its records stay.");
    }

    private static AiChangeResult RenameField(AiDraft draft, string modelName, string from, string to)
    {
        var document = AiSpecs.Clone(draft.Model);
        var model = document.Models.FirstOrDefault(m => AiSpecs.Same(m.Name, modelName));
        if (model is null)
            return AiChangeResult.Refused("Nothing renamed.", [$"There's no model named {modelName}."]);
        if (Fixed(model) is { } why)
            return AiChangeResult.Refused("Nothing renamed.", [why]);
        var property = model.Properties.FirstOrDefault(p => AiSpecs.Same(p.Name, from));
        var relation = model.Relations.FirstOrDefault(r => AiSpecs.Same(r.Name, from));
        if (property is null && relation is null)
            return AiChangeResult.Refused("Nothing renamed.", [$"{model.Name} has no property or relation named {from}."]);
        var oldName = property?.Name ?? relation!.Name;
        if (property is not null)
            property.Name = to.Trim();
        else
        {
            relation!.Name = to.Trim();
            // The other side names it as its inverse.
            foreach (var other in document.Models.Where(m => m.Name == relation.Target).SelectMany(m => m.Relations).Where(r => r.Target == model.Name && r.InverseProperty == oldName))
                other.InverseProperty = to.Trim();
        }
        if (AiChecks.Model(document, draft.Project.Provider) is { Count: > 0 } issues)
            return AiChangeResult.Refused($"{model.Name}.{oldName} isn't renamed.", issues);
        draft.Model = document;
        draft.Note("model", model.Name, "Change");
        return AiChangeResult.Done($"Renamed {model.Name}.{oldName} to {to.Trim()}; its values stay.");
    }

    // ---- Datasets ----

    private static object GetDataset(AiDraft draft, string name)
        => draft.Model.Datasets.FirstOrDefault(d => AiSpecs.Same(d.Name, name)) is { } dataset ? AiSpecs.Of(dataset) : $"There's no dataset named {name}.";

    private static AiChangeResult SaveDataset(AiDraft draft, AiDataset spec)
    {
        if (string.IsNullOrWhiteSpace(spec.Name))
            return AiChangeResult.Refused("Not saved.", ["Name the dataset."]);
        var existing = draft.Model.Datasets.FirstOrDefault(d => AiSpecs.Same(d.Name, spec.Name));
        var document = AiSpecs.Clone(draft.Model);
        var dataset = AiSpecs.Apply(spec, existing);
        var at = existing is null ? -1 : draft.Model.Datasets.IndexOf(existing);
        if (at >= 0)
            document.Datasets[at] = dataset;
        else
            document.Datasets.Add(dataset);
        if (AiChecks.Model(document, draft.Project.Provider) is { Count: > 0 } issues)
            return AiChangeResult.Refused($"{dataset.Name} isn't saved.", issues);
        draft.Model = document;
        draft.Note("dataset", dataset.Name, existing is null ? "Add" : "Change");
        return AiChangeResult.Done(existing is null ? $"Added the dataset {dataset.Name}." : $"Saved the dataset {dataset.Name}.");
    }

    private static AiChangeResult RemoveDataset(AiDraft draft, string name)
    {
        var existing = draft.Model.Datasets.FirstOrDefault(d => AiSpecs.Same(d.Name, name));
        if (existing is null)
            return AiChangeResult.Refused("Nothing removed.", [$"There's no dataset named {name}."]);
        var document = AiSpecs.Clone(draft.Model);
        document.Datasets.RemoveAt(draft.Model.Datasets.IndexOf(existing));
        if (AiChecks.Model(document, draft.Project.Provider) is { Count: > 0 } issues)
            return AiChangeResult.Refused($"{existing.Name} isn't removed.", issues);
        draft.Model = document;
        draft.Note("dataset", existing.Name, "Remove");
        return AiChangeResult.Done($"Removed the dataset {existing.Name}.");
    }

    // ---- The whole check ----

    /// <summary>Everything wrong with the draft; none when it can be saved.</summary>
    public static IReadOnlyList<string> Check(AiDraft draft) => AiChecks.Model(draft);
}
