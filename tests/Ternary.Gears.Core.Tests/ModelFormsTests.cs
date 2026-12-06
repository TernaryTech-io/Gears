using System.Text.Json.Nodes;
using Ternary.Gears.Modeling;
using Ternary.Gears.Pages;
using Ternary.Gears.Views;

namespace Ternary.Gears.Core.Tests;

/// <summary>The forms Gears makes for each model, and how they follow it (<see cref="ModelForms"/>).</summary>
public sealed class ModelFormsTests : IDisposable
{
    private readonly string root = Path.Combine(Path.GetTempPath(), "gears-forms-" + Guid.NewGuid().ToString("N"));

    public ModelFormsTests() => Directory.CreateDirectory(root);

    public void Dispose() => Directory.Delete(root, recursive: true);

    private static RecordModel Ticket(params PropertyModel[] more) => new()
    {
        Name = "Ticket",
        Properties =
        [
            new() { Name = "Id", Type = PropertyType.String },
            new() { Name = "Subject", Type = PropertyType.String, Required = true, MaxLength = 200, Label = "Title" },
            new() { Name = "Body", Type = PropertyType.String, TextFormat = TextFormat.Markdown },
            new() { Name = "Hours", Type = PropertyType.Decimal },
            new() { Name = "Open", Type = PropertyType.Bool },
            new() { Name = "Due", Type = PropertyType.Date },
            new() { Name = "Tags", Type = PropertyType.String, Array = true },
            .. more
        ],
        Relations = [new() { Name = "Customer", Kind = RelationKind.HasOne, Target = "Customer" }]
    };

    private ModuleDocument Read(string name) => ModuleRules.Parse(File.ReadAllText(Path.Combine(root, ModuleRules.PathOf(name))), name);
    private bool Exists(string name) => File.Exists(Path.Combine(root, ModuleRules.PathOf(name)));

    [Fact]
    public void A_model_gets_a_form_and_details_with_an_input_per_field()
    {
        var form = ModelForms.Make(Ticket(), ModelForms.Form);
        Assert.Equal("Ticket form", form.Name);
        Assert.Empty(ModuleRules.Validate(form));
        // No variables: the record is a data input the page gives it.
        Assert.Empty(form.Inputs);
        var body = form.Components.Single().Slots["body"];
        // Every field but Id (and lists), in order, each with the input that fits it; the relation as a select of its key.
        Assert.Equal(["subjectInput:textInput:Subject:Title", "bodyInput:textArea:Body:Body", "hoursInput:numberInput:Hours:Hours", "openInput:checkbox:Open:Open",
            "dueInput:dateInput:Due:Due", "customerInput:select:CustomerId:Customer"],
            body.Select(c => $"{c.Name}:{c.Type}:{c.Props["field"]}:{c.Props["label"]}"));
        Assert.Equal("number", body[2].Props["format"]!.GetValue<string>());
        Assert.Equal(2, body[2].Props["decimals"]!.GetValue<int>());
        Assert.Equal("edit", form.Components[0].Props["mode"]!.GetValue<string>());
        // The form edits its data input record: a Record of Ticket, the page's item it's given.
        var record = Assert.Single(form.DataInputs);
        Assert.Equal((DataItemKinds.Record, "Ticket", null), (record.Kind, record.Model, record.RecordId));
        Assert.Equal("record", form.Components[0].Props["data"]!["item"]!.GetValue<string>());
        var details = ModelForms.Make(Ticket(), ModelForms.Details);
        Assert.Equal("Ticket details", details.Name);
        Assert.Equal("view", details.Components[0].Props["mode"]!.GetValue<string>());
        Assert.Empty(ModuleRules.Validate(details));
        Assert.True(ModelForms.Enabled(new AppApplication()));
        Assert.False(ModelForms.Enabled(new AppApplication { HasApplication = false }));
        Assert.True(ModelForms.Enabled(new AppApplication { HasApplication = false, MakeForms = true }));
    }

    [Fact]
    public void Untouched_forms_follow_the_model_and_edited_ones_are_kept()
    {
        // New models get theirs; others don't.
        var made = ModelForms.Sync(root, [Ticket(), new RecordModel { Name = "Customer" }], ["Ticket"]);
        Assert.Equal(["made Ticket form", "made Ticket details"], made);
        Assert.False(Exists("Customer form"));

        // A field added: the untouched forms gain it. One that's edited is left as it is.
        var edited = Read("Ticket details");
        edited.Generated!.Edited = true;
        File.WriteAllText(Path.Combine(root, ModuleRules.PathOf("Ticket details")), ModuleRules.Serialize(edited));
        made = ModelForms.Sync(root, [Ticket(new PropertyModel { Name = "Priority", Type = PropertyType.Int })], []);
        Assert.Equal(["updated Ticket form"], made);
        Assert.Contains(Read("Ticket form").Components[0].Slots["body"], c => c.Name == "priorityInput");
        Assert.DoesNotContain(Read("Ticket details").Components[0].Slots["body"], c => c.Name == "priorityInput");
        // Nothing changed: nothing written.
        Assert.Empty(ModelForms.Sync(root, [Ticket(new PropertyModel { Name = "Priority", Type = PropertyType.Int })], []));

        // The model renamed: the untouched form is renamed, on the pages too; the edited one follows the new name.
        Directory.CreateDirectory(Path.Combine(root, PageRules.Folder));
        var page = new PageDocument
        {
            Name = "Desk",
            Components = [new() { Id = "m", Type = ComponentCatalog.Module, Name = "ticketForm1", Layout = new() { X = 0, Y = 0, W = 6, H = 40 },
                Props = { ["module"] = "Ticket form", ["inputs"] = new JsonObject() } }]
        };
        File.WriteAllText(Path.Combine(root, PageRules.PathOf("Desk")), PageRules.Serialize(page));
        var renamed = Ticket();
        renamed.Name = "Issue";
        renamed.OriginalName = "Ticket";
        made = ModelForms.Sync(root, [renamed], []);
        Assert.Contains("renamed Ticket form to Issue form", made);
        Assert.False(Exists("Ticket form"));
        Assert.Equal("Issue", Read("Issue form").Generated!.Model);
        Assert.Equal("Issue", Read("Ticket details").Generated!.Model);
        Assert.Equal("Issue form", PageService.ReadAll(root).Single().Components[0].Props["module"]!.GetValue<string>());

        // The model deleted: a form a page places is kept and marked, as is an edited one.
        made = ModelForms.Sync(root, [], []);
        Assert.True(Read("Issue form").Generated!.Gone);
        Assert.True(Read("Ticket details").Generated!.Gone);
        File.Delete(Path.Combine(root, PageRules.PathOf("Desk")));
        // Untouched and placed nowhere: removed.
        ModelForms.Sync(root, [new RecordModel { Name = "Order", Properties = [new() { Name = "Total", Type = PropertyType.Decimal }] }], ["Order"]);
        Assert.True(Exists("Order form"));
        ModelForms.Sync(root, [], []);
        Assert.False(Exists("Order form"));
    }

    [Fact]
    public void A_file_property_gets_a_file_input_with_its_settings()
    {
        var form = ModelForms.Make(Ticket(new PropertyModel { Name = "Scan", Type = PropertyType.String, Nullable = true, File = true, Form = new() { Accept = "images", MaxSize = 5 } }),
            ModelForms.Form);
        var scan = form.Components.Single().Slots["body"].Single(c => c.Props["field"]!.GetValue<string>() == "Scan");
        Assert.Equal("fileInput", scan.Type);
        Assert.Equal("images", scan.Props["accept"]!.GetValue<string>());
        Assert.Equal(5, scan.Props["maxSize"]!.GetValue<int>());
        Assert.False(scan.Props.ContainsKey("multiple"));
        Assert.False(scan.Props.ContainsKey("storage"));
        Assert.Empty(ModuleRules.Validate(form));

        // A storage, and a size past App files' 100 MB.
        var stored = ModelForms.Make(Ticket(new PropertyModel { Name = "Scan", Type = PropertyType.String, Nullable = true, File = true, Form = new() { MaxSize = 2048, Storage = "Archive" } }),
            ModelForms.Form);
        var archived = stored.Components.Single().Slots["body"].Single(c => c.Props["field"]!.GetValue<string>() == "Scan");
        Assert.Equal("Archive", archived.Props["storage"]!.GetValue<string>());
        Assert.Equal(2048, archived.Props["maxSize"]!.GetValue<int>());
        Assert.Empty(ModuleRules.Validate(stored));
    }

    [Fact]
    public void A_files_property_gets_a_file_input_for_several()
    {
        var form = ModelForms.Make(Ticket(
            new PropertyModel { Name = "Photos", Type = PropertyType.String, Array = true, File = true, Form = new() { Accept = "images" } },
            new PropertyModel { Name = "Labels", Type = PropertyType.String, Array = true }), ModelForms.Form);
        var inputs = form.Components.Single().Slots["body"];
        var photos = inputs.Single(c => c.Props["field"]!.GetValue<string>() == "Photos");
        Assert.Equal("fileInput", photos.Type);
        Assert.True(photos.Props["multiple"]!.GetValue<bool>());
        Assert.Equal("images", photos.Props["accept"]!.GetValue<string>());
        // A plain list still isn't on forms.
        Assert.DoesNotContain(inputs, c => c.Props["field"]!.GetValue<string>() == "Labels");
        Assert.Empty(ModuleRules.Validate(form));
    }

    [Fact]
    public void Form_settings_are_kept_beside_the_spec_by_model_and_property()
    {
        var ticket = Ticket(new PropertyModel { Name = "Scan", Type = PropertyType.String, File = true, Form = new() { Accept = ".pdf", MaxSize = 10 } });
        var document = new ModelDocument { Models = [ticket] };
        var entries = ModelFormSettings.Options(document);
        Assert.Equal(["Ticket.Scan"], entries.Select(e => $"{e.Model}.{e.Property}"));
        ModelFormSettings.Write(root, entries);
        var read = ModelFormSettings.Read(root);
        Assert.True(ModelFormSettings.Same(entries, read));

        // Read back onto the models; a renamed property's settings move with it when the document is saved.
        var fresh = Ticket(new PropertyModel { Name = "Scan", Type = PropertyType.String, File = true });
        ModelFormSettings.Apply([fresh], read);
        Assert.Equal((".pdf", 10), (fresh.Properties.Single(p => p.Name == "Scan").Form!.Accept, fresh.Properties.Single(p => p.Name == "Scan").Form!.MaxSize));
        var renamed = fresh.Properties.Single(p => p.Name == "Scan");
        (fresh.OriginalName, renamed.OriginalName, renamed.Name) = ("Ticket", "Scan", "Document");
        Assert.Equal(["Ticket.Document"], ModelFormSettings.Options(new ModelDocument { Models = [fresh] }).Select(e => $"{e.Model}.{e.Property}"));
        Assert.Empty(ModelFormSettings.CompareOptions(read, new ModelDocument { Models = [fresh] }));
        renamed.Form = new() { Accept = ".pdf", MaxSize = 20 };
        Assert.Single(ModelFormSettings.CompareOptions(read, new ModelDocument { Models = [fresh] }));

        // None: the file goes.
        ModelFormSettings.Write(root, []);
        Assert.False(File.Exists(Path.Combine(root, ModelFormSettings.Path)));
        Assert.Empty(ModelFormSettings.Read(root));
    }

    [Fact]
    public void Generated_forms_follow_the_form_tab()
    {
        var form = ModelForms.Make(Ticket(
            new PropertyModel { Name = "Notes", Type = PropertyType.String, Nullable = true, MaxLength = 500, Form = new() { Input = "textArea", Placeholder = "Anything else", Help = "Shown to the team." } },
            new PropertyModel { Name = "Phone", Type = PropertyType.String, Nullable = true, MaxLength = 20, Form = new() { Mask = "(000) 000-0000" } },
            new PropertyModel { Name = "Cost", Type = PropertyType.Decimal, Nullable = true, Minimum = "0", Maximum = "500", Form = new() { Input = "currency", Decimals = 0 } },
            new PropertyModel { Name = "Seats", Type = PropertyType.Int, Nullable = true },
            new PropertyModel { Name = "Starts", Type = PropertyType.Date, Nullable = true, Minimum = "2026-01-01" },
            new PropertyModel { Name = "Secret", Type = PropertyType.String, Nullable = true, Form = new() { Hidden = true } }), ModelForms.Form);
        var body = form.Components.Single().Slots["body"].ToDictionary(c => c.Props["field"]!.GetValue<string>());
        Assert.False(body.ContainsKey("Secret"));
        Assert.Equal("textArea", body["Notes"].Type);
        Assert.Equal(("Anything else", "Shown to the team."), (body["Notes"].Props["placeholder"]!.GetValue<string>(), body["Notes"].Props["helpText"]!.GetValue<string>()));
        Assert.Equal("(000) 000-0000", body["Phone"].Props["mask"]!.GetValue<string>());
        Assert.Equal(("currency", 0, 0d, 500d), (body["Cost"].Props["format"]!.GetValue<string>(), body["Cost"].Props["decimals"]!.GetValue<int>(),
            body["Cost"].Props["min"]!.GetValue<double>(), body["Cost"].Props["max"]!.GetValue<double>()));
        // A whole number keeps the stepper; a decimal without settings is a number with its scale's decimals.
        Assert.False(body["Seats"].Props.ContainsKey("format"));
        Assert.Equal("number", body["Hours"].Props["format"]!.GetValue<string>());
        Assert.Equal("2026-01-01", body["Starts"].Props["min"]!.GetValue<string>());
        Assert.Empty(ModuleRules.Validate(form));
    }
    [Fact]
    public void A_form_picks_the_record_a_single_sided_has_many_lists_it_in()
    {
        RecordModel order = new() { Name = "Order", Relations = [new() { Name = "Lines", Kind = RelationKind.HasMany, Target = "OrderLine" }] };
        RecordModel line = new() { Name = "OrderLine", Properties = [new() { Name = "Item", Type = PropertyType.String, Nullable = true }] };

        var body = ModelForms.Make(line, ModelForms.Form, [order, line]).Components.Single().Slots["body"];

        Assert.Equal(["itemInput:textInput:Item", "orderInput:select:OrderId:Order"], body.Select(c => $"{c.Name}:{c.Type}:{c.Props["field"]}" + (c.Type == "select" ? $":{c.Props["label"]}" : "")));
        // Without the project's models, only its own fields.
        Assert.Single(ModelForms.Make(line, ModelForms.Form).Components.Single().Slots["body"]);
    }
}
