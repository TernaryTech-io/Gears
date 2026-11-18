using System.ComponentModel.DataAnnotations;
using System.Linq.Expressions;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using Ternary.Data;

namespace Ternary.Gears.Pipelines.Data;

/// <summary>A property of a model or shape, as the built-in node types see it.</summary>
/// <param name="Name">Its name.</param>
/// <param name="Type">Its .NET type (<c>decimal?</c>, <c>List&lt;string&gt;</c>).</param>
/// <param name="Required">Whether it must have a value (<c>[Required]</c>).</param>
/// <param name="MaxLength">Text's longest length (<c>[MaxLength]</c>).</param>
/// <param name="Info">The property itself, to read and write it.</param>
public sealed record GearsModelProperty(string Name, Type Type, bool Required, int? MaxLength, PropertyInfo Info);

/// <summary>A model (stored in its category's database) or a shape (not stored), by name.</summary>
public sealed class GearsModel
{
    internal GearsModel(string name, Type type, Type? category)
    {
        Name = name;
        Type = type;
        Category = category;
        Properties = [.. type.GetProperties(BindingFlags.Public | BindingFlags.Instance)
            .Where(p => p.CanRead && p.CanWrite && p.GetIndexParameters().Length == 0 && !Stored.Contains(p.Name))
            .Select(p => new GearsModelProperty(p.Name, p.PropertyType, p.IsDefined(typeof(RequiredAttribute), true),
                p.GetCustomAttribute<MaxLengthAttribute>(true)?.Length, p))];
    }

    // What every record has, which the data source keeps: not the model's own values.
    private static readonly HashSet<string> Stored = [nameof(IRecord.Version), nameof(IRecord.TimeStamp)];

    /// <summary>Its class name.</summary>
    public string Name { get; }

    /// <summary>Its class.</summary>
    public Type Type { get; }

    /// <summary>The record interface whose data source stores it; null for a shape.</summary>
    public Type? Category { get; }

    /// <summary>Whether it's a shape: a structure only, never stored.</summary>
    public bool IsShape => Category is null;

    /// <summary>Its values (and, for a record, its <c>Id</c>).</summary>
    public IReadOnlyList<GearsModelProperty> Properties { get; }

    /// <summary>A property by name, ignoring case.</summary>
    public GearsModelProperty? Property(string name)
        => Properties.FirstOrDefault(p => string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase));
}

/// <summary>
/// The project's models and shapes in a Worker, by name: what Extract writes into, Map and
/// Validate read the rules of, and Import writes to. A record goes through its category's data
/// source (as the API's do); a shape has a class and nothing else. Values move between records and
/// states as JSON, with the models' own types.
/// </summary>
public sealed class GearsModels
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private readonly IServiceProvider _services;
    private readonly Dictionary<string, GearsModel> _models = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>The models of <paramref name="categories"/> (the record classes implementing them) and the shapes' classes.</summary>
    /// <param name="services">Where the categories' data sources are registered.</param>
    /// <param name="categories">The record interfaces (<c>ModelLibrary.Categories</c>).</param>
    /// <param name="shapes">The shapes' classes.</param>
    public GearsModels(IServiceProvider services, IEnumerable<Type> categories, IEnumerable<Type> shapes)
    {
        _services = services;
        foreach (var category in categories)
            foreach (var type in category.Assembly.GetTypes().Where(t => t is { IsClass: true, IsAbstract: false, IsPublic: true } && category.IsAssignableFrom(t)))
                _models[type.Name] = new GearsModel(type.Name, type, category);
        foreach (var type in shapes)
            _models.TryAdd(type.Name, new GearsModel(type.Name, type, null));
    }

    /// <summary>
    /// The models of the categories, and the shapes <paramref name="definitions"/> lists, found in
    /// the categories' assembly (the Models library) by name.
    /// </summary>
    public static GearsModels Of(IServiceProvider services, IReadOnlyList<Type> categories, GearsDefinitions definitions)
    {
        var library = categories.FirstOrDefault()?.Assembly;
        var shapes = library is null ? [] : definitions.Shapes
            .Select(s => library.GetTypes().FirstOrDefault(t => t.IsClass && t.Name == s.Name))
            .OfType<Type>();
        return new GearsModels(services, categories, shapes);
    }

    /// <summary>Every model and shape.</summary>
    public IReadOnlyCollection<GearsModel> All => _models.Values;

    /// <summary>A model or shape by name; null when there's none.</summary>
    public GearsModel? Find(string name) => _models.GetValueOrDefault(name);

    /// <summary>A model or shape by name.</summary>
    /// <exception cref="InvalidOperationException">There's none: it was renamed or removed since the pipeline was drawn.</exception>
    public GearsModel Get(string name)
        => Find(name) ?? throw new InvalidOperationException($"There's no model or shape {name} in this build.");

    /// <summary>A new instance of the model with <paramref name="values"/> set (by property name, ignoring case); others keep their defaults.</summary>
    /// <exception cref="JsonException">A value doesn't fit its property's type.</exception>
    public object New(GearsModel model, JsonObject values)
    {
        var instance = Activator.CreateInstance(model.Type) ?? throw new InvalidOperationException($"{model.Name} can't be made.");
        Set(model, instance, values);
        return instance;
    }

    /// <summary>Sets <paramref name="values"/> on an instance of the model; the <c>Id</c> isn't set from them.</summary>
    /// <exception cref="JsonException">A value doesn't fit its property's type.</exception>
    public static void Set(GearsModel model, object instance, JsonObject values)
    {
        foreach (var (name, value) in values)
        {
            if (model.Property(name) is not { } property || property.Name == nameof(IRecord.Id))
                continue;
            try
            {
                property.Info.SetValue(instance, value is null ? null : value.Deserialize(property.Type, Json));
            }
            catch (JsonException e)
            {
                throw new JsonException($"{model.Name}.{property.Name} can't hold {value?.ToJsonString()}: {e.Message}", e);
            }
        }
    }

    /// <summary>An instance's values as JSON (a record's key as its text).</summary>
    public static JsonObject ToJson(GearsModel model, object instance)
    {
        var values = new JsonObject();
        foreach (var property in model.Properties)
        {
            var value = property.Info.GetValue(instance);
            values[property.Name] = value switch
            {
                null => null,
                Key key => key.IsNull ? null : JsonValue.Create(key.ToString()),
                _ => JsonSerializer.SerializeToNode(value, property.Type, Json)
            };
        }
        return values;
    }

    /// <summary>The data source provider that stores the model.</summary>
    /// <exception cref="InvalidOperationException">It's a shape, or its category has no data source here.</exception>
    public IDataSourceProvider Provider(GearsModel model)
    {
        if (model.Category is not { } category)
            throw new InvalidOperationException($"{model.Name} is a shape: it isn't stored.");
        lock (_providers)
        {
            if (_providers.TryGetValue(category, out var found))
                return found;
            // Registered as the provider class the Models library declares for the category (as Ternary.Data finds it).
            var provider = (IDataSourceProvider?)_services.GetService(typeof(IDataSourceProvider<,>).MakeGenericType(category, typeof(Key)))
                ?? category.Assembly.GetTypes()
                    .Where(t => t is { IsClass: true, IsAbstract: false } && typeof(IDataSourceProvider).IsAssignableFrom(t) && Serves(t, category))
                    .Select(t => _services.GetService(t) as IDataSourceProvider)
                    .FirstOrDefault(p => p is not null)
                ?? throw new InvalidOperationException($"{category.Name} has no data source in this Worker.");
            return _providers[category] = provider;
        }
    }

    private readonly Dictionary<Type, IDataSourceProvider> _providers = [];

    /// <summary>Whether a provider class (or a base of it) takes <paramref name="category"/> as a type argument.</summary>
    private static bool Serves(Type provider, Type category)
    {
        for (var t = provider; t is not null && t != typeof(object); t = t.BaseType)
            if (t.IsGenericType && t.GetGenericArguments().Contains(category))
                return true;
        return false;
    }

    /// <summary>Inserts records of the model, in one save, and returns them with their keys.</summary>
    public IReadOnlyList<IRecord> Insert(GearsModel model, IEnumerable<IRecord> records) => [.. Provider(model).Insert(records)];

    /// <summary>Updates records of the model.</summary>
    public IReadOnlyList<IRecord> Update(GearsModel model, IEnumerable<IRecord> records) => [.. Provider(model).Update(records)];

    /// <summary>A record of the model by its key; null when there's none.</summary>
    public IRecord? Fetch(GearsModel model, Key id)
    {
        try
        {
            return Provider(model).Fetch(model.Type, id);
        }
        catch (KeyNotFoundException)
        {
            return null;
        }
    }

    /// <summary>The records of the model whose <paramref name="property"/> equals <paramref name="value"/> (converted to the property's type).</summary>
    public IReadOnlyList<IRecord> FindBy(GearsModel model, string property, object? value)
    {
        var info = (model.Property(property) ?? throw new InvalidOperationException($"{model.Name} has no property {property}.")).Info;
        var method = typeof(GearsModels).GetMethod(nameof(FindByCore), BindingFlags.NonPublic | BindingFlags.Static)!
            .MakeGenericMethod(model.Category ?? throw new InvalidOperationException($"{model.Name} is a shape: it isn't stored."), model.Type);
        return (IReadOnlyList<IRecord>)method.Invoke(null, [Provider(model), info, Convert(value, info.PropertyType)])!;
    }

    private static IReadOnlyList<IRecord> FindByCore<TCategory, T>(IDataSourceProvider provider, PropertyInfo property, object? value)
        where TCategory : IRecord where T : class, TCategory
    {
        var item = Expression.Parameter(typeof(T), "r");
        var equals = Expression.Equal(Expression.Property(item, property), Expression.Constant(value, property.PropertyType));
        var where = Expression.Lambda<Func<T, bool>>(equals, item);
        return [.. ((IDataSourceProvider<TCategory, Key>)provider).Find<T>(q => q.Where(where).ToList()).Cast<IRecord>()];
    }

    private static object? Convert(object? value, Type type)
    {
        if (value is null)
            return null;
        if (type.IsInstanceOfType(value))
            return value;
        var node = value as JsonNode ?? JsonSerializer.SerializeToNode(value, Json);
        return node.Deserialize(type, Json);
    }
}
