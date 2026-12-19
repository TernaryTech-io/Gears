using System.Text.Json.Nodes;

namespace Ternary.Gears.Pages;

/// <summary>
/// Forms that people who only view can submit (Authentication plan AU11, decision 12): Viewers,
/// people given the app, and anyone signed in on a page open to everyone. A Builder turns it on
/// for a form in Create mode; then such a person creates records with it, setting only its
/// inputs' fields, and uploads files into its file inputs. Everything else stays Editors' and up.
/// </summary>
public static class SubmitRules
{
    /// <summary>The Form property that turns it on.</summary>
    public const string ViewersCanSubmit = "viewersCanSubmit";

    /// <summary>The component types that are a form's inputs, as the runtime has them.</summary>
    public static readonly IReadOnlySet<string> Inputs = new HashSet<string>(StringComparer.Ordinal)
    {
        "textInput", "textArea", "codeEditor", "richTextEditor", "select", "multiSelect", "tags", "numberInput", "slider", "rating",
        "checkbox", "checkboxGroup", "checkboxTree", "listBox", "radioGroup", "segmentedControl", "switch", "switchGroup", "dateInput", "dateRange", "datePicker",
        "timeInput", "dateTimeInput", FileInput
    };

    /// <summary>The file input's type.</summary>
    public const string FileInput = "fileInput";

    /// <summary>
    /// The form with id <paramref name="component"/> on <paramref name="page"/>, when people who only
    /// view may submit it: a Form, in Create mode, with <see cref="ViewersCanSubmit"/> on.
    /// </summary>
    /// <exception cref="GearsException">There's no such form, or it isn't theirs to submit.</exception>
    public static PageComponent Form(PageDocument page, string? component)
    {
        var form = PageRules.All(page).Select(c => c.Component).FirstOrDefault(c => c.Id == component && c.Type == ComponentCatalog.Form)
            ?? throw new GearsException(GearsError.NotFound, $"{page.Name} has no such form.");
        if (!On(form))
            throw new GearsException(GearsError.Forbidden, $"{form.Name} can be submitted by Editors and up only.");
        return form;
    }

    /// <summary>Whether people who only view may submit the form (Create mode, and turned on).</summary>
    public static bool On(PageComponent form)
        => form.Props.GetValueOrDefault(ViewersCanSubmit) is JsonValue on && on.TryGetValue<bool>(out var yes) && yes
            && (PageRules.Text(form.Props, "mode") is not { Length: > 0 } mode || mode == "create");

    /// <summary>The form's data item's name (its <c>data.item</c>).</summary>
    public static string? Item(PageComponent form)
        => (form.Props.GetValueOrDefault("data") as JsonObject)?["item"] is JsonValue item && item.TryGetValue<string>(out var name) ? name : null;

    /// <summary>The fields the form's inputs set, by name.</summary>
    public static IReadOnlySet<string> Fields(PageComponent form)
        => InputsOf(form).Select(i => PageRules.Text(i.Props, "field")).OfType<string>().Where(f => f.Length > 0).ToHashSet(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// The form's file inputs, as their uploads are tagged (the field, else the input's name) with
    /// the storage each uploads into (<see langword="null"/> for App files).
    /// </summary>
    public static IReadOnlyList<(string Tag, string? Storage)> FileInputs(PageComponent form)
        => [.. InputsOf(form).Where(i => i.Type == FileInput)
            .Select(i => (PageRules.Text(i.Props, "field") is { Length: > 0 } field ? field : i.Name, PageRules.Text(i.Props, "storage") is { Length: > 0 } s ? s : null))];

    /// <summary>The inputs inside a form, at any depth (as the runtime has it, a form inside it adds its inputs to it).</summary>
    private static IEnumerable<PageComponent> InputsOf(PageComponent form)
    {
        static IEnumerable<PageComponent> Walk(IEnumerable<PageComponent> components)
        {
            foreach (var c in components)
            {
                if (Inputs.Contains(c.Type))
                    yield return c;
                foreach (var child in Walk(c.Slots.Values.SelectMany(s => s)))
                    yield return child;
            }
        }
        return Walk(form.Slots.Values.SelectMany(s => s));
    }
}
