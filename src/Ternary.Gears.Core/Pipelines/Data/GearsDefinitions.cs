using System.Text.Json;
using Ternary.Gears.Converters;
using Ternary.Gears.Modeling;

namespace Ternary.Gears.Pipelines.Data;

/// <summary>
/// The project's definitions a Worker was built with, copied beside it into <c>gears/</c> from
/// <c>.gears/</c> (the Worker's <c>Directory.Build.targets</c> does it): the Converters and their
/// uses, the External Data Sources with their models, and the shapes. The built-in node types read
/// them to read files, convert values and know a target's rules; like the pipelines, they're the
/// ones of the commit the Worker was built at.
/// </summary>
public sealed class GearsDefinitions
{
    /// <summary>The folder beside the Worker they're copied to.</summary>
    public const string Folder = "gears";

    /// <summary>The files' names, as in <c>.gears/</c>.</summary>
    public const string ConvertersFileName = "converters.json", DataSourcesFileName = "datasources.json", ShapesFileName = "shapes.json";

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    /// <summary>The Converters and which properties use them, for which data sources.</summary>
    public ConvertersFile Converters { get; init; } = new();

    /// <summary>The External Data Sources: how each file is read, and its models.</summary>
    public IReadOnlyList<DataSourceOptions> DataSources { get; init; } = [];

    /// <summary>The shapes: structures only, such as a pipeline's target.</summary>
    public IReadOnlyList<RecordModel> Shapes { get; init; } = [];

    /// <summary>The definitions in <paramref name="folder"/>; a missing file is none.</summary>
    /// <exception cref="InvalidOperationException">A file isn't what it should be.</exception>
    public static GearsDefinitions Load(string folder)
        => From(name => Path.Combine(folder, name) is var path && File.Exists(path) ? File.ReadAllText(path) : null);

    /// <summary>The definitions <paramref name="read"/> gives by file name (null for a missing one): a commit's, say.</summary>
    /// <exception cref="InvalidOperationException">A file isn't what it should be.</exception>
    public static GearsDefinitions From(Func<string, string?> read) => new()
    {
        Converters = Read(read, ConvertersFileName, ConvertersJson.Parse) ?? new(),
        DataSources = Read(read, DataSourcesFileName, json => JsonSerializer.Deserialize<List<DataSourceOptions>>(json, Json)) ?? [],
        Shapes = Read(read, ShapesFileName, json => JsonSerializer.Deserialize<List<RecordModel>>(json, Json)) ?? []
    };

    /// <summary>The ones beside the running Worker.</summary>
    public static GearsDefinitions LoadBesideApp() => Load(Path.Combine(AppContext.BaseDirectory, Folder));

    /// <summary>A data source by name (as the Studio names it: "Customer List").</summary>
    public DataSourceOptions? DataSource(string name)
        => DataSources.FirstOrDefault(s => string.Equals(s.Name, name, StringComparison.OrdinalIgnoreCase));

    /// <summary>A data source's model: a CSV file's one, or a workbook's or database's by name (the first when none is named).</summary>
    public RecordModel? ModelOf(DataSourceOptions source, string? model = null)
        => source.Model is { } one && (model is null || string.Equals(one.Name, model, StringComparison.OrdinalIgnoreCase))
            ? one
            : (source.Models ?? []).FirstOrDefault(m => model is null || string.Equals(m.Name, model, StringComparison.OrdinalIgnoreCase));

    /// <summary>A shape by name.</summary>
    public RecordModel? Shape(string name)
        => Shapes.FirstOrDefault(s => string.Equals(s.Name, name, StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// The Converters <paramref name="model"/>.<paramref name="property"/> tries, in order, for
    /// values from <paramref name="source"/> (a data source's name; null for any): those tied to the
    /// source first, then those for any source, as the Studio's Conversions tab orders them. Ones
    /// that are gone are skipped.
    /// </summary>
    public IReadOnlyList<ConverterDefinition> ConvertersFor(string model, string property, string? source)
    {
        var use = Converters.Uses.FirstOrDefault(u => u.Model == model && u.Property == property);
        if (use is null)
            return [];
        var tied = use.Converters.Where(c => source is not null && c.Source == source);
        var any = use.Converters.Where(c => c.Source is null);
        return [.. tied.Concat(any)
            .Select(c => Converters.Converters.FirstOrDefault(d => d.Name == c.Converter))
            .OfType<ConverterDefinition>()
            .DistinctBy(d => d.Name)];
    }

    private static T? Read<T>(Func<string, string?> read, string name, Func<string, T?> parse) where T : class
    {
        if (read(name) is not { } text)
            return null;
        try
        {
            return parse(text);
        }
        catch (JsonException e)
        {
            throw new InvalidOperationException($"{name} isn't valid: {e.Message}", e);
        }
    }
}
