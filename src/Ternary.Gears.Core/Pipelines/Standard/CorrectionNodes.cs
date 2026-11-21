using System.ComponentModel.DataAnnotations;
using System.Text.Json;
using System.Text.Json.Nodes;
using Ternary.Gears.Expressions;
using Ternary.Gears.Pipelines.Data;

namespace Ternary.Gears.Pipelines.Standard;

/// <summary>What happens to an item a rule or validation doesn't pass.</summary>
public enum Otherwise
{
    /// <summary>It's held for someone to correct (Reviews, A5).</summary>
    Review,
    /// <summary>It fails: it leaves by Failure.</summary>
    Fail,
    /// <summary>It leaves by the node's Broken output, for a node of its own.</summary>
    Broken,
    /// <summary>It's skipped: it goes no further.</summary>
    Skip
}

/// <summary>The Rule node's settings.</summary>
public sealed class RuleSettings
{
    [Required, Picks(SettingPicks.Expression)]
    [Display(Name = "Holds when", Description = "An expression on the item's values: {{ Amount > 0 && AccountNumber }}.")]
    public string? Condition { get; set; }

    [Display(Name = "Field", Description = "The field the rule is about: it gets the result. None for the whole item.")]
    public string? Field { get; set; }

    [Display(Name = "Message", Description = "Why it doesn't hold, for whoever corrects it. It can hold expressions: {{ Amount }} isn't positive.")]
    public string? Message { get; set; }

    [Display(Name = "Otherwise", Description = "What happens to an item the rule doesn't hold for.")]
    public Otherwise Otherwise { get; set; } = Otherwise.Review;
}

/// <summary>
/// Correction &amp; Validation: an expression that must hold for each item. When it does, the item
/// goes on (and the field, when one is named, is OK); when it doesn't, the item is held for review,
/// fails, leaves by Broken, or is skipped, with the message. The expression reads the item's values
/// by name, <c>fields</c> (each field's result: ok, ignored, needsReview) and <c>shape</c>.
/// </summary>
[NodeType("Rule", Key = "Rule", Category = "Correction & Validation", Kind = NodeKind.Flow,
    Description = "An expression each item must pass; those that don't are held for review, failed, or sent their own way.")]
[Outputs("Broken")]
public sealed class RuleNode : Node<RuleSettings>
{
    public override Task<NodeResult> RunAsync(NodeContext context)
    {
        if (string.IsNullOrWhiteSpace(Settings.Condition))
            return Task.FromResult(Failure("The rule has no condition."));
        var names = Correction.NamesOf(context.State);
        bool holds;
        string? message;
        try
        {
            holds = Expressions.Expressions.Test(Settings.Condition, names);
            message = holds ? null : string.IsNullOrWhiteSpace(Settings.Message)
                ? $"It doesn't hold that {Settings.Condition.Replace("{{", "").Replace("}}", "").Trim()}."
                : Expressions.Expressions.Display(Expressions.Expressions.Evaluate(Settings.Message, names));
        }
        catch (ExpressionException e)
        {
            return Task.FromResult(Failure($"The rule doesn't read: {e.Message}"));
        }
        if (Settings.Field is { Length: > 0 } field)
            context.State.SetField(field, holds ? FieldResult.Ok(field) : FieldResult.NeedsReview(message!, field));
        return Task.FromResult(holds ? Success() : Correction.Otherwise(Settings.Otherwise, message!));
    }
}

/// <summary>The Validate node's settings.</summary>
public sealed class ValidateSettings
{
    [Picks(SettingPicks.ModelOrShape)]
    [Display(Name = "Against", Description = "The shape or model whose rules the items must meet: the one they're shaped like (after Map) when none is picked.")]
    public string? Target { get; set; }

    [Display(Name = "Otherwise", Description = "What happens to an item with a field that doesn't meet them, or that needs review already.")]
    public Otherwise Otherwise { get; set; } = Otherwise.Review;
}

/// <summary>
/// Correction &amp; Validation: checks each item against its target's rules, as the target's class
/// declares them (required values, lengths, patterns, ranges, email and other checks from the
/// Model Builder's Form tab), and the values' types. Each field that fails gets a result needing
/// review; an item with any field needing review (from here or before, such as Map's) is held for
/// review, failed, sent out of Broken, or skipped. The rest go on.
/// </summary>
[NodeType("Validate", Key = "Validate", Category = "Correction & Validation", Kind = NodeKind.HumanReview,
    Description = "Checks each item against its target's rules; those that don't meet them are held for review.")]
[Outputs("Broken")]
public sealed class ValidateNode(GearsModels models) : Node<ValidateSettings>
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public override Task<NodeResult> RunAsync(NodeContext context)
    {
        var name = Settings.Target is { Length: > 0 } picked ? picked : context.State.Shape;
        if (name is null || models.Find(name) is not { } target)
            return Task.FromResult(Failure(name is null
                ? "Pick what to validate against: the items aren't shaped like a model yet (Map shapes them)."
                : $"There's no shape or model {name} in this build."));

        // The values into the target's class, a property at a time: one that won't fit is a field to correct.
        var instance = Activator.CreateInstance(target.Type)!;
        foreach (var property in target.Properties.Where(p => p.Name != "Id"))
        {
            var value = context.State.Values.FirstOrDefault(v => string.Equals(v.Key, property.Name, StringComparison.OrdinalIgnoreCase)).Value;
            if (value is null)
                continue;
            try
            {
                property.Info.SetValue(instance, value.Deserialize(property.Type, Json));
            }
            catch (Exception e) when (e is JsonException or InvalidOperationException or FormatException or ArgumentException)
            {
                context.State.SetField(property.Name, FieldResult.NeedsReview($"'{Correction.Text(value)}' isn't {Correction.Describe(property.Type)}.", property.Name));
            }
        }
        List<ValidationResult> results = [];
        Validator.TryValidateObject(instance, new ValidationContext(instance), results, validateAllProperties: true);
        foreach (var result in results)
            foreach (var member in result.MemberNames.DefaultIfEmpty(target.Name))
                if (context.State.Fields.GetValueOrDefault(member)?.Status != FieldStatus.NeedsReview)
                    context.State.SetField(member, FieldResult.NeedsReview(result.ErrorMessage ?? "It doesn't meet its rules.", member));

        var review = context.State.Fields.Where(f => f.Value.Status == FieldStatus.NeedsReview).Select(f => f.Key).ToList();
        return Task.FromResult(review.Count == 0 ? Success()
            : Correction.Otherwise(Settings.Otherwise, review.Count == 1
                ? $"{review[0]} needs review: {context.State.Fields[review[0]].Message}"
                : $"{review.Count} fields need review: {string.Join(", ", review)}."));
    }
}

/// <summary>What the Correction &amp; Validation nodes share.</summary>
internal static class Correction
{
    public static NodeResult Otherwise(Otherwise otherwise, string message) => otherwise switch
    {
        Standard.Otherwise.Fail => NodeResult.Failure(message),
        Standard.Otherwise.Broken => NodeResult.ToOutput("Broken", message),
        Standard.Otherwise.Skip => NodeResult.Skip(message),
        _ => NodeResult.Review(message)
    };

    /// <summary>The names an expression on an item reads: its values, its fields' results (<c>fields</c>) and its <c>shape</c>.</summary>
    public static Func<string, object?> NamesOf(WorkState state)
        => Expressions.Expressions.NamesOf(state.Values, new Dictionary<string, object?>
        {
            ["fields"] = state.Fields.ToDictionary(f => f.Key, f => (object?)JsonNamingPolicy.CamelCase.ConvertName(f.Value.Status.ToString())),
            ["shape"] = state.Shape
        });

    public static string? Text(JsonNode? node) => node is JsonValue v && v.TryGetValue<string>(out var s) ? s : node?.ToJsonString();

    public static string Describe(Type type)
    {
        var t = Nullable.GetUnderlyingType(type) ?? type;
        return t == typeof(int) || t == typeof(long) ? "a whole number"
            : t == typeof(decimal) || t == typeof(double) ? "a number"
            : t == typeof(bool) ? "yes or no"
            : t == typeof(DateTime) ? "a date and time"
            : t == typeof(DateOnly) ? "a date"
            : t == typeof(TimeOnly) ? "a time"
            : t == typeof(Guid) ? "a GUID"
            : $"a {t.Name}";
    }
}

/// <summary>The Gate node's settings.</summary>
public sealed class GateSettings
{
    [Picks(SettingPicks.Expression)]
    [Display(Name = "Holds when", Description = "An expression on the item's values: only the items it's true for wait, such as {{ Amount > 10000 }}. Empty: every item waits.")]
    public string? Condition { get; set; }

    [Picks(SettingPicks.Template)]
    [Display(Name = "Reason", Description = "Why it waits, for whoever approves it. It can hold expressions: {{ Amount }} needs a second look.")]
    public string? Message { get; set; }
}

/// <summary>
/// Correction &amp; Validation: holds items for a person to approve (decision 35): every item, or
/// those its condition is true for; the rest go on. In Reviews, an approved item leaves by
/// Success (with any values corrected) and a rejected one by Failure.
/// </summary>
[NodeType("Gate", Key = "Gate", Category = "Correction & Validation", Kind = NodeKind.HumanReview,
    Description = "Holds items for a person to approve: every one, or those a condition picks. Approved ones go on; rejected ones fail.")]
public sealed class GateNode : Node<GateSettings>
{
    public override Task<NodeResult> RunAsync(NodeContext context)
    {
        var names = Correction.NamesOf(context.State);
        try
        {
            if (!string.IsNullOrWhiteSpace(Settings.Condition) && !Expressions.Expressions.Test(Settings.Condition, names))
                return Task.FromResult(Success());
            var reason = string.IsNullOrWhiteSpace(Settings.Message) ? "It waits for approval." : Expressions.Expressions.Render(Settings.Message, names);
            return Task.FromResult(Review(reason));
        }
        catch (ExpressionException e)
        {
            return Task.FromResult(Failure($"The gate doesn't read: {e.Message}"));
        }
    }
}
