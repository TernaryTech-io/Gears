using System.Text.Json.Nodes;
using Ternary.Gears.Pages;

namespace Ternary.Gears.Core.Tests;

/// <summary>Authentication plan AU11 step 3: which forms people who only view may submit, and what they set.</summary>
public class SubmitRulesTests
{
    private static PageComponent Input(string type, string name, string? field, string? storage = null) => new()
    {
        Id = name, Type = type, Name = name,
        Props = new() { ["field"] = field is null ? null : JsonValue.Create(field), ["storage"] = storage is null ? null : JsonValue.Create(storage) }
    };

    private static PageComponent Form(bool? viewers, string? mode = null) => new()
    {
        Id = "f", Type = ComponentCatalog.Form, Name = "contact",
        Props = new()
        {
            ["data"] = new JsonObject { ["item"] = "ticket" },
            ["mode"] = mode is null ? null : JsonValue.Create(mode),
            [SubmitRules.ViewersCanSubmit] = viewers is null ? null : JsonValue.Create(viewers.Value)
        },
        Slots = new()
        {
            ["body"] =
            [
                Input("textInput", "subject", "Subject"),
                new PageComponent
                {
                    Id = "c", Type = "container", Name = "box",
                    Slots = new() { ["body"] = [Input("fileInput", "scan", "Scan", "Cold"), Input("fileInput", "photo", null), Input("text", "note", "Internal")] }
                }
            ]
        }
    };

    [Fact]
    public void OnlyACreateFormTurnedOn_AndOnlyItsInputsFields()
    {
        Assert.True(SubmitRules.On(Form(true)));
        Assert.True(SubmitRules.On(Form(true, "create")));
        Assert.False(SubmitRules.On(Form(true, "edit")));
        Assert.False(SubmitRules.On(Form(false)));
        Assert.False(SubmitRules.On(Form(null)));

        var form = Form(true);
        Assert.Equal(["Scan", "Subject"], SubmitRules.Fields(form).Order());
        Assert.Equal([("Scan", "Cold"), ("photo", null)], SubmitRules.FileInputs(form));
        Assert.Equal("ticket", SubmitRules.Item(form));

        var page = new PageDocument { Name = "Contact", Components = [form] };
        Assert.Same(form, SubmitRules.Form(page, "f"));
        Assert.Equal(GearsError.NotFound, Assert.Throws<GearsException>(() => SubmitRules.Form(page, "g")).Error);
        Assert.Equal(GearsError.Forbidden, Assert.Throws<GearsException>(() => SubmitRules.Form(new PageDocument { Name = "Contact", Components = [Form(false)] }, "f")).Error);
    }
}
