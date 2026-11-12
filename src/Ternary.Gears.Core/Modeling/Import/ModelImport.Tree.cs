using System.Globalization;
using System.Text.Json;
using YamlDotNet.Core;
using YamlDotNet.Serialization;

namespace Ternary.Gears.Modeling.Import;

// JSON and YAML: records in a tree. Both are read into the same shape (objects as dictionaries,
// arrays as lists, values as invariant text) and walked the same way.
public static partial class ModelImport
{
    /// <summary>How deep nested objects are followed.</summary>
    private const int MaxDepth = 8;

    /// <summary>
    /// Models from JSON: a top-level array of objects is the rows of a model named after the file;
    /// an object whose members are all arrays of objects is a model per member; any other object is
    /// one record. Nested objects become models with Has one, arrays of objects models with Has
    /// many, and arrays of values Array properties.
    /// </summary>
    public static ModelParseResult FromJson(string text, string fileName)
    {
        if (string.IsNullOrWhiteSpace(text))
            return new([], [], "The file is empty.");
        try
        {
            using var document = JsonDocument.Parse(text, new JsonDocumentOptions { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip });
            return FromTree(Tree(document.RootElement), fileName);
        }
        catch (JsonException e)
        {
            return new([], [], $"That isn't JSON: {e.Message}");
        }
    }

    /// <summary>Models from YAML, read as <see cref="FromJson"/> reads JSON (its first document).</summary>
    public static ModelParseResult FromYaml(string text, string fileName)
    {
        if (string.IsNullOrWhiteSpace(text))
            return new([], [], "The file is empty.");
        try
        {
            var read = new DeserializerBuilder().Build().Deserialize<object?>(text);
            return FromTree(Tree(read), fileName);
        }
        catch (YamlException e)
        {
            return new([], [], $"That isn't YAML: {e.Message}");
        }
    }

    private static object? Tree(JsonElement element) => element.ValueKind switch
    {
        JsonValueKind.Object => element.EnumerateObject().GroupBy(p => p.Name).ToDictionary(g => g.Key, g => Tree(g.Last().Value)),
        JsonValueKind.Array => element.EnumerateArray().Select(Tree).ToList(),
        JsonValueKind.String => element.GetString(),
        JsonValueKind.Number => element.GetRawText(),
        JsonValueKind.True => "true",
        JsonValueKind.False => "false",
        _ => null
    };

    private static object? Tree(object? node) => node switch
    {
        IDictionary<object, object?> map => map.GroupBy(p => Convert.ToString(p.Key, CultureInfo.InvariantCulture) ?? "")
            .ToDictionary(g => g.Key, g => Tree(g.Last().Value)),
        IEnumerable<object?> list when node is not string => list.Select(Tree).ToList(),
        null => null,
        _ => Convert.ToString(node, CultureInfo.InvariantCulture)
    };

    private static ModelParseResult FromTree(object? root, string fileName)
    {
        var name = ModelName(Path.GetFileNameWithoutExtension(fileName), "Imported");
        var walk = new TreeWalk();
        switch (root)
        {
            case List<object?> list when list.Count > 0 && list.All(i => i is Dictionary<string, object?> or null):
                walk.Add(name, Records(list), 0);
                break;
            case Dictionary<string, object?> map when map.Count > 0 && map.Values.All(v => v is List<object?> l && l.Count > 0 && l.All(i => i is Dictionary<string, object?>)):
                foreach (var (key, value) in map)
                    walk.Add(ModelName(key, name), Records((List<object?>)value!), 0);
                break;
            case Dictionary<string, object?> map when map.Count > 0:
                walk.Add(name, [map], 0);
                break;
            default:
                return new([], [], "There are no records here: a list of objects, or an object, is read as a model's records.");
        }
        return new(walk.Models(), walk.Warnings);
    }

    private static List<Dictionary<string, object?>> Records(List<object?> list) => [.. list.OfType<Dictionary<string, object?>>()];

    /// <summary>
    /// The models found walking records: each by name, with all its records (a name met again, such
    /// as an address in two places, gathers both), its fields in the order they're first seen, and
    /// the relations to the models its nested objects and lists make.
    /// </summary>
    private sealed class TreeWalk
    {
        private sealed class Shape(string name)
        {
            public string Name { get; } = name;
            public List<Dictionary<string, object?>> Rows { get; } = [];
            public List<string> Fields { get; } = [];
            /// <summary>Fields that are nested records: the model they make, and whether there are several.</summary>
            public Dictionary<string, (string Target, bool Many)> Nested { get; } = [];
        }

        private readonly List<Shape> shapes = [];
        public List<string> Warnings { get; } = [];

        public void Add(string name, List<Dictionary<string, object?>> rows, int depth)
        {
            var shape = shapes.FirstOrDefault(s => s.Name == name);
            if (shape is null)
                shapes.Add(shape = new Shape(name));
            shape.Rows.AddRange(rows.Take(Math.Max(0, SampleRows - shape.Rows.Count)));
            foreach (var field in rows.SelectMany(r => r.Keys))
                if (!shape.Fields.Contains(field))
                    shape.Fields.Add(field);

            foreach (var field in shape.Fields)
            {
                var values = rows.Select(r => r.GetValueOrDefault(field)).Where(v => v is not null).ToList();
                var objects = values.OfType<Dictionary<string, object?>>().ToList();
                var lists = values.OfType<List<object?>>().ToList();
                var listed = lists.SelectMany(l => l).Where(i => i is not null).ToList();
                List<Dictionary<string, object?>> children;
                bool many;
                if (objects.Count > 0 && objects.Count == values.Count)
                    (children, many) = (objects, false);
                else if (lists.Count > 0 && lists.Count == values.Count && listed.Count > 0 && listed.All(i => i is Dictionary<string, object?>))
                    (children, many) = ([.. listed.Cast<Dictionary<string, object?>>()], true);
                else
                    continue;
                if (depth >= MaxDepth)
                {
                    Warnings.Add($"{name}.{field} is nested too deep; it's kept as JSON.");
                    continue;
                }
                var target = shape.Nested.TryGetValue(field, out var known) ? known.Target : ModelName(field, $"{name}{IdentifierName(field) ?? "Item"}");
                if (target == name)
                    target = $"{name}{(many ? "Item" : "Detail")}";
                shape.Nested[field] = (target, many);
                Add(target, children, depth + 1);
            }
        }

        public List<RecordModel> Models() => [.. shapes.Select(Model)];

        private RecordModel Model(Shape shape)
        {
            HashSet<string> taken = new(StringComparer.OrdinalIgnoreCase);
            var model = new RecordModel { Name = shape.Name };
            // A has-one's key (CustomerId) is kept for it: a field of that name takes another.
            foreach (var (field, nested) in shape.Nested)
                if (!nested.Many && IdentifierName(field) is { } relation)
                    taken.Add($"{relation}Id");
            // So is the key a list it's nested in keeps on it (OrderId, for an order's lines).
            foreach (var owner in shapes.Where(s => s.Nested.Values.Any(n => n.Many && n.Target == shape.Name)))
                taken.Add(ModelMapper.KeptKeyOf(owner.Name));
            for (var i = 0; i < shape.Fields.Count; i++)
            {
                var field = shape.Fields[i];
                var name = PropertyName(field, i, shape.Name, taken, Warnings);
                if (shape.Nested.TryGetValue(field, out var nested))
                {
                    model.Relations.Add(new RelationModel { Name = name, Kind = nested.Many ? RelationKind.HasMany : RelationKind.HasOne, Target = nested.Target, Position = i });
                    continue;
                }
                var values = shape.Rows.Select(r => r.GetValueOrDefault(field)).ToList();
                var lists = values.OfType<List<object?>>().ToList();
                PropertyModel property;
                if (lists.Count > 0 && lists.Count == values.Count(v => v is not null) && lists.SelectMany(l => l).All(v => v is null or string))
                {
                    // A list of values: its items' type (text, a number, a date, yes/no).
                    property = Infer(name, lists.SelectMany(l => l).Cast<string?>());
                    property = new PropertyModel
                    {
                        Name = name, Array = true,
                        Type = property.Type is PropertyType.Guid or PropertyType.Time ? PropertyType.String : property.Type
                    };
                }
                else if (values.Any(v => v is Dictionary<string, object?> or List<object?>))
                {
                    // Mixed shapes (an object here, text there) are kept as they are, as JSON.
                    property = new PropertyModel { Name = name, Type = PropertyType.String, TextFormat = TextFormat.Json, Nullable = true };
                    Warnings.Add($"{shape.Name}.{field} holds different shapes; it's kept as JSON.");
                }
                else
                    property = Infer(name, values.Select(v => v as string));
                property.Position = i;
                if (field.Trim() != name && field.Trim().Length is > 0 and <= 200)
                    property.Label = field.Trim();
                model.Properties.Add(property);
            }
            return model;
        }
    }
}
