using System.Globalization;
using System.Reflection;
using Microsoft.Extensions.DependencyInjection;
using Ternary.Data;
using Ternary.Gears.Expressions;

namespace Ternary.Gears.Pipelines.Data;

/// <summary>
/// What <c>record('Model', key, 'Data source'?)</c> reads in a pipeline's or workflow's <c>{{ }}</c>
/// fields (Related-Records-Plan step 6): a record of the run's models by its key, read as the run's
/// other reads are (<see cref="GearsModels"/>), as JSON values. Kept for the step, so the same call
/// reads once.
/// </summary>
public static class GearsRecords
{
    /// <summary>A reader on the step's models; null where there are none (a check, a test without them).</summary>
    public static RecordReader? ReaderFor(IServiceProvider services)
        => services.GetService<GearsModels>() is { } models ? Reader(models) : null;

    /// <summary>A reader on <paramref name="models"/>, keeping what it reads.</summary>
    public static RecordReader Reader(GearsModels models)
    {
        Dictionary<(string, string?, string), object?> kept = [];
        return (model, key, source) =>
        {
            if (!kept.TryGetValue((model, source, key), out var found))
                kept[(model, source, key)] = found = Read(models, model, key, source);
            return found;
        };
    }

    /// <summary>
    /// The record, or null: when there's no such stored model in that data source (the Project
    /// Database's without one), or no record by that key, or the key can't be one of its keys.
    /// </summary>
    private static object? Read(GearsModels models, string name, string key, string? source)
    {
        if (models.Find(name) is not { IsShape: false } model || !string.Equals(SourceOf(model), source, StringComparison.OrdinalIgnoreCase))
            return null;
        if (KeyOf(model, key, external: source is not null) is not { } id)
            return null;
        return models.Fetch(model, id) is { } record ? Expressions.Expressions.FromJson(GearsModels.ToJson(model, record)) : null;
    }

    /// <summary>The Database Data Source a model's records are in (its record interface's <c>[DatabaseDataSource]</c>); null for the Project Database.</summary>
    private static string? SourceOf(GearsModel model)
    {
        var attribute = model.Category?.GetCustomAttributes(false).FirstOrDefault(a => a.GetType().Name == "DatabaseDataSourceAttribute");
        return attribute?.GetType().GetProperty("Name")?.GetValue(attribute) as string;
    }

    /// <summary>
    /// The key: the Project Database's as its 24 hex digits; a database's as its key column's type
    /// (a whole number, a Guid or text). Null when it can't be one.
    /// </summary>
    private static Key? KeyOf(GearsModel model, string key, bool external)
    {
        if (!external)
            return Key.TryParse(key, out var parsed) ? parsed : null;
        var column = model.Type.GetProperties(BindingFlags.Public | BindingFlags.Instance).FirstOrDefault(p => p.IsDefined(typeof(DbKeyAttribute), true));
        var type = column is null ? typeof(string) : Nullable.GetUnderlyingType(column.PropertyType) ?? column.PropertyType;
        try
        {
            return type == typeof(int) ? Key.Of(int.Parse(key, CultureInfo.InvariantCulture))
                : type == typeof(long) || type == typeof(short) ? Key.Of(long.Parse(key, CultureInfo.InvariantCulture))
                : type == typeof(Guid) ? Key.Of(Guid.Parse(key))
                : Key.Of(key);
        }
        catch (Exception e) when (e is FormatException or OverflowException or ArgumentException)
        {
            return null;
        }
    }
}
