using System.ComponentModel.DataAnnotations;
using System.Globalization;
using System.Linq.Expressions;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using Ternary.Data;
using Ternary.Data.Query;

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
            // Not columns: what the data source keeps (a version), and what isn't mapped ([DbIgnore]: an external record's computed key).
            .Where(p => p.CanRead && p.CanWrite && p.GetIndexParameters().Length == 0 && !Stored.Contains(p.Name)
                && !p.IsDefined(typeof(System.ComponentModel.DataAnnotations.Schema.NotMappedAttribute), true))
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

    /// <summary>Its properties as a profile compares values with them (decision 39); a record's Id isn't one.</summary>
    public ProfileTarget ProfileTarget()
        => new(Name, [.. Properties.Where(p => p.Name != nameof(IRecord.Id)).Select(p => new ProfileTargetProperty(p.Name, p.Type, p.Required, p.MaxLength))]);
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
    /// <param name="dryRun">Whether it writes nothing (<see cref="DryRun"/>).</param>
    public static GearsModels Of(IServiceProvider services, IReadOnlyList<Type> categories, GearsDefinitions definitions, bool dryRun = false)
    {
        var library = categories.FirstOrDefault()?.Assembly;
        var shapes = library is null ? [] : definitions.Shapes
            .Select(s => library.GetTypes().FirstOrDefault(t => t.IsClass && t.Name == s.Name))
            .OfType<Type>();
        return new GearsModels(services, categories, shapes) { DryRun = dryRun };
    }

    /// <summary>Every model and shape.</summary>
    public IReadOnlyCollection<GearsModel> All => _models.Values;

    /// <summary>
    /// Whether it writes nothing (Execute step in the Studio): inserts get made-up keys, updates do
    /// nothing, and <see cref="Writes"/> counts what would have been written.
    /// </summary>
    public bool DryRun { get; init; }

    /// <summary>In a dry run, what would have been written: each model's inserts and updates.</summary>
    public IReadOnlyDictionary<string, (int Inserted, int Updated)> Writes
    {
        get { lock (_writes) return new Dictionary<string, (int, int)>(_writes); }
    }

    private readonly Dictionary<string, (int Inserted, int Updated)> _writes = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Told of each write that was made (not a dry run's): the model, whether it inserted, and the
    /// records, with their keys. The Gears server starts the workflows listening for it.
    /// </summary>
    public Action<GearsModel, bool, IReadOnlyList<IRecord>>? Written { get; set; }

    private IReadOnlyList<IRecord> Wrote(GearsModel model, bool inserted, IReadOnlyList<IRecord> records)
    {
        if (records.Count > 0)
            Written?.Invoke(model, inserted, records);
        return records;
    }

    private IReadOnlyList<IRecord> Pretend(GearsModel model, IEnumerable<IRecord> records, bool insert)
    {
        if (model.IsShape)
            throw new InvalidOperationException($"{model.Name} is a shape: it isn't stored.");
        List<IRecord> list = [.. records];
        if (insert)
            foreach (var record in list)
                record.Id = new Key(Guid.NewGuid());
        lock (_writes)
        {
            var (inserted, updated) = _writes.GetValueOrDefault(model.Name);
            _writes[model.Name] = insert ? (inserted + list.Count, updated) : (inserted, updated + list.Count);
        }
        return list;
    }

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

    /// <summary>
    /// What keeps <paramref name="values"/> from fitting <paramref name="model"/> (Trigger-Models-Plan
    /// step 9, a Manual or Page action trigger's run check): a required value missing or empty, a
    /// value its property's type can't hold, text longer than its property allows. Names match
    /// ignoring case; values the model hasn't are let be. A key given as text (a dataset's value)
    /// isn't checked here: the Import node reads it against the dataset. A relation's record (or
    /// list), as a page's data item includes it (Related-Records-Plan), is let be: it's the
    /// relation's key that's saved. None when it fits.
    /// </summary>
    public static IReadOnlyList<string> Misfits(GearsModel model, JsonObject values)
    {
        List<string> missing = [];
        List<string> wrong = [];
        foreach (var property in model.Properties.Where(p => p.Name != nameof(IRecord.Id)))
        {
            var value = values.FirstOrDefault(v => string.Equals(v.Key, property.Name, StringComparison.OrdinalIgnoreCase)).Value;
            if (value is null || value is JsonValue blank && blank.TryGetValue<string>(out var empty) && empty.Length == 0)
            {
                if (property.Required)
                    missing.Add(property.Name);
                continue;
            }
            if (IsRelation(property.Type))
            {
                if (value is not (JsonObject or JsonArray))
                    wrong.Add($"{property.Name} can't hold {Shorten(value.ToJsonString())}: it takes a {(typeof(IRecord).IsAssignableFrom(property.Type) ? "record" : "list of records")}");
                continue;
            }
            var isKey = property.Type == typeof(Key) || Nullable.GetUnderlyingType(property.Type) == typeof(Key);
            if (isKey && value is JsonValue keyText && keyText.TryGetValue<string>(out _))
                continue;
            try
            {
                var read = value.Deserialize(property.Type, Json);
                if (property.MaxLength is { } most && read is string text && text.Length > most)
                    wrong.Add($"{property.Name} is {text.Length} characters long, more than its {most}");
            }
            catch (Exception e) when (e is JsonException or NotSupportedException or InvalidOperationException)
            {
                wrong.Add($"{property.Name} can't hold {Shorten(value.ToJsonString())}: it takes {Standard.Correction.Describe(property.Type)}");
            }
        }
        return [.. missing.Count == 0 ? [] : new[] { $"{string.Join(", ", missing)} {(missing.Count == 1 ? "is" : "are")} required" }, .. wrong];
    }

    /// <summary>A relation's property: a record (<c>Client</c>) or a list of them (<c>Tasks</c>), which values don't set.</summary>
    public static bool IsRelation(Type type)
        => typeof(IRecord).IsAssignableFrom(type)
            || type != typeof(string) && type.IsGenericType && type.GetGenericArguments() is [var item] && typeof(IRecord).IsAssignableFrom(item)
                && typeof(System.Collections.IEnumerable).IsAssignableFrom(type);

    private static string Shorten(string json) => json.Length > 40 ? json[..39] + "…" : json;

    /// <summary>
    /// Sets <paramref name="values"/> on an instance of the model; the <c>Id</c> isn't set from them,
    /// nor a relation's record or list (a page's included one): its key sets it.
    /// </summary>
    /// <exception cref="JsonException">A value doesn't fit its property's type.</exception>
    public static void Set(GearsModel model, object instance, JsonObject values)
    {
        foreach (var (name, value) in values)
        {
            if (model.Property(name) is not { } property || property.Name == nameof(IRecord.Id) || IsRelation(property.Type))
                continue;
            try
            {
                // A record's key comes as its text (a relation's key, a dataset's, as filters and ToJson give it).
                if (value is JsonValue text && text.TryGetValue<string>(out var key) && (property.Type == typeof(Key) || Nullable.GetUnderlyingType(property.Type) == typeof(Key)))
                    property.Info.SetValue(instance, key.Length == 0 ? (property.Type == typeof(Key) ? default(Key) : null)
                        : Key.TryParse(key, out var parsed) ? parsed : throw new JsonException($"\"{key}\" isn't a record's key."));
                else
                    property.Info.SetValue(instance, value is null ? null : value.Deserialize(property.Type, Json));
            }
            catch (JsonException e)
            {
                throw new JsonException($"{model.Name}.{property.Name} can't hold {value?.ToJsonString()}: {e.Message}", e);
            }
        }
    }

    /// <summary>
    /// <paramref name="values"/> with each dataset key given by the dataset's value (a status's
    /// <c>Approved</c>, for <c>StatusId</c>) turned into its record's key, as filters take them
    /// (AI-Build-Quality-Plan step 1): matched by the data value, then the display value, in any case.
    /// A key given as a key stays; the same object when nothing changes. Without a database (a dry
    /// run) they stay as they are.
    /// </summary>
    /// <exception cref="JsonException">A value isn't one of its dataset's.</exception>
    public JsonObject WithDatasetKeys(GearsModel model, JsonObject values)
    {
        JsonObject? changed = null;
        foreach (var (name, value) in values.ToList())
        {
            if (value is not JsonValue given || !given.TryGetValue<string>(out var text) || string.IsNullOrWhiteSpace(text)
                || model.Property(name) is not { } property || property.Name == nameof(IRecord.Id) || !property.Name.EndsWith("Id", StringComparison.Ordinal)
                || (property.Type != typeof(Key) && Nullable.GetUnderlyingType(property.Type) != typeof(Key)) || Key.TryParse(text, out _))
                continue;
            // A dataset: the relation's class has a data value and a display value.
            if (model.Type.GetProperty(property.Name[..^2]) is not { } relation || Find(relation.PropertyType.Name) is not { } dataset
                || dataset.Property(Modeling.Datasets.ValueProperty) is not { } valueProperty || dataset.Property(Modeling.Datasets.DisplayProperty) is not { } displayProperty)
                continue;
            List<(string Key, string? Value, string? Display)> records;
            try
            {
                records = [.. Query(dataset).OfType<IRecord>().Select(r => (r.Id.ToString(), System.Convert.ToString(valueProperty.Info.GetValue(r), CultureInfo.InvariantCulture),
                    displayProperty.Info.GetValue(r)?.ToString()))];
            }
            catch (InvalidOperationException)
            {
                // No database to read (an Execute step's dry run).
                continue;
            }
            var wanted = text.Trim();
            var found = records.FirstOrDefault(r => string.Equals(r.Value, wanted, StringComparison.OrdinalIgnoreCase)).Key
                ?? records.FirstOrDefault(r => string.Equals(r.Display, wanted, StringComparison.OrdinalIgnoreCase)).Key
                ?? throw new JsonException($"{model.Name}.{property.Name}: \"{wanted}\" isn't one of {dataset.Name}'s values ({string.Join(", ", records.Select(r => r.Value))}).");
            changed ??= values.DeepClone().AsObject();
            changed[name] = found;
        }
        return changed ?? values;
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
    public IReadOnlyList<IRecord> Insert(GearsModel model, IEnumerable<IRecord> records)
        => DryRun ? Pretend(model, records, insert: true) : Wrote(model, true, [.. Provider(model).Insert(records)]);

    /// <summary>Updates records of the model.</summary>
    public IReadOnlyList<IRecord> Update(GearsModel model, IEnumerable<IRecord> records)
        => DryRun ? Pretend(model, records, insert: false) : Wrote(model, false, [.. Provider(model).Update(records)]);

    /// <summary>Deletes a record of the model by its key (a rollback's); false when there was none.</summary>
    /// <exception cref="InvalidOperationException">It's a dry run: nothing is deleted.</exception>
    public bool Delete(GearsModel model, Key id)
    {
        if (DryRun)
            throw new InvalidOperationException("A dry run deletes nothing.");
        if (Fetch(model, id) is null)
            return false;
        Provider(model).Delete(model.Type, id);
        return true;
    }

    /// <summary>A record of the model by its key; null when there's none.</summary>
    public IRecord? Fetch(GearsModel model, Key id)
    {
        try
        {
            return Provider(model).Fetch(model.Type, id);
        }
        catch (Exception e) when (e is KeyNotFoundException or RecordNotFoundException || e.InnerException is KeyNotFoundException or RecordNotFoundException)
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
        return (IReadOnlyList<IRecord>)Invoke(method, [Provider(model), info, Convert(value, info.PropertyType)])!;
    }

    private static IReadOnlyList<IRecord> FindByCore<TCategory, T>(IDataSourceProvider provider, PropertyInfo property, object? value)
        where TCategory : IRecord where T : class, TCategory
    {
        var item = Expression.Parameter(typeof(T), "r");
        var equals = Expression.Equal(Expression.Property(item, property), Expression.Constant(value, property.PropertyType));
        var where = Expression.Lambda<Func<T, bool>>(equals, item);
        return [.. ((IDataSourceProvider<TCategory, Key>)provider).Find<T>(q => q.Where(where).ToList()).Cast<IRecord>()];
    }

    /// <summary>
    /// The records of the model that <paramref name="filter"/> (the Query Builder's filters) matches,
    /// read a page at a time in a steady order (its key, or its first property), so a large table
    /// isn't held in memory at once.
    /// </summary>
    /// <exception cref="QueryException">The filter doesn't fit the model.</exception>
    public IEnumerable<object> Query(GearsModel model, FilterGroup? filter = null, int page = 1000)
    {
        var source = QuerySourceOf(model);
        // A steady order to page by: its key (a record's Id, or an external table's [Key] columns), else its first property.
        var keys = model.Properties.Where(p => p.Info.IsDefined(typeof(Ternary.Data.KeyAttribute), true)
            || p.Info.IsDefined(typeof(System.ComponentModel.DataAnnotations.KeyAttribute), true)).Select(p => p.Name).ToList();
        if (keys.Count == 0)
            keys = [model.Property(nameof(IRecord.Id))?.Name ?? model.Properties.FirstOrDefault()?.Name
                ?? throw new InvalidOperationException($"{model.Name} has no properties to read.")];
        var method = typeof(GearsModels).GetMethod(nameof(PageOf), BindingFlags.NonPublic | BindingFlags.Static)!
            .MakeGenericMethod(model.Category ?? throw new InvalidOperationException($"{model.Name} is a shape: it isn't stored."), model.Type);
        var provider = Provider(model);
        for (var skip = 0; ; skip += page)
        {
            var query = new QueryModel { Source = source.Name, Filter = filter, Sort = [.. keys.Select(k => new QuerySort(k))], Skip = skip, Take = page };
            var rows = (IReadOnlyList<object>)Invoke(method, [provider, query, source])!;
            foreach (var row in rows)
                yield return row;
            if (rows.Count < page)
                yield break;
        }
    }

    private static IReadOnlyList<object> PageOf<TCategory, T>(IDataSourceProvider provider, QueryModel query, QuerySource source)
        where TCategory : IRecord where T : class, TCategory
        => [.. ((IDataSourceProvider<TCategory, Key>)provider).Find<T>(q => LinqTranslator.Apply(q, query, source).ToList())];

    /// <summary>The model as the Query Builder's filters see it: a field per property, named as the property.</summary>
    public static QuerySource QuerySourceOf(GearsModel model)
        => new(model.Name, model.Name, [.. model.Properties
            .Select(p => (p, Type: FieldTypeOf(p.Type)))
            .Where(f => f.Type is not null)
            .Select(f => new QueryField(f.p.Name, f.p.Name, f.Type!.Value, !f.p.Required))]);

    private static QueryFieldType? FieldTypeOf(Type type)
    {
        var t = Nullable.GetUnderlyingType(type) ?? type;
        if (t == typeof(string)) return QueryFieldType.Text;
        if (t == typeof(Key)) return QueryFieldType.Key;
        if (t == typeof(int) || t == typeof(long) || t == typeof(short)) return QueryFieldType.Integer;
        if (t == typeof(decimal)) return QueryFieldType.Decimal;
        if (t == typeof(double) || t == typeof(float)) return QueryFieldType.Double;
        if (t == typeof(bool)) return QueryFieldType.Boolean;
        if (t == typeof(DateTime) || t == typeof(DateTimeOffset)) return QueryFieldType.DateTime;
        if (t == typeof(DateOnly)) return QueryFieldType.Date;
        if (t == typeof(TimeOnly)) return QueryFieldType.Time;
        if (t == typeof(Guid)) return QueryFieldType.Guid;
        return null;
    }

    /// <summary>Calls a generic helper, throwing what it threw (a filter that doesn't fit, a database's error) rather than reflection's wrapper.</summary>
    private static object? Invoke(MethodInfo method, object?[] arguments)
    {
        try
        {
            return method.Invoke(null, arguments);
        }
        catch (TargetInvocationException e) when (e.InnerException is not null)
        {
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Throw(e.InnerException);
            throw;
        }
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
