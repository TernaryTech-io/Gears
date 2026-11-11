using System.Text.Json;

namespace Ternary.Gears.Modeling;

/// <summary>A property's form settings as <c>.gears/model-forms.json</c> keeps them.</summary>
/// <param name="Model">The model's name.</param>
/// <param name="Property">The property's name.</param>
/// <param name="Form">Its settings.</param>
public sealed record ModelFormEntry(string Model, string Property, PropertyForm Form);

/// <summary>
/// The properties' form settings (<see cref="PropertyForm"/>): not C# attributes, so they're kept
/// beside the spec, by model and property. The model document carries them on each property, so a
/// rename moves them and a deletion drops them when the document is saved.
/// </summary>
public static class ModelFormSettings
{
    /// <summary>Where they're kept, in the project's repository.</summary>
    public const string Path = ".gears/model-forms.json";

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true,
        DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull
    };

    /// <summary>The settings in a working copy or checkout; empty when there are none.</summary>
    public static IReadOnlyList<ModelFormEntry> Read(string root)
    {
        var path = System.IO.Path.Combine(root, Path);
        if (!File.Exists(path))
            return [];
        try
        {
            return JsonSerializer.Deserialize<List<ModelFormEntry>>(File.ReadAllText(path), Json) ?? [];
        }
        catch (JsonException)
        {
            return [];
        }
    }

    /// <summary>The settings in a file's bytes (at a commit); empty when they can't be read.</summary>
    public static IReadOnlyList<ModelFormEntry> Parse(byte[] bytes)
    {
        try
        {
            return JsonSerializer.Deserialize<List<ModelFormEntry>>(bytes, Json) ?? [];
        }
        catch (JsonException)
        {
            return [];
        }
    }

    /// <summary>Writes the settings; with none, removes the file.</summary>
    public static void Write(string root, IReadOnlyList<ModelFormEntry> entries)
    {
        var path = System.IO.Path.Combine(root, Path);
        if (entries.Count == 0)
        {
            File.Delete(path);
            return;
        }
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(path)!);
        File.WriteAllText(path, Serialize(entries) + "\n");
    }

    /// <summary>The settings <paramref name="document"/>'s properties carry, under their current names.</summary>
    public static List<ModelFormEntry> Options(ModelDocument document)
        => [.. from model in document.Models
               from property in model.Properties
               where property.Form is { IsEmpty: false }
               select new ModelFormEntry(model.Name, property.Name, property.Form!)];

    /// <summary>Puts each entry's settings on its property of <paramref name="models"/>.</summary>
    public static void Apply(IEnumerable<RecordModel> models, IReadOnlyList<ModelFormEntry> entries)
    {
        if (entries.Count == 0)
            return;
        foreach (var model in models)
            foreach (var property in model.Properties)
                property.Form = entries.FirstOrDefault(e => e.Model == model.Name && e.Property == property.Name)?.Form ?? property.Form;
    }

    /// <summary>Whether two sets of settings are the same.</summary>
    public static bool Same(IReadOnlyList<ModelFormEntry> a, IReadOnlyList<ModelFormEntry> b) => Serialize(a) == Serialize(b);

    /// <summary>The properties whose settings a save changes (safe: nothing in the database changes).</summary>
    public static IEnumerable<ModelChange> CompareOptions(IReadOnlyList<ModelFormEntry> before, ModelDocument after)
    {
        foreach (var model in after.Models)
            foreach (var property in model.Properties.Where(p => model.OriginalName is not null && p.OriginalName is not null))
            {
                var was = before.FirstOrDefault(e => e.Model == (model.OriginalName ?? model.Name) && e.Property == (property.OriginalName ?? property.Name))?.Form;
                var now = property.Form is { IsEmpty: false } form ? form : null;
                if (JsonSerializer.Serialize(was, Json) != JsonSerializer.Serialize(now, Json))
                    yield return new(ChangeRisk.Safe, $"{model.Name}.{property.Name}", "Its form settings changed.");
            }
    }

    private static string Serialize(IReadOnlyList<ModelFormEntry> entries)
        => JsonSerializer.Serialize(entries.OrderBy(e => e.Model, StringComparer.Ordinal).ThenBy(e => e.Property, StringComparer.Ordinal), Json).ReplaceLineEndings("\n");
}
