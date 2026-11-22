using System.Text.Json;
using Ternary.Code.Core;
using Ternary.Data;
using Ternary.Data.Code;

namespace Ternary.Gears.Modeling;

/// <summary>
/// Shapes (Automation, decision 16): models that only describe a structure, such as a pipeline's
/// target (another system's record, a file's rows). A shape is a model with
/// <see cref="RecordModel.Shape"/> set: it's built in the Model Builder beside the others, with
/// properties and their rules and Converters, and gets a plain class in the Models library's
/// <c>Shapes/Generated</c>, but no table, no migrations, no API routes and no forms.
/// <c>.gears/shapes.json</c> is their truth, as <c>.gears/datasources.json</c> is the data
/// sources' models': reading puts them in the document (<see cref="Split"/>), and saving takes
/// them out again (<see cref="Options"/>) before the spec is merged.
/// </summary>
public static class Shapes
{
    /// <summary>The shapes file, beside the spec.</summary>
    public const string Path = ".gears/shapes.json";

    /// <summary>The folder under the Models library their classes go in. Not <see cref="DatabaseCode.Folder"/>: its writer clears that.</summary>
    public const string Folder = "Shapes/Generated";

    /// <summary>The header of their generated files.</summary>
    public const string HeaderNote = "Written from .gears/shapes.json when the model is saved: edit shapes in the Gears Studio. Changes here are lost.";

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true,
        DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull
    };

    /// <summary>Reads a shapes file's text; an empty list for none.</summary>
    public static List<RecordModel> Parse(string? json)
        => string.IsNullOrWhiteSpace(json) ? [] : JsonSerializer.Deserialize<List<RecordModel>>(json, Json) ?? [];

    /// <summary>A shapes file's text.</summary>
    public static string Serialize(IReadOnlyList<RecordModel> shapes) => JsonSerializer.Serialize(shapes, Json).ReplaceLineEndings("\n") + "\n";

    /// <summary>Adds the shapes to <paramref name="document"/>'s models, marked as read.</summary>
    public static ModelDocument Split(ModelDocument document, IReadOnlyList<RecordModel> shapes)
    {
        foreach (var stored in shapes)
        {
            var shape = Copy(stored);
            shape.Shape = true;
            shape.OriginalName = shape.Name;
            foreach (var property in shape.Properties)
                property.OriginalName = property.Name;
            document.Models.Add(shape);
        }
        return document;
    }

    /// <summary>The shapes file's entries for <paramref name="document"/>'s shapes, in order.</summary>
    public static List<RecordModel> Options(ModelDocument document)
        => [.. document.Models.Where(m => m.Shape).Select(found =>
        {
            var shape = Copy(found);
            // The file is a shape list: what's implied by being in it isn't written.
            shape.Shape = false;
            shape.OriginalName = null;
            shape.Interface = null;
            shape.StoredName = null;
            shape.Source = null;
            shape.Relations = [];
            foreach (var property in shape.Properties)
            {
                property.OriginalName = null;
                // Converters' uses are kept with the Converters (.gears/converters.json), as for any model.
                property.Conversions = null;
                property.Form = null;
            }
            return shape;
        })];

    /// <summary>Whether two shape lists are the same.</summary>
    public static bool Same(IReadOnlyList<RecordModel> a, IReadOnlyList<RecordModel> b) => Serialize(a) == Serialize(b);

    /// <summary>
    /// Checks the shapes: names that are C# identifiers, unique among every model and dataset;
    /// their properties as any model's, values only (no files, keys, indexes or relations).
    /// </summary>
    public static void Validate(ModelDocument document, List<ModelIssue> issues)
    {
        var others = document.Models.Where(m => !m.Shape).Select(m => m.Name).Concat(document.Datasets.Select(d => d.Name)).ToHashSet(StringComparer.OrdinalIgnoreCase);
        HashSet<string> names = new(StringComparer.OrdinalIgnoreCase);
        for (var m = 0; m < document.Models.Count; m++)
        {
            var shape = document.Models[m];
            if (!shape.Shape)
                continue;
            var path = $"models[{m}]";
            if (shape.Source is not null)
                issues.Add(new($"{path}.name", $"{shape.Name} reads {shape.Source}, so it can't be a shape."));
            if (!ModelMapper.IsIdentifier(shape.Name))
                issues.Add(new($"{path}.name", "A shape's name must be a C# identifier: a letter first, then letters, digits or _."));
            else if (others.Contains(shape.Name) || !names.Add(shape.Name))
                issues.Add(new($"{path}.name", $"There's already a model named {shape.Name}."));
            if (shape.Relations.Count > 0)
                issues.Add(new($"{path}.relations", "A shape has properties only: it isn't stored, so it has no relations."));

            var members = new HashSet<string>(StringComparer.Ordinal);
            for (var p = 0; p < shape.Properties.Count; p++)
            {
                var property = shape.Properties[p];
                var propertyPath = $"{path}.properties[{p}]";
                ModelMapper.ValidateProperty(property, propertyPath, shape.Name, members, issues);
                if (!ExternalDataSources.ValueTypes.Contains(property.Type))
                    issues.Add(new($"{propertyPath}.type", $"A shape's properties are values: {property.Type} isn't one."));
                if (property.File)
                    issues.Add(new($"{propertyPath}.file", "A shape isn't stored, so it holds no files."));
                if (property.Key is not null || property.Indexed || property.Unique)
                    issues.Add(new($"{propertyPath}.indexed", "A shape isn't stored, so it has no key or indexes."));
            }
        }
    }

    /// <summary>What saving changes about the shapes, for the review. None of it touches a database, so it's all safe.</summary>
    public static IEnumerable<ModelChange> CompareOptions(IReadOnlyList<RecordModel> before, ModelDocument after)
    {
        var now = Options(after);
        var shapes = after.Models.Where(m => m.Shape).ToList();
        for (var i = 0; i < now.Count; i++)
        {
            var original = shapes[i].OriginalName;
            var old = before.FirstOrDefault(b => b.Name == (original ?? now[i].Name));
            if (old is null)
                yield return new ModelChange(ChangeRisk.Safe, now[i].Name, $"New shape with {Count(now[i].Properties.Count)}. It has no table.");
            else if (old.Name != now[i].Name)
                yield return new ModelChange(ChangeRisk.Safe, now[i].Name, Same([Renamed(old, now[i].Name)], [now[i]])
                    ? $"Shape renamed from {old.Name}." : $"Shape renamed from {old.Name}, and changed.");
            else if (!Same([old], [now[i]]))
                yield return new ModelChange(ChangeRisk.Safe, now[i].Name, "Shape changed.");
        }
        foreach (var old in before.Where(b => !shapes.Any(s => (s.OriginalName ?? s.Name) == b.Name)))
            yield return new ModelChange(ChangeRisk.Safe, old.Name, "Shape removed. It had no table, so no data goes with it.");
    }

    /// <summary>
    /// The shapes' classes, in the Models library's namespace (<paramref name="assemblyName"/>):
    /// plain classes with their properties' types and checks (DataAnnotations), and nothing that
    /// stores them.
    /// </summary>
    public static CodeAssembly Spec(string assemblyName, IReadOnlyList<RecordModel> shapes, DataSourceProvider provider)
    {
        var spec = CodeAssembly.Create(assemblyName).WithVersion(1, 0, 0).AsRecordLibrary();
        foreach (var shape in shapes)
        {
            var type = spec.HasClass(shape.Name);
            type.Description = string.IsNullOrWhiteSpace(shape.Description) ? $"The shape {shape.Name}: a structure, not stored." : shape.Description.Trim();
            foreach (var property in shape.Properties)
            {
                var code = new CodeProperty { Name = property.Name };
                ModelMapper.ApplyProperty(code, property, provider);
                // Nothing about storage: no columns, keys or indexes.
                code.Attributes.RemoveAll(a => a.Type.Name is { } name && name.StartsWith("Db", StringComparison.Ordinal));
                type.HasProperty(code);
            }
        }
        spec.Link();
        return spec;
    }

    private static RecordModel Renamed(RecordModel model, string name)
    {
        var copy = Copy(model);
        copy.Name = name;
        return copy;
    }

    private static string Count(int properties) => properties == 1 ? "1 property" : $"{properties} properties";

    private static RecordModel Copy(RecordModel model)
        => JsonSerializer.Deserialize<RecordModel>(JsonSerializer.Serialize(model, Json), Json)!;
}
