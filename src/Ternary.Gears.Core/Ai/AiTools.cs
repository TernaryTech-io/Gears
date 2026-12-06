using System.ComponentModel;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.AI;
using Ternary.Gears.Modeling;
using Ternary.Gears.Sharing;

namespace Ternary.Gears.Ai;

/// <summary>
/// The AI's tools (AI-Studio-Plan step 2): Gears' own operations over a turn's draft, so it builds
/// in the framework rather than writing code. Each change is checked as the Studio checks it; one
/// that doesn't pass isn't kept, and what's wrong comes back for the model to fix. Reading tools
/// see the draft, so a turn sees its own changes. <see cref="AiToolset"/> gives each chat its tools.
/// </summary>
public static class AiTools
{
    private static AIFunctionFactoryOptions Options(string name, string description) => new() { Name = name, Description = description, SerializerOptions = AiSpecs.Json };

    private static AIFunction Tool(Delegate body, string name, string description) => AIFunctionFactory.Create(body, Options(name, description));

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
        Tool(([Description("The dataset's name.")] string name) => RemoveDataset(draft, name), "remove_dataset", "Removes a dataset. Relations to it must go first."),
        Tool(([Description("The model's name.")] string model) => GetSamples(draft, model), "get_samples", "A model's sample records, as saved."),
        Tool(([Description("The model's name.")] string model, [Description("Its sample records, all of them: each its values by property name, a ref others link to, and a has-one relation by its name (a sample's ref, or a dataset's value).")] JsonElement records)
            => SaveSamples(draft, model, records), "save_samples",
            "Sets a model's sample records (describe samples), replacing those it had: realistic ones for trying the app, a handful to a few dozen. Save the samples of the models a relation names first. They load into Development at the next build."),
        Tool(([Description("The model's name.")] string model) => RemoveSamples(draft, model), "remove_samples", "Removes a model's sample records.")
    ];

    // ---- Samples ----

    private static object GetSamples(AiDraft draft, string model)
        => draft.Files.TryGetValue(AiSampleFiles.PathOf(NameOf(draft, model)), out var file) ? file! : $"{model} has no samples.";

    private static string NameOf(AiDraft draft, string model) => draft.Model.Models.FirstOrDefault(m => AiSpecs.Same(m.Name, model))?.Name ?? model.Trim();

    /// <summary>Sets a model's samples in the draft, if they fit its model and name samples there are.</summary>
    public static AiChangeResult SaveSamples(AiDraft draft, string model, JsonElement records)
    {
        if (records.ValueKind != JsonValueKind.Array || records.EnumerateArray().Any(r => r.ValueKind != JsonValueKind.Object))
            return AiChangeResult.Refused("Not saved.", ["Send the records as a list of objects."]);
        var name = NameOf(draft, model);
        List<JsonObject> list = [.. records.EnumerateArray().Select(r => JsonNode.Parse(r.GetRawText())!.AsObject())];
        var all = AiSampleFiles.Of(draft.Files);
        all[name] = list;
        if (AiSampleFiles.Check(draft.Model, name, list, all) is { Count: > 0 } issues)
            return AiChangeResult.Refused($"{name}'s samples aren't saved. Fix these and send them again.", issues.Take(20));
        var path = AiSampleFiles.PathOf(name);
        var existed = draft.Files.ContainsKey(path);
        draft.Files[path] = AiSampleFiles.File(list);
        draft.Note("sample data for", name, existed ? "Change" : "Add");
        return AiChangeResult.Done($"Saved {list.Count} sample {(list.Count == 1 ? "record" : "records")} for {name}. They load into Development at the next build (or with Load now, in the Model Builder).");
    }

    private static AiChangeResult RemoveSamples(AiDraft draft, string model)
    {
        var path = AiSampleFiles.PathOf(NameOf(draft, model));
        if (!draft.Files.TryGetValue(path, out var file))
            return AiChangeResult.Refused("Nothing removed.", [$"{model} has no samples."]);
        draft.Files.Remove(path);
        // Other samples that link to them stop it.
        var all = AiSampleFiles.Of(draft.Files);
        var broken = all.SelectMany(s => AiSampleFiles.Check(draft.Model, s.Key, s.Value, all)).ToList();
        if (broken.Count > 0)
        {
            draft.Files[path] = file;
            return AiChangeResult.Refused($"{NameOf(draft, model)}'s samples aren't removed: other samples link to them.", broken.Take(5));
        }
        draft.Note("sample data for", NameOf(draft, model), "Remove");
        return AiChangeResult.Done($"Removed {NameOf(draft, model)}'s samples; the next build takes them out of Development.");
    }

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
        var sampled = AiSampleFiles.Of(draft.Files);
        if (sampled.Count > 0)
            text.Append("Sample data: ").AppendJoin(", ", sampled.Select(s => $"{s.Key} ({s.Value.Count})")).AppendLine(".");
        var shapes = draft.Model.Models.Where(m => m.Shape).Select(m => m.Name).ToList();
        if (shapes.Count > 0)
            text.Append("Shapes (structures for automations): ").AppendJoin(", ", shapes).AppendLine();
        // The modules Gears made from models apart: what a record page places (AI-Build-Quality-Plan step 2).
        bool Made(string path) => draft.Files.GetValueOrDefault(path)?["generated"]?["model"] is not null;
        var madeModules = draft.Files.Keys.Where(p => ProjectImport.FolderItem(p)?.Kind == "module" && Made(p)).Select(p => ProjectImport.FolderItem(p)!.Value.Name).ToList();
        foreach (var (kind, label) in new[] { ("page", "Pages"), ("module", "Modules"), ("workflow", "Workflows") })
        {
            var names = draft.Files.Keys.Where(p => ProjectImport.FolderItem(p)?.Kind == kind && !(kind == "module" && Made(p)))
                .Select(p => ProjectImport.FolderItem(p)!.Value.Name).ToList();
            text.Append(label).Append(": ").Append(names.Count == 0 ? "none yet" : string.Join(", ", names)).AppendLine(".");
        }
        if (madeModules.Count > 0)
            text.Append("Modules Gears made from the models (a record page places them, giving the data input record one of its Record items of the model; with no record, the form makes one): ")
                .AppendJoin(", ", madeModules).AppendLine(".");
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
        draft.SyncForms();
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
        draft.SyncForms();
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
        draft.SyncForms();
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
        draft.SyncForms();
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
        draft.SyncForms();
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
        draft.SyncForms();
        draft.Note("dataset", existing.Name, "Remove");
        return AiChangeResult.Done($"Removed the dataset {existing.Name}.");
    }
}
