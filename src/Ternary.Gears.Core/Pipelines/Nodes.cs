using System.ComponentModel.DataAnnotations;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Ternary.Gears.Pipelines;

/// <summary>
/// Marks a class as a node type: what a step of a pipeline can do. The class derives from
/// <see cref="Node{TSettings}"/> or <see cref="RecordNode{TRecord, TSettings}"/> (one item at a
/// time), or <see cref="SetNode{TSettings}"/> (several at once, see <see cref="Gather"/>).
/// </summary>
[AttributeUsage(AttributeTargets.Class, Inherited = false)]
public sealed class NodeTypeAttribute(string name) : Attribute
{
    /// <summary>What the palette shows.</summary>
    public string Name { get; } = name;

    /// <summary>What definitions refer to it by; the class name otherwise.</summary>
    public string? Key { get; set; }

    /// <summary>Its group in the palette, such as Organize or Documents.</summary>
    public string? Category { get; set; }

    /// <summary>Which of the canvas's "Add a next step" lists it's in: External Connections by default.</summary>
    public NodeKind Kind { get; set; } = NodeKind.App;

    public string? Description { get; set; }

    /// <summary>
    /// The state it gives has a different shape from the one it gets (a Map, a Combine), so it's
    /// stored whole rather than as what changed.
    /// </summary>
    public bool ChangesShape { get; set; }

    /// <summary>
    /// How many items it takes at once: one (<see cref="NodeGather.Item"/>, the default for
    /// <see cref="Node{TSettings}"/>), each claimed batch, or all of a run's once nothing before
    /// it is still running. A <see cref="SetNode{TSettings}"/> takes Batch unless it says Run.
    /// </summary>
    public NodeGather Gather { get; set; } = NodeGather.Item;

    /// <summary>
    /// It runs only in the Worker (the Code node, whose C# is built into it): not in workflows on
    /// the server, and not with Execute step.
    /// </summary>
    public bool WorkerOnly { get; set; }

    /// <summary>
    /// For a trigger: an example of the item it starts a run with, as a JSON object, which the
    /// node's window shows (its fields) and fills Starting values with, to test the steps after it.
    /// </summary>
    public string? Sends { get; set; }
}

/// <summary>The kinds of node the canvas's (+) offers, as "Add a next step".</summary>
public enum NodeKind
{
    /// <summary>AI: a model or an agent.</summary>
    Ai,
    /// <summary>External Connections: reads or writes another system (a database, an API, a connector).</summary>
    App,
    /// <summary>Map &amp; Transform: converts, maps or reshapes the data.</summary>
    Transform,
    /// <summary>Rules &amp; Routing: branches, merges, waits, loops and checks.</summary>
    Flow,
    /// <summary>Core: the project's own data and files, code, and the basics.</summary>
    Core,
    /// <summary>Validations: checks the data, and holds items for a person to approve or correct.</summary>
    HumanReview,
    /// <summary>Timers &amp; Triggers: what starts a run.</summary>
    Trigger
}

/// <summary>How many items a node type takes at once.</summary>
public enum NodeGather
{
    /// <summary>One at a time.</summary>
    Item,
    /// <summary>Each batch a worker claims, at once: a bulk import.</summary>
    Batch,
    /// <summary>
    /// All of a run's items at this node, once no item is queued or running at a node before it
    /// (a barrier): Combine, Deduplicate, Analyze. Items that arrive later, from a review, run
    /// as a set of their own.
    /// </summary>
    Run
}

/// <summary>What a node setting picks, so the inspector shows a picker rather than a text box.</summary>
public enum SettingPicks
{
    /// <summary>A model stored in the Project Database (or a Database Data Source).</summary>
    Model,
    /// <summary>A shape: a structure only, such as a pipeline's target.</summary>
    Shape,
    /// <summary>A model or a shape.</summary>
    ModelOrShape,
    /// <summary>A property of the model or shape another setting names (<see cref="PicksAttribute.Of"/>).</summary>
    Property,
    /// <summary>An External Data Source, by name.</summary>
    DataSource,
    /// <summary>A file in the environment's File Storage, by name.</summary>
    File,
    /// <summary>An expression, in the pages' <c>{{ }}</c> language, worked out per item.</summary>
    Expression,
    /// <summary>Some of the models of the data source another setting names (<see cref="PicksAttribute.Of"/>): a list of names.</summary>
    SourceModels,
    /// <summary>A filter (the Query Builder's) for each model another setting picks (<see cref="PicksAttribute.Of"/>), by model.</summary>
    Filters,
    /// <summary>Any model: the Project Database's, a data source's, or a shape.</summary>
    AnyModel,
    /// <summary>Converters per property of the model another setting names (<see cref="PicksAttribute.Of"/>): the Conversion node's grid.</summary>
    Conversions,
    /// <summary>What fills each property of the target another setting names (<see cref="PicksAttribute.Of"/>): the Map node's grid.</summary>
    Mappings,
    /// <summary>Values to set, each a name and an expression: the Set values node's list.</summary>
    Assignments,
    /// <summary>Named cases, each with a condition: the Branch node's list.</summary>
    Cases,
    /// <summary>JavaScript: the Script node's code.</summary>
    Script,
    /// <summary>Names with values (expressions): headers, query values.</summary>
    Pairs,
    /// <summary>A secret in the environment's Vault, by name.</summary>
    Secret,
    /// <summary>A list of names, such as a Script node's outputs.</summary>
    Names,
    /// <summary>Text with <c>{{ }}</c> expressions in it, or none: an address, a body.</summary>
    Template,
    /// <summary>A long message with <c>{{ }}</c> in it: an email's body, a notification.</summary>
    Message,
    /// <summary>One of the project's pipelines, by name.</summary>
    Pipeline,
    /// <summary>C#: the Code node's body, built into the Worker.</summary>
    Code,
    /// <summary>A credential in the environment's Vault, by name, of the shapes in <see cref="PicksAttribute.Kinds"/> (shape keys; any when unset).</summary>
    Credential,
    /// <summary>One of the values an integration's options source gives (<see cref="PicksAttribute.Source"/>): a bucket, a site, a folder.</summary>
    Option,
    /// <summary>One of the project's storages (<c>.gears/storage.json</c>), by name.</summary>
    Storage,
    /// <summary>A file type: a model marked as one, by name (Trigger-Models-Plan step 2).</summary>
    FileType
}

/// <summary>
/// Marks a node setting as picking something (a model, a property, a data source, a file, an
/// expression): the value stays text, and the inspector offers what there is to pick.
/// </summary>
[AttributeUsage(AttributeTargets.Property, Inherited = true)]
public sealed class PicksAttribute(SettingPicks picks) : Attribute
{
    /// <summary>What the setting picks.</summary>
    public SettingPicks Picks { get; } = picks;

    /// <summary>For <see cref="SettingPicks.Property"/> or <see cref="SettingPicks.SourceModels"/>: the setting (its C# name) naming the model, shape or data source.</summary>
    public string? Of { get; set; }

    /// <summary>For <see cref="SettingPicks.DataSource"/>: the kinds it takes, comma separated (<c>Csv,Xlsx</c>); any when unset. For <see cref="SettingPicks.Credential"/>: the credential shapes' keys.</summary>
    public string? Kinds { get; set; }

    /// <summary>For <see cref="SettingPicks.Option"/>: the key of the options source (<see cref="Integrations.IIntegrationOptions.Key"/>).</summary>
    public string? Source { get; set; }
}

/// <summary>
/// Shows a node setting only while another setting has one of some values (an HTTP request's
/// User only for Basic authentication); it's hidden, and kept, otherwise.
/// </summary>
[AttributeUsage(AttributeTargets.Property, Inherited = true)]
public sealed class ShownWhenAttribute(string setting, params object[] values) : Attribute
{
    /// <summary>The other setting, by its C# name.</summary>
    public string Setting { get; } = setting;

    /// <summary>Its values that show this one: enum values or text; any value but "none" (or empty) when there are none.</summary>
    public IReadOnlyList<object> Values { get; } = values;
}

/// <summary>When a setting shows (<see cref="ShownWhenAttribute"/>): the other setting's JSON name, and its values (camelCase); any set value when empty.</summary>
public sealed record SettingCondition(string Setting, IReadOnlyList<string> Values);

/// <summary>
/// The node type's outputs include the values of one of its settings (a list of names, or one):
/// an Extract node gets an output per model it reads. Its declared outputs (Success, Failure and
/// <see cref="OutputsAttribute"/>) stay.
/// </summary>
[AttributeUsage(AttributeTargets.Class, Inherited = false)]
public sealed class OutputsFromAttribute(string setting) : Attribute
{
    /// <summary>The setting, by its C# name.</summary>
    public string Setting { get; } = setting;
}

/// <summary>Outputs a node type has besides Success and Failure, drawn as handles on its node.</summary>
[AttributeUsage(AttributeTargets.Class, Inherited = false)]
public sealed class OutputsAttribute(params string[] names) : Attribute
{
    public IReadOnlyList<string> Names { get; } = names;
}

/// <summary>The outputs every node type has.</summary>
public static class NodeOutputs
{
    public const string Success = "Success";
    public const string Failure = "Failure";
}

/// <summary>A node type's code for one item. Use <see cref="Node{TSettings}"/> rather than this.</summary>
public interface INode
{
    Task<NodeResult> RunAsync(NodeContext context);
}

/// <summary>A node type's code for several items at once. Use <see cref="SetNode{TSettings}"/> rather than this.</summary>
public interface ISetNode
{
    Task RunAsync(SetContext context);
}

/// <summary>How the engine gives a node instance its settings.</summary>
internal interface INodeWithSettings
{
    void Use(object settings);
}

/// <summary>Settings for a node type that has none.</summary>
public sealed class NoSettings;

/// <summary>
/// What every node type has: its settings, and the results it can give. Its instances come from
/// DI, so a node type's constructor can take services.
/// </summary>
public abstract class NodeBase<TSettings> : INodeWithSettings where TSettings : class, new()
{
    /// <summary>The node's settings on the canvas, read into the settings class.</summary>
    public TSettings Settings { get; internal set; } = new();

    void INodeWithSettings.Use(object settings) => Settings = (TSettings)settings;

    protected static NodeResult Success(string? message = null) => NodeResult.Success(message);
    protected static NodeResult Output(string output, string? message = null) => NodeResult.ToOutput(output, message);
    protected static NodeResult Failure(string message) => NodeResult.Failure(message);
    protected static NodeResult Skip(string? message = null) => NodeResult.Skip(message);
    protected static NodeResult Review(string message) => NodeResult.Review(message);
    protected static NodeResult Wait(TimeSpan? after = null, string? message = null) => NodeResult.Wait(after, message);
}

/// <summary>A node type working on one item's state as JSON at a time.</summary>
public abstract class Node<TSettings> : NodeBase<TSettings>, INode where TSettings : class, new()
{
    public abstract Task<NodeResult> RunAsync(NodeContext context);
}

/// <summary>
/// A node type working on several items at once (<see cref="NodeTypeAttribute.Gather"/>): it
/// sets each item's result, and can emit new items made from several (a combined set).
/// </summary>
public abstract class SetNode<TSettings> : NodeBase<TSettings>, ISetNode where TSettings : class, new()
{
    public abstract Task RunAsync(SetContext context);
}

/// <summary>
/// A node type working on an item's state as a typed record: the state's values are read into
/// <typeparamref name="TRecord"/>, and what the node leaves in it is written back.
/// </summary>
public abstract class RecordNode<TRecord, TSettings> : Node<TSettings>
    where TRecord : class
    where TSettings : class, new()
{
    public sealed override async Task<NodeResult> RunAsync(NodeContext context)
    {
        var record = context.State.Read<TRecord>();
        var result = await RunAsync(record, context);
        context.State.Write(record);
        return result;
    }

    public abstract Task<NodeResult> RunAsync(TRecord record, NodeContext context);
}

/// <summary>How a node finished with an item.</summary>
public enum NodeOutcome
{
    /// <summary>Done; the item leaves by <see cref="NodeResult.Output"/>.</summary>
    Success,
    /// <summary>It couldn't be done; the item leaves by Failure, or ends there.</summary>
    Failure,
    /// <summary>Nothing to do; the item ends.</summary>
    Skipped,
    /// <summary>A person must look at it; the item waits.</summary>
    Review,
    /// <summary>Not yet: the item goes back to the queue on the same try, for a while or until the node's queue is quiet.</summary>
    Waiting
}

public sealed record NodeResult(NodeOutcome Outcome, string Output, string? Message)
{
    public static NodeResult Success(string? message = null) => new(NodeOutcome.Success, NodeOutputs.Success, message);
    public static NodeResult ToOutput(string output, string? message = null) => new(NodeOutcome.Success, output, message);
    public static NodeResult Failure(string message) => new(NodeOutcome.Failure, NodeOutputs.Failure, message);
    public static NodeResult Skip(string? message = null) => new(NodeOutcome.Skipped, string.Empty, message);
    public static NodeResult Review(string message) => new(NodeOutcome.Review, string.Empty, message);

    /// <summary>Not yet. With no time, the item waits until its node has nothing else queued.</summary>
    public static NodeResult Wait(TimeSpan? after = null, string? message = null)
        => new(NodeOutcome.Waiting, string.Empty, message) { After = after };

    /// <summary>For <see cref="NodeOutcome.Waiting"/>: how long.</summary>
    public TimeSpan? After { get; init; }
}

/// <summary>A node type as the palette and the checks see it.</summary>
public sealed record NodeTypeDescriptor(
    string Key, string Name, string? Category, string? Description, bool ChangesShape,
    IReadOnlyList<string> Outputs, Type Type, Type SettingsType, IReadOnlyList<NodeSettingField> Settings,
    NodeGather Gather = NodeGather.Item, string? OutputsFrom = null, NodeKind Kind = NodeKind.App)
{
    /// <summary>It runs only in the Worker (<see cref="NodeTypeAttribute.WorkerOnly"/>).</summary>
    public bool WorkerOnly { get; init; }

    /// <summary>The key of the integration it's part of (<see cref="Integrations.GearsIntegrationAttribute"/> on its assembly); null for none.</summary>
    public string? Integration { get; init; }

    /// <summary>For a trigger: an example of the item it sends (<see cref="NodeTypeAttribute.Sends"/>); null when it doesn't say.</summary>
    public JsonObject? Sends { get; init; }

    public bool HasOutput(string output) => Outputs.Contains(output, StringComparer.OrdinalIgnoreCase);
}

/// <summary>A field of a node type's settings, for the inspector's form.</summary>
/// <param name="Name">Its JSON name.</param>
/// <param name="Type">Its value's type: text, number, boolean, date, choice or json.</param>
/// <param name="Label">What the inspector calls it.</param>
/// <param name="Description">What it's for.</param>
/// <param name="Required">Whether it must be set.</param>
/// <param name="Picks">What it picks (<see cref="PicksAttribute"/>), camelCase; null for a plain value.</param>
/// <param name="Of">For a property or a data source's models: the JSON name of the setting naming its model or data source.</param>
/// <param name="Kinds">For a data source: the kinds it takes (<c>Csv,Xlsx</c>); any when null.</param>
/// <param name="Default">Its value when it isn't set (the settings class's initial value); null for none.</param>
/// <param name="Options">For a choice (an enum): the values it takes, as they're written (camelCase).</param>
/// <param name="When">When it shows (<see cref="ShownWhenAttribute"/>); always when null.</param>
/// <param name="Source">For an option: the options source's key (<see cref="PicksAttribute.Source"/>).</param>
public sealed record NodeSettingField(string Name, string Type, string Label, string? Description, bool Required,
    string? Picks = null, string? Of = null, string? Kinds = null, JsonNode? Default = null, IReadOnlyList<string>? Options = null,
    SettingCondition? When = null, string? Source = null);

/// <summary>The node types found in assemblies: the canvas's palette, and what workers run.</summary>
public sealed class NodeTypeRegistry
{
    private readonly Dictionary<string, NodeTypeDescriptor> _types = new(StringComparer.OrdinalIgnoreCase);

    public IReadOnlyCollection<NodeTypeDescriptor> Types => _types.Values;

    public NodeTypeDescriptor? Find(string key) => _types.GetValueOrDefault(key);

    /// <summary>The node types (classes with <see cref="NodeTypeAttribute"/>) in the assemblies.</summary>
    public static NodeTypeRegistry FromAssemblies(params Assembly[] assemblies)
    {
        var registry = new NodeTypeRegistry();
        foreach (var type in assemblies.SelectMany(a => a.GetTypes()))
            if (!type.IsAbstract && type.GetCustomAttribute<NodeTypeAttribute>() is not null)
                registry.Add(type);
        return registry;
    }

    /// <summary>Adds one node type.</summary>
    public NodeTypeDescriptor Add(Type type)
    {
        var attribute = type.GetCustomAttribute<NodeTypeAttribute>()
            ?? throw new ArgumentException($"{type.Name} has no [NodeType].", nameof(type));
        var isSet = typeof(ISetNode).IsAssignableFrom(type);
        if (!isSet && !typeof(INode).IsAssignableFrom(type))
            throw new ArgumentException($"{type.Name} isn't a node type: derive it from Node<TSettings>, RecordNode<TRecord, TSettings> or SetNode<TSettings>.", nameof(type));
        var gather = isSet ? (attribute.Gather == NodeGather.Item ? NodeGather.Batch : attribute.Gather) : NodeGather.Item;
        if (!isSet && attribute.Gather != NodeGather.Item)
            throw new ArgumentException($"{type.Name} takes one item at a time; derive it from SetNode<TSettings> to gather {attribute.Gather}.", nameof(type));
        var key = attribute.Key ?? type.Name;
        if (_types.TryGetValue(key, out var existing) && existing.Type != type)
            throw new ArgumentException($"Two node types use the key {key}: {existing.Type.FullName} and {type.FullName}.", nameof(type));
        var settingsType = SettingsTypeOf(type);
        var outputs = new List<string> { NodeOutputs.Success, NodeOutputs.Failure };
        foreach (var output in type.GetCustomAttribute<OutputsAttribute>()?.Names ?? [])
            if (!outputs.Contains(output, StringComparer.OrdinalIgnoreCase))
                outputs.Add(output);
        var outputsFrom = type.GetCustomAttribute<OutputsFromAttribute>()?.Setting is { } setting ? JsonNamingPolicy.CamelCase.ConvertName(setting) : null;
        var descriptor = new NodeTypeDescriptor(key, attribute.Name, attribute.Category, attribute.Description,
            attribute.ChangesShape, outputs, type, settingsType, FieldsOf(settingsType), gather, outputsFrom, attribute.Kind)
        {
            WorkerOnly = attribute.WorkerOnly,
            Integration = type.Assembly.GetCustomAttribute<Integrations.GearsIntegrationAttribute>()?.Key,
            Sends = attribute.Sends is { } sends
                ? JsonNode.Parse(sends) as JsonObject ?? throw new ArgumentException($"{type.Name}'s Sends must be a JSON object.", nameof(type))
                : null
        };
        _types[key] = descriptor;
        return descriptor;
    }

    private static Type SettingsTypeOf(Type type)
    {
        for (var t = type; t is not null; t = t.BaseType)
            if (t.IsGenericType && t.GetGenericTypeDefinition() == typeof(NodeBase<>))
                return t.GetGenericArguments()[0];
        return typeof(NoSettings);
    }

    /// <summary>The fields of a settings class, for a form: a node type's, or a storage's location (<see cref="Integrations.IStorageCapability"/>).</summary>
    internal static List<NodeSettingField> FieldsOf(Type settingsType)
    {
        // The settings class's initial values: what an unset setting is.
        object? initial = null;
        try { initial = Activator.CreateInstance(settingsType); }
        catch (MissingMethodException) { }
        // A setting kept only so saved flows still read ([Browsable(false)]) isn't offered.
        return [.. settingsType.GetProperties(BindingFlags.Public | BindingFlags.Instance)
            .Where(p => p.CanWrite && p.GetCustomAttribute<System.ComponentModel.BrowsableAttribute>() is not { Browsable: false })
            .Select(p =>
            {
                var display = p.GetCustomAttribute<DisplayAttribute>();
                var picks = p.GetCustomAttribute<PicksAttribute>();
                return new NodeSettingField(JsonNamingPolicy.CamelCase.ConvertName(p.Name), TypeName(p.PropertyType),
                    display?.GetName() ?? p.Name, display?.GetDescription(), p.GetCustomAttribute<RequiredAttribute>() is not null,
                    picks is null ? null : JsonNamingPolicy.CamelCase.ConvertName(picks.Picks.ToString()),
                    picks?.Of is { } of ? JsonNamingPolicy.CamelCase.ConvertName(of) : null, picks?.Kinds, DefaultOf(p, initial),
                    (Nullable.GetUnderlyingType(p.PropertyType) ?? p.PropertyType) is { IsEnum: true } choice
                        ? [.. Enum.GetNames(choice).Where(n => choice.GetField(n)!.GetCustomAttribute<System.ComponentModel.BrowsableAttribute>() is not { Browsable: false })
                            .Select(JsonNamingPolicy.CamelCase.ConvertName)] : null,
                    p.GetCustomAttribute<ShownWhenAttribute>() is { } when
                        ? new SettingCondition(JsonNamingPolicy.CamelCase.ConvertName(when.Setting),
                            [.. when.Values.Select(v => JsonNamingPolicy.CamelCase.ConvertName(v.ToString()!))])
                        : null,
                    picks?.Source);
            })];
    }

    /// <summary>A setting's initial value as JSON; null when it has none (null, empty text, an empty list).</summary>
    private static JsonNode? DefaultOf(PropertyInfo property, object? initial)
    {
        var value = initial is null ? null : property.GetValue(initial);
        return value switch
        {
            null => null,
            string { Length: 0 } => null,
            System.Collections.ICollection { Count: 0 } => null,
            _ => JsonSerializer.SerializeToNode(value, property.PropertyType, PipelineJson.Options)
        };
    }

    private static string TypeName(Type type)
    {
        var t = Nullable.GetUnderlyingType(type) ?? type;
        if (t == typeof(string)) return "text";
        if (t == typeof(bool)) return "boolean";
        if (t.IsEnum) return "choice";
        if (t == typeof(int) || t == typeof(long) || t == typeof(double) || t == typeof(decimal)) return "number";
        if (t == typeof(DateTime) || t == typeof(DateTimeOffset)) return "date";
        return "json";
    }

    /// <summary>A node's settings read into its type's settings class.</summary>
    internal static object ReadSettings(NodeTypeDescriptor type, JsonObject settings)
        => settings.Deserialize(type.SettingsType, PipelineJson.Options) ?? Activator.CreateInstance(type.SettingsType)!;
}
