using System.Text.Json;
using System.Text.Json.Nodes;

namespace Ternary.Gears.Pipelines;

/// <summary>
/// A work item's data in transit: its values as JSON, the shape they have (a model's name), and
/// a result for each target field. It's passed from node to node, and stored after each one as
/// what the node changed.
/// </summary>
/// <remarks>
/// Stored as <c>{ "shape": …, "values": { … }, "fields": { "DocDate": { "status": "ok", … } } }</c>.
/// A value set to <see langword="null"/> is the same as one that's missing: merge patches
/// (RFC 7386) use null to remove.
/// </remarks>
public sealed class WorkState
{
    private const string ShapeKey = "shape", ValuesKey = "values", FieldsKey = "fields";
    private readonly JsonObject _root;

    public WorkState() : this(new JsonObject()) { }

    private WorkState(JsonObject root)
    {
        _root = root;
        if (_root[ValuesKey] is not JsonObject) _root[ValuesKey] = new JsonObject();
    }

    /// <summary>A state holding these values, with no shape yet.</summary>
    /// <remarks>Without it, <c>Of(values)</c> would be <see cref="Of{TRecord}(TRecord)"/>, shaped like JsonObject.</remarks>
    public static WorkState Of(JsonObject values) => Of(values, null);

    /// <summary>A state holding these values.</summary>
    public static WorkState Of(JsonObject values, string? shape)
        => new(new JsonObject { [ShapeKey] = shape, [ValuesKey] = values.DeepClone() });

    /// <summary>A state holding a record's values, shaped like its class.</summary>
    public static WorkState Of<TRecord>(TRecord record) where TRecord : class
    {
        var state = new WorkState { Shape = typeof(TRecord).Name };
        state.Write(record);
        return state;
    }

    /// <summary>The state stored as JSON (<see cref="ToJson"/>).</summary>
    public static WorkState Parse(string json)
        => new(JsonNode.Parse(json) as JsonObject ?? throw new JsonException("A state is a JSON object."));

    internal static WorkState FromNode(JsonObject root) => new(root);

    /// <summary>The model its values are shaped like, such as CommercialLoan.</summary>
    public string? Shape
    {
        get => _root[ShapeKey]?.GetValue<string>();
        set => _root[ShapeKey] = value;
    }

    /// <summary>The values, by field.</summary>
    public JsonObject Values => (JsonObject)_root[ValuesKey]!;

    /// <summary>A value, read as a type; the default when it's missing.</summary>
    public T? Get<T>(string field) => Values[field] is { } node ? node.Deserialize<T>(PipelineJson.Options) : default;

    /// <summary>Sets a value; <see langword="null"/> removes it.</summary>
    public void Set<T>(string field, T? value)
    {
        if (value is null) Values.Remove(field);
        else Values[field] = JsonSerializer.SerializeToNode(value, PipelineJson.Options);
    }

    /// <summary>The values read into a record.</summary>
    public TRecord Read<TRecord>() where TRecord : class
        => Values.Deserialize<TRecord>(PipelineJson.Options)
            ?? throw new JsonException($"The state can't be read as {typeof(TRecord).Name}.");

    /// <summary>Replaces the values with a record's.</summary>
    public void Write<TRecord>(TRecord record) where TRecord : class
        => _root[ValuesKey] = JsonSerializer.SerializeToNode(record, PipelineJson.Options) as JsonObject ?? new JsonObject();

    /// <summary>The result for each target field, by field.</summary>
    public IReadOnlyDictionary<string, FieldResult> Fields
        => _root[FieldsKey] is JsonObject fields
            ? fields.Where(f => f.Value is not null)
                .ToDictionary(f => f.Key, f => f.Value.Deserialize<FieldResult>(PipelineJson.Options)!, StringComparer.OrdinalIgnoreCase)
            : new Dictionary<string, FieldResult>();

    /// <summary>Records a target field's result; <see langword="null"/> removes it.</summary>
    public void SetField(string field, FieldResult? result)
    {
        if (_root[FieldsKey] is not JsonObject fields)
            _root[FieldsKey] = fields = new JsonObject();
        if (result is null) fields.Remove(field);
        else fields[field] = JsonSerializer.SerializeToNode(result, PipelineJson.Options);
    }

    /// <summary>True when a field needs a person to look at it.</summary>
    public bool NeedsReview => Fields.Values.Any(f => f.Status == FieldStatus.NeedsReview);

    public WorkState Clone() => new((JsonObject)_root.DeepClone());

    public string ToJson() => _root.ToJsonString();

    internal JsonObject Node => _root;
}

/// <summary>What happened to a target field.</summary>
public enum FieldStatus
{
    /// <summary>It has its value.</summary>
    Ok,
    /// <summary>It doesn't apply to this record (a keyword not on its document type).</summary>
    Ignored,
    /// <summary>A person must look at it: a value that wouldn't convert, a required one missing.</summary>
    NeedsReview
}

/// <summary>A target field's result: its status, where its value came from, and why.</summary>
public sealed record FieldResult(FieldStatus Status, string? Source = null, string? Message = null)
{
    public static FieldResult Ok(string? source = null) => new(FieldStatus.Ok, source);
    public static FieldResult Ignored(string message, string? source = null) => new(FieldStatus.Ignored, source, message);
    public static FieldResult NeedsReview(string message, string? source = null) => new(FieldStatus.NeedsReview, source, message);
}

/// <summary>
/// JSON Merge Patch (RFC 7386): what changed between two states, and applying it. Objects merge
/// field by field, null removes a field, and anything else (an array included) is replaced whole.
/// </summary>
public static class MergePatch
{
    /// <summary>The patch that turns <paramref name="from"/> into <paramref name="to"/>; an empty object when they're equal.</summary>
    public static JsonNode? Diff(JsonNode? from, JsonNode? to)
    {
        if (from is not JsonObject a || to is not JsonObject b)
            return to?.DeepClone();
        var patch = new JsonObject();
        foreach (var (key, _) in a)
            if (!b.ContainsKey(key) || b[key] is null)
                if (a[key] is not null) patch[key] = null;
        foreach (var (key, value) in b)
        {
            if (value is null) continue;
            var before = a[key];
            if (before is not null && JsonNode.DeepEquals(before, value)) continue;
            if (before is JsonObject && value is JsonObject)
            {
                var inner = Diff(before, value);
                if (inner is JsonObject { Count: 0 }) continue;
                patch[key] = inner;
            }
            else patch[key] = value.DeepClone();
        }
        return patch;
    }

    /// <summary>A copy of <paramref name="target"/> with the patch applied.</summary>
    public static JsonNode? Apply(JsonNode? target, JsonNode? patch)
    {
        if (patch is not JsonObject changes)
            return patch?.DeepClone();
        var result = target is JsonObject t ? (JsonObject)t.DeepClone() : new JsonObject();
        foreach (var (key, value) in changes)
        {
            if (value is null) result.Remove(key);
            else result[key] = Apply(result[key], value);
        }
        return result;
    }

    /// <summary>True when a patch changes nothing.</summary>
    public static bool IsEmpty(JsonNode? patch) => patch is JsonObject { Count: 0 };
}
