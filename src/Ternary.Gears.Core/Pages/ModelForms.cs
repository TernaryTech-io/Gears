using System.Text.Json.Nodes;
using Ternary.Gears.Modeling;
using Ternary.Gears.Views;

namespace Ternary.Gears.Pages;

/// <summary>A module Gears made from a model: which model, which kind, and whether it's still Gears' to change.</summary>
public sealed class GeneratedModule
{
    /// <summary>The model it was made from.</summary>
    public string Model { get; set; } = string.Empty;

    /// <summary><c>form</c> (creates and edits a record) or <c>details</c> (shows one).</summary>
    public string Kind { get; set; } = ModelForms.Form;

    /// <summary>Someone edited it: it's theirs, and no longer follows the model.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public bool Edited { get; set; }

    /// <summary>Its model was deleted (it's kept because it was edited, or a page places it).</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public bool Gone { get; set; }
}

/// <summary>
/// The forms Gears makes for each model of the Project Database (with "Make forms for models" on):
/// two modules, <c>&lt;Model&gt; form</c> (it edits the record its <c>record</c> data input is given,
/// a Record item of the page's, or creates one when that has none) and <c>&lt;Model&gt; details</c> (the
/// same in View mode). While untouched
/// they follow the model on every save: fields added, removed and renamed, the model renamed (and
/// the pages placing them with it). Once someone edits one it's theirs. A deleted model's untouched
/// forms go (unless a page places them); the others are marked <see cref="GeneratedModule.Gone"/>.
/// </summary>
public static class ModelForms
{
    public const string Form = "form", Details = "details";

    /// <summary>Whether forms are made for models: the setting, or (unset) whether the project has an Application.</summary>
    public static bool Enabled(AppApplication application) => application.MakeForms ?? application.HasApplication;

    /// <summary>The models forms are made for: those of the Project Database in a project's working copy, datasets aside.</summary>
    public static List<RecordModel> ModelsOf(Workspaces.ProjectWorkspace workspace, Records.GearsProject project)
    {
        if (!File.Exists(Path.Combine(workspace.Root(project), Workspaces.ProjectWorkspace.SpecPath)))
            return [];
        var datasets = workspace.ReadDatasets(project).Select(d => d.Name).ToHashSet(StringComparer.Ordinal);
        List<RecordModel> models = [.. ModelMapper.Read(workspace.ReadSpec(project)).Models.Where(m => m.Source is null && !datasets.Contains(m.Name))];
        Modeling.ModelFormSettings.Apply(models, Modeling.ModelFormSettings.Read(workspace.Root(project)));
        return models;
    }

    /// <summary>The module's name for a model's form or details.</summary>
    public static string NameOf(string model, string kind) => kind == Form ? $"{model} form" : $"{model} details";

    /// <summary>
    /// A model's form (or details) as Gears makes it. With <paramref name="models"/> (the project's),
    /// it also picks the record the model's in for other models' single-sided has-manys
    /// (<c>OrderLine</c>'s Order, for <c>Order.Lines</c>).
    /// </summary>
    public static ModuleDocument Make(RecordModel model, string kind, IReadOnlyList<RecordModel>? models = null)
    {
        var form = kind == Form;
        var inputs = new List<PageComponent>();
        var y = 0;
        var kept = models is null ? [] : ModelMapper.KeptOn(new ModelDocument { Models = [.. models] }, model.Name).DistinctBy(k => k.Name).ToList();
        // Each property but Id, lists (Files aside) and those hidden on forms (Form tab), then the
        // relations' keys, then the keys other models keep on it.
        var fields = model.Properties.Where(p => p.Name != "Id" && (!p.Array || p.File) && p.Form?.Hidden != true)
            .Select(p => (p.Position, Field: p.Name, Label: p.Label, Type: InputOf(p), Property: (PropertyModel?)p))
            .Concat(model.Relations.Where(r => r.Kind == RelationKind.HasOne && ModelMapper.ForeignKeyOf(r) is not null)
                .Select(r => (r.Position, Field: ModelMapper.ForeignKeyOf(r)!, Label: (string?)Words(r.Name), Type: "select", Property: (PropertyModel?)null)))
            .Select((f, i) => (f, i)).OrderBy(x => x.f.Position ?? int.MaxValue).ThenBy(x => x.i).Select(x => x.f)
            .Concat(kept.Select(k => ((int?)null, Field: k.Name, Label: (string?)Words(k.Model), Type: "select", Property: (PropertyModel?)null)));
        foreach (var (_, field, label, type, property) in fields)
        {
            var height = ComponentCatalog.Find(type)!.Height;
            inputs.Add(new PageComponent
            {
                Id = $"in{inputs.Count + 1}", Type = type, Name = Camel(field.EndsWith("Id", StringComparison.Ordinal) && field.Length > 2 && type == "select" ? field[..^2] : field) + "Input",
                Layout = new GridLayout { X = 0, Y = y, W = 12, H = height },
                Props = { ["field"] = field, ["label"] = label ?? Words(field) }
            });
            if (property is not null)
                Apply(inputs[^1], property);
            y += height;
        }
        var formHeight = Math.Max(20, y + 18);
        return new ModuleDocument
        {
            Name = NameOf(model.Name, kind),
            Description = form
                ? $"Edits the {model.Name} the page gives it (its data input record), or creates one when there's none. Made by Gears from the model: it follows the model until it's edited."
                : $"Shows the {model.Name} the page gives it (its data input record). Made by Gears from the model: it follows the model until it's edited.",
            Width = 6, Height = formHeight,
            Generated = new GeneratedModule { Model = model.Name, Kind = kind },
            // A data input: the page gives it one of its Record items of the model.
            Data = [new DataItem { Id = "record", Name = "record", Kind = DataItemKinds.Record, Model = model.Name, Input = true }],
            Components =
            [
                new PageComponent
                {
                    Id = "form", Type = ComponentCatalog.Form, Name = Camel(model.Name) + (form ? "Form" : "Details"),
                    Layout = new GridLayout { X = 0, Y = 0, W = 12, H = formHeight },
                    Props =
                    {
                        ["data"] = new JsonObject { ["item"] = "record" }, ["mode"] = form ? "edit" : "view",
                        ["title"] = form ? model.Name : $"{model.Name} details",
                        // Details only shows the record: no Submit or Reset.
                        ["showFooter"] = form
                    },
                    Slots = { ["body"] = inputs }
                }
            ]
        };
    }

    /// <summary>
    /// A property's Form tab on its input: the input's kind and look (placeholder, help, mask,
    /// format, decimals, a file's types and size), and its least and most for the pickers. Decimals and
    /// doubles are typed as numbers with their decimals, as a stepper takes whole numbers.
    /// </summary>
    private static void Apply(PageComponent input, PropertyModel p)
    {
        var form = p.Form;
        var props = input.Props;
        if (input.Type == "numberInput")
        {
            var whole = p.Type is PropertyType.Int or PropertyType.Long;
            var format = form?.Input is { Length: > 0 } chosen ? chosen : whole ? null : "number";
            if (format is not null)
                props["format"] = format;
            if ((form?.Decimals ?? (whole ? (int?)null : Math.Clamp(p.Scale ?? 2, 0, 6))) is { } places && format is not (null or "stepper"))
                props["decimals"] = places;
        }
        if (form?.Placeholder is { Length: > 0 } placeholder && ComponentCatalog.Find(input.Type)?.Property("placeholder") is not null)
            props["placeholder"] = placeholder;
        if (form?.Help is { Length: > 0 } help)
            props["helpText"] = help;
        if (form?.Mask is { Length: > 0 } mask && input.Type == "textInput")
            props["mask"] = mask;
        if (input.Type == "fileInput" && form?.Accept is { Length: > 0 } accept)
            props["accept"] = accept;
        if (input.Type == "fileInput" && form?.MaxSize is { } maxSize)
            props["maxSize"] = maxSize;
        if (input.Type == "fileInput" && form?.Storage is { Length: > 0 } storage)
            props["storage"] = storage;
        if (input.Type == "fileInput" && p.Array)
            props["multiple"] = true;
        // The pickers keep to the least and most (the form checks them either way).
        if (input.Type is "numberInput" or "dateInput" or "dateTimeInput" or "timeInput")
        {
            if (Bound(p, p.Minimum) is { } min)
                props["min"] = min;
            if (Bound(p, p.Maximum) is { } max)
                props["max"] = max;
        }
    }

    /// <summary>A least or most as its input takes it: a number, a date, a moment in UTC, or HH:mm.</summary>
    private static JsonNode? Bound(PropertyModel p, string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return null;
        var text = value.Trim();
        return p.Type switch
        {
            PropertyType.Int or PropertyType.Long or PropertyType.Decimal or PropertyType.Double
                => double.TryParse(text, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var n) ? JsonValue.Create(n) : null,
            PropertyType.Time => JsonValue.Create(text.Length > 5 ? text[..5] : text),
            PropertyType.DateTime => JsonValue.Create(text.EndsWith('Z') ? text : text + "Z"),
            _ => JsonValue.Create(text)
        };
    }

    /// <summary>The input a property is edited with: its Form tab's (a text area for text), or its kind's.</summary>
    private static string InputOf(PropertyModel p) => p.Form?.Input == "textArea" && p.Type == PropertyType.String ? "textArea" : p.File ? "fileInput" : p.Type switch
    {
        PropertyType.Int or PropertyType.Long or PropertyType.Decimal or PropertyType.Double => "numberInput",
        PropertyType.Bool => "checkbox",
        PropertyType.Date => "dateInput",
        PropertyType.DateTime => "dateTimeInput",
        PropertyType.Time => "timeInput",
        PropertyType.String when p.TextFormat is { } format && format != TextFormat.Plain => "textArea",
        _ => "textInput"
    };

    /// <summary>
    /// Brings the generated forms in a working copy up to date with <paramref name="after"/> (the
    /// models of the Project Database, datasets aside), and makes forms for the models in
    /// <paramref name="added"/>. What changed, for the commit message; empty for nothing.
    /// </summary>
    public static List<string> Sync(string root, IReadOnlyList<RecordModel> after, IReadOnlyCollection<string> added)
    {
        List<string> done = [];
        var modules = ModuleService.ReadAll(root).ToList();
        var pages = PageService.ReadAll(root);
        bool Placed(string name) => pages.Any(p => PageRules.All(p).Any(c => c.Component.Type == ComponentCatalog.Module
            && string.Equals(c.Component.Props.GetValueOrDefault("module")?.GetValue<string>(), name, StringComparison.OrdinalIgnoreCase)));
        void Write(ModuleDocument m)
        {
            Directory.CreateDirectory(Path.Combine(root, ModuleRules.Folder));
            File.WriteAllText(Path.Combine(root, ModuleRules.PathOf(m.Name)), ModuleRules.Serialize(m));
        }
        void Delete(string name) => File.Delete(Path.Combine(root, ModuleRules.PathOf(name)));

        foreach (var module in modules.Where(m => m.Generated is not null))
        {
            var made = module.Generated!;
            var model = after.FirstOrDefault(m => m.Name == made.Model)
                ?? after.FirstOrDefault(m => m.OriginalName == made.Model && m.OriginalName != m.Name);
            if (model is null)
            {
                if (made.Gone)
                    continue;
                if (!made.Edited && !Placed(module.Name))
                {
                    Delete(module.Name);
                    done.Add($"removed {module.Name}");
                }
                else
                {
                    made.Gone = true;
                    Write(module);
                    done.Add($"marked {module.Name} (its model is gone)");
                }
                continue;
            }
            if (made.Edited)
            {
                if (made.Model != model.Name)
                {
                    made.Model = model.Name;
                    Write(module);
                }
                continue;
            }
            var fresh = Make(model, made.Kind, after);
            if (fresh.Name != module.Name)
            {
                // The model was renamed: so are its forms, on the pages too (unless the name's taken).
                if (modules.Any(m => string.Equals(m.Name, fresh.Name, StringComparison.OrdinalIgnoreCase)))
                    continue;
                Delete(module.Name);
                ModuleService.RenameOnPages(root, module.Name, fresh.Name);
                done.Add($"renamed {module.Name} to {fresh.Name}");
            }
            else if (ModuleRules.Serialize(fresh) == ModuleRules.Serialize(module))
                continue;
            else
                done.Add($"updated {fresh.Name}");
            Write(fresh);
        }

        foreach (var model in after.Where(m => added.Contains(m.Name)))
            foreach (var kind in new[] { Form, Details })
            {
                var name = NameOf(model.Name, kind);
                if (modules.Any(m => string.Equals(m.Name, name, StringComparison.OrdinalIgnoreCase) || (m.Generated?.Model == model.Name && m.Generated.Kind == kind)))
                    continue;
                Write(Make(model, kind, after));
                done.Add($"made {name}");
            }
        return done;
    }

    private static string Camel(string name)
    {
        var letters = new string([.. name.Where(char.IsLetterOrDigit)]);
        return letters.Length == 0 ? "model" : char.ToLowerInvariant(letters[0]) + letters[1..];
    }

    /// <summary>A name as words: CreatedAt → Created at.</summary>
    private static string Words(string name)
    {
        var words = System.Text.RegularExpressions.Regex.Replace(name, "([a-z0-9])([A-Z])", "$1 $2").Replace('_', ' ').Trim();
        return words.Length == 0 ? name : char.ToUpperInvariant(words[0]) + words[1..].ToLowerInvariant();
    }
}
