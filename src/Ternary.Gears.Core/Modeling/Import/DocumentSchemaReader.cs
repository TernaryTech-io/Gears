using System.Text.Json;
using MongoDB.Driver;
using Ternary.Data;
using Lite = LiteDB;
using Mongo = MongoDB.Bson;
using MongoDriver = MongoDB.Driver;

namespace Ternary.Gears.Modeling.Import;

/// <summary>
/// Reads a document database's collections into models by sampling their documents, for a
/// Database Data Source on MongoDB, LiteDB or Azure Cosmos DB (Database Data Sources, step 7). What
/// <see cref="DatabaseSchemaReader"/> does for tables, for collections (Cosmos DB's containers).
/// </summary>
/// <remarks>
/// <list type="bullet">
/// <item>A model per collection, keyed by its <c>_id</c>: an ObjectId is held as text (store type
/// <c>objectId</c>) and made on insert; text and numbers are the application's (LiteDB numbers a
/// whole-number one itself); a Guid is made on insert. Any other <c>_id</c> leaves it read-only.
/// Cosmos DB's documents are keyed by their <c>id</c>, always text and the application's.</item>
/// <item>A property per field, typed by the values sampled. A field of mixed types, or one models
/// don't hold, is left out with a warning; fields the model leaves out are kept on writes.</item>
/// <item>Documents promise no field is there, so properties are optional unless MongoDB's
/// <c>$jsonSchema</c> validator requires them; it also gives types and lengths.</item>
/// <item>A nested object is an embedded model (<see cref="RelationKind.EmbedsOne"/>), an array of
/// objects a list of one (<see cref="RelationKind.EmbedsMany"/>), and an array of values an
/// Array property.</item>
/// <item>Single-field indexes, nested ones too (Cosmos DB indexes every field: its unique keys);
/// Title Case labels.</item>
/// <item>Cosmos DB's documents are JSON: whole numbers are ints or longs, others doubles, and
/// text in ISO 8601 with a time is a date; its system fields (<c>_rid</c>, <c>_ts</c>, …) are left out.</item>
/// </list>
/// Nothing is written: a LiteDB file is opened read-only, and Cosmos DB is only queried.
/// </remarks>
public static partial class DocumentSchemaReader
{
    /// <summary>How many documents a MongoDB collection is sampled by (<c>$sample</c>), or a Cosmos DB container's first read.</summary>
    public const int SampleSize = 1000;

    /// <summary>How many documents of a LiteDB collection are read: a local file, read in order.</summary>
    public const int LiteDbScan = 10_000;

    /// <summary>How deep embedded models go; deeper objects are left out.</summary>
    public const int MaxDepth = 4;

    /// <summary>The collections (and MongoDB's views) of the database.</summary>
    /// <exception cref="GearsException">It couldn't be reached or read.</exception>
    public static IReadOnlyList<SchemaTable> Tables(DataSourceProvider provider, string connectionString)
        => Guard<IReadOnlyList<SchemaTable>>(provider, () =>
        {
            using var store = DocumentStore.Open(provider, connectionString);
            return [.. store.Collections()
                .Select(c => new SchemaTable(null, c.Name, c.View, Shape(store.Sample(c.Name, 50)).Order.Count, !c.View, null))
                .OrderBy(t => t.Name, StringComparer.OrdinalIgnoreCase)];
        });

    /// <summary>Models for the collections <paramref name="tables"/> names, named apart from <paramref name="taken"/>.</summary>
    /// <exception cref="GearsException">It couldn't be reached or read, or a collection isn't there.</exception>
    public static ModelParseResult Models(DataSourceProvider provider, string connectionString, IReadOnlyList<SchemaTableName> tables,
        IEnumerable<string>? taken = null)
    {
        if (tables.Count == 0)
            throw new GearsException(GearsError.Validation, "Choose the collections to read.");
        return Guard(provider, () =>
        {
            using var store = DocumentStore.Open(provider, connectionString);
            var collections = store.Collections();
            HashSet<string> names = new(taken ?? [], StringComparer.OrdinalIgnoreCase);
            List<string> warnings = [];
            List<RecordModel> models = [];
            foreach (var wanted in tables.DistinctBy(t => t.Name, StringComparer.OrdinalIgnoreCase))
            {
                var collection = collections.FirstOrDefault(c => string.Equals(c.Name, wanted.Name, StringComparison.OrdinalIgnoreCase))
                    ?? throw new GearsException(GearsError.Validation, $"The database has no collection {wanted.Name}.");
                models.AddRange(Read(store, provider, collection, Unique(ModelImport.ModelName(collection.Name, "Collection"), names), names, warnings));
            }
            return new ModelParseResult(models, warnings);
        });
    }

    /// <summary>
    /// Check again for a document database: its collections sampled again and compared with the
    /// models, as <see cref="DatabaseSchemaReader.Check"/> compares tables. A field the sample
    /// doesn't have is looked for in the whole collection before it's called missing, since a
    /// sample proves nothing gone.
    /// </summary>
    /// <exception cref="GearsException">The database couldn't be reached or read.</exception>
    public static SchemaCheckResult Check(DataSourceProvider provider, string connectionString, IReadOnlyList<RecordModel> models)
        => Guard(provider, () =>
        {
            using var store = DocumentStore.Open(provider, connectionString);
            var collections = store.Collections();
            List<ModelChange> changes = [];
            List<string> warnings = [];
            var result = models.Select(Copy).ToList();
            foreach (var model in result.Where(m => !m.Embedded).ToList())
            {
                var info = model.StoredName is { } stored ? collections.FirstOrDefault(c => string.Equals(c.Name, stored, StringComparison.Ordinal)) : null;
                if (info is null)
                {
                    if (model.Missing)
                        warnings.Add($"{model.Name}: its collection {model.StoredName ?? model.Name} is still missing. Remove the model once nothing uses it.");
                    else
                        changes.Add(new(ChangeRisk.Risky, model.Name,
                            $"Its collection {model.StoredName ?? model.Name} isn't in the database any more. The model is kept, marked missing, and isn't read; pages and the API that use it need a look, then remove it."));
                    model.Missing = true;
                    continue;
                }
                if (model.Missing)
                {
                    model.Missing = false;
                    changes.Add(new(ChangeRisk.Safe, model.Name, $"Its collection {info.Name} is back."));
                }
                // Read under names of its own; what's adopted is renamed apart from the models.
                HashSet<string> freshNames = new(StringComparer.OrdinalIgnoreCase);
                List<string> read = [];
                var fresh = Read(store, provider, info, model.Name, freshNames, read).ToDictionary(m => m.Name, StringComparer.Ordinal);
                warnings.AddRange(read);
                var context = new CheckContext(store, info.Name, result, fresh, changes, warnings);
                context.MergeModel(model, fresh[model.Name], "");
            }
            return new SchemaCheckResult(result, changes, warnings);
        });

    // ---- Check again ----

    private sealed record CheckContext(DocumentStore Store, string Collection, List<RecordModel> Result, Dictionary<string, RecordModel> Fresh,
        List<ModelChange> Changes, List<string> Warnings)
    {
        /// <summary>Merges a model with its fresh read at <paramref name="path"/> (<c>ship_to.</c>), then the models it embeds.</summary>
        public void MergeModel(RecordModel model, RecordModel fresh, string path)
        {
            // A field the sample missed but the collection has is unchanged, not gone.
            foreach (var property in model.Properties.Where(p => p.StoredName is not null
                && !fresh.Properties.Any(f => string.Equals(f.StoredName, p.StoredName, StringComparison.Ordinal))))
                if (Store.Exists(Collection, path + property.StoredName))
                    fresh.Properties.Add(CopyOf(property));
            DatabaseSchemaReader.Merge(model, fresh, path.Length == 0 ? Collection : $"{Collection}.{path.TrimEnd('.')}", Changes, Warnings, "field");

            foreach (var relation in model.Relations.Where(r => r.Embeds).ToList())
            {
                var at = path + relation.StoredName;
                var now = fresh.Relations.FirstOrDefault(r => r.Embeds && string.Equals(r.StoredName, relation.StoredName, StringComparison.Ordinal));
                if (now is null)
                {
                    if (Store.Exists(Collection, at))
                        continue;
                    if (relation.Missing)
                        Warnings.Add($"{model.Name}.{relation.Name}: the field {at} is still missing. Remove the relation once nothing uses it.");
                    else
                        Changes.Add(new(ChangeRisk.Risky, $"{model.Name}.{relation.Name}",
                            $"The field {at} isn't in {Collection} any more. The relation is kept, marked missing, and isn't read or written; pages that use it need a look, then remove it."));
                    relation.Missing = true;
                    continue;
                }
                if (relation.Missing)
                {
                    relation.Missing = false;
                    Changes.Add(new(ChangeRisk.Safe, $"{model.Name}.{relation.Name}", $"The field {at} is back."));
                }
                if (relation.Kind != now.Kind)
                {
                    Changes.Add(new(ChangeRisk.Risky, $"{model.Name}.{relation.Name}",
                        now.Kind == RelationKind.EmbedsMany ? $"The field {at} is now a list of {relation.Target}." : $"The field {at} is now one {relation.Target}, not a list."));
                    relation.Kind = now.Kind;
                }
                if (Result.FirstOrDefault(m => m.Name == relation.Target && m.Embedded) is { } target && Fresh.TryGetValue(now.Target, out var freshTarget))
                    MergeModel(target, freshTarget, at + ".");
            }
            foreach (var added in fresh.Relations.Where(r => r.Embeds
                && !model.Relations.Any(m => m.Embeds && string.Equals(m.StoredName, r.StoredName, StringComparison.Ordinal))))
            {
                added.Target = Adopt(added.Target);
                added.Name = DatabaseSchemaReader.Unique(added.Name, model);
                added.Position = model.Properties.Count + model.Relations.Count;
                model.Relations.Add(added);
                Changes.Add(new(ChangeRisk.Safe, $"{model.Name}.{added.Name}", $"New field {path}{added.StoredName}, embedding {added.Target}."));
            }
        }

        /// <summary>Adds a freshly read embedded model (and those it embeds) to the result, named apart from its models.</summary>
        private string Adopt(string freshName)
        {
            var model = CopyOf(Fresh[freshName]);
            var name = freshName;
            for (var n = 2; Result.Any(m => string.Equals(m.Name, name, StringComparison.OrdinalIgnoreCase)); n++)
                name = $"{freshName}{n}";
            model.Name = name;
            model.Source = Result.FirstOrDefault(m => !m.Embedded)?.Source;
            Result.Add(model);
            foreach (var relation in model.Relations.Where(r => r.Embeds))
                relation.Target = Adopt(relation.Target);
            return name;
        }
    }

    // ---- Reading ----

    /// <summary>A collection's model, then the models it embeds.</summary>
    private static IEnumerable<RecordModel> Read(DocumentStore store, DataSourceProvider provider, CollectionInfo collection, string name,
        HashSet<string> names, List<string> warnings)
    {
        names.Add(name);
        if (store.Warning(collection.Name, name) is { } warning)
            warnings.Add(warning);
        var builder = new ModelBuilder(provider, names, warnings, store.Indexes(collection.Name));
        var model = builder.Collection(collection, name, Shape(store.Sample(collection.Name, provider == DataSourceProvider.LiteDb ? LiteDbScan : SampleSize)));
        if (collection.Validator is { } validator)
            Validate(model, builder.Embedded, validator, warnings);
        return [model, .. builder.Embedded];
    }

    /// <summary>The fields of documents, in the order first met, with what each held.</summary>
    private sealed class Fields
    {
        public int Documents { get; private set; }
        public List<string> Order { get; } = [];
        public Dictionary<string, Field> ByName { get; } = new(StringComparer.Ordinal);

        public void Add(Node.Document document)
        {
            Documents++;
            foreach (var (name, value) in document.Fields)
            {
                if (!ByName.TryGetValue(name, out var field))
                {
                    ByName[name] = field = new Field();
                    Order.Add(name);
                }
                field.Add(value);
            }
        }
    }

    /// <summary>What one field held across documents.</summary>
    private sealed class Field
    {
        public HashSet<string> Kinds { get; } = new(StringComparer.Ordinal);
        public Fields? Nested { get; private set; }
        public HashSet<string> ItemKinds { get; } = new(StringComparer.Ordinal);
        public Fields? Items { get; private set; }

        public void Add(Node value)
        {
            switch (value)
            {
                case Node.Document document:
                    Kinds.Add("object");
                    (Nested ??= new Fields()).Add(document);
                    break;
                case Node.Array array:
                    Kinds.Add("array");
                    foreach (var item in array.Items)
                        if (item is Node.Document element)
                        {
                            ItemKinds.Add("object");
                            (Items ??= new Fields()).Add(element);
                        }
                        else
                            ItemKinds.Add(item is Node.Array ? "array" : ((Node.Value)item).Kind);
                    break;
                case Node.Value scalar:
                    Kinds.Add(scalar.Kind);
                    break;
            }
        }
    }

    private static Fields Shape(IEnumerable<Node.Document> documents)
    {
        var fields = new Fields();
        foreach (var document in documents)
            fields.Add(document);
        return fields;
    }

    /// <summary>Makes a collection's model, and the embedded models of its nested objects.</summary>
    private sealed class ModelBuilder(DataSourceProvider provider, HashSet<string> names, List<string> warnings, IReadOnlyList<(string Path, bool Unique)> indexes)
    {
        public List<RecordModel> Embedded { get; } = [];

        public RecordModel Collection(CollectionInfo collection, string name, Fields fields)
        {
            var model = new RecordModel { Name = name, StoredName = collection.Name, View = collection.View };
            HashSet<string> taken = new(StringComparer.OrdinalIgnoreCase) { name };
            if (collection.View)
                warnings.Add($"{name} reads the view {collection.Name}: it's read-only.");
            else if (!fields.ByName.ContainsKey(ExternalDataSources.DocumentKey(provider)))
            {
                // Every Cosmos DB document has an id, and it's text.
                if (provider == DataSourceProvider.Cosmos)
                    Key(model, ["string"], taken);
                else
                    warnings.Add($"{name}: {collection.Name} has no documents to read its key from, so its model is read-only. Read it again once it has some.");
            }
            Fill(model, fields, "", 0, taken, key: !collection.View);
            return model;
        }

        private void Fill(RecordModel model, Fields fields, string path, int depth, HashSet<string> taken, bool key)
        {
            for (var i = 0; i < fields.Order.Count; i++)
            {
                var stored = fields.Order[i];
                var field = fields.ByName[stored];
                var at = path + stored;
                var kinds = field.Kinds.Where(k => k != "null").ToHashSet(StringComparer.Ordinal);
                if (key && stored == ExternalDataSources.DocumentKey(provider))
                {
                    Key(model, kinds, taken);
                    continue;
                }
                var position = model.Properties.Count + model.Relations.Count;
                if (kinds.SetEquals(["object"]) || (kinds.SetEquals(["array"]) && field.ItemKinds.Count > 0 && field.ItemKinds.Where(k => k != "null").All(k => k == "object")))
                {
                    var many = kinds.Contains("array");
                    var nested = many ? field.Items : field.Nested;
                    if (nested is null)
                        continue;
                    if (depth >= MaxDepth)
                    {
                        warnings.Add($"{model.Name}: {at} is nested too deep, so it's left out.");
                        continue;
                    }
                    var part = ModelImport.IdentifierName(stored) ?? "Part";
                    var target = Unique(model.Name + (many ? ModelImport.Singular(part) : part), names);
                    var embedded = new RecordModel { Name = target, Embedded = true };
                    Fill(embedded, nested, at + ".", depth + 1, new(StringComparer.OrdinalIgnoreCase) { target }, key: false);
                    Embedded.Add(embedded);
                    model.Relations.Add(new RelationModel
                    {
                        Name = DatabaseSchemaReader.PropertyName(stored, i, model.Name, taken, warnings),
                        Kind = many ? RelationKind.EmbedsMany : RelationKind.EmbedsOne, Target = target, StoredName = stored,
                        InverseRelation = InverseKind.SingleSided, Position = position
                    });
                    continue;
                }
                PropertyModel? property;
                if (kinds.SetEquals(["array"]))
                    property = List(model.Name, at, field);
                else if (TypeOf(kinds) is { } type)
                    property = new PropertyModel { Type = type.Type, StoreType = type.Store };
                else
                {
                    warnings.Add(kinds.Count == 0
                        ? $"{model.Name}: {at} is empty in every document read, so its type isn't known; it's left out."
                        : $"{model.Name}: {at} holds {string.Join(" and ", kinds.Order(StringComparer.Ordinal))}, not one type models hold, so it's left out (writes keep it).");
                    property = null;
                }
                if (property is null)
                    continue;
                property.Name = DatabaseSchemaReader.PropertyName(stored, i, model.Name, taken, warnings);
                property.StoredName = stored;
                property.Nullable = !property.Array;
                property.Label = ModelImport.Label(stored, property.Name);
                property.Position = position;
                if (indexes.FirstOrDefault(x => x.Path == at) is { Path: not null } index)
                    (property.Indexed, property.Unique) = (true, index.Unique);
                model.Properties.Add(property);
            }
        }

        /// <summary>The document's <c>_id</c> (Cosmos DB's <c>id</c>) as the model's key, or none (read-only) when it isn't one value.</summary>
        private void Key(RecordModel model, HashSet<string> kinds, HashSet<string> taken)
        {
            var field = ExternalDataSources.DocumentKey(provider);
            // Cosmos DB's id is always text; dates are text that looks like one.
            var type = provider == DataSourceProvider.Cosmos ? (PropertyType.String, "string") : TypeOf(kinds);
            if (type is null || type.Value.Type is not (PropertyType.String or PropertyType.Int or PropertyType.Long or PropertyType.Guid))
            {
                warnings.Add($"{model.Name}: its documents' {field} is {(kinds.Count == 0 ? "empty" : string.Join(" and ", kinds.Order(StringComparer.Ordinal)))}, not one value, so the model has no key and is read-only.");
                return;
            }
            var name = $"{model.Name}Id";
            for (var n = 2; !taken.Add(name); n++)
                name = $"{model.Name}Id{n}";
            var objectId = type.Value.Store == ExternalDataSources.ObjectIdStoreType;
            model.Properties.Add(new PropertyModel
            {
                Name = name, StoredName = field, StoreType = type.Value.Store, Type = type.Value.Type, Key = 0, Label = ModelImport.Label(name, name),
                Position = model.Properties.Count + model.Relations.Count,
                // An ObjectId or a Guid is made on insert, and LiteDB numbers a whole number; MongoDB makes no numbers, and Cosmos DB no ids.
                Generated = objectId || (type.Value.Type == PropertyType.Guid && provider != DataSourceProvider.Cosmos)
                    || (provider == DataSourceProvider.LiteDb && type.Value.Type is PropertyType.Int or PropertyType.Long)
                    ? KeyGenerated.Database : KeyGenerated.None
            });
        }

        /// <summary>An array of values as an Array property: its items' type.</summary>
        private PropertyModel? List(string model, string at, Field field)
        {
            var items = field.ItemKinds.Where(k => k != "null").ToHashSet(StringComparer.Ordinal);
            if (items.Count == 0)
                return new PropertyModel { Type = PropertyType.String, Array = true, StoreType = "array" };
            if (TypeOf(items) is { } type && type.Store != ExternalDataSources.ObjectIdStoreType)
                return new PropertyModel { Type = type.Type, Array = true, StoreType = $"array<{type.Store}>" };
            warnings.Add($"{model}: {at} is a list of {string.Join(" and ", items.Order(StringComparer.Ordinal))}, which isn't one type models hold, so it's left out (writes keep it).");
            return null;
        }
    }

    /// <summary>The model type a field's kinds of value make (whole numbers widen to longs, then doubles or decimals), and its store type.</summary>
    private static (PropertyType Type, string Store)? TypeOf(IReadOnlySet<string> kinds)
    {
        if (kinds.Count == 0)
            return null;
        bool Only(params string[] allowed) => kinds.All(allowed.Contains);
        if (Only("int"))
            return (PropertyType.Int, "int");
        if (Only("int", "long"))
            return (PropertyType.Long, "long");
        if (Only("int", "long", "double"))
            return (PropertyType.Double, "double");
        if (Only("int", "long", "decimal"))
            return (PropertyType.Decimal, "decimal");
        if (kinds.Count != 1)
            return null;
        return kinds.Single() switch
        {
            "string" => (PropertyType.String, "string"),
            "bool" => (PropertyType.Bool, "bool"),
            "date" => (PropertyType.DateTime, "date"),
            "objectId" => (PropertyType.String, ExternalDataSources.ObjectIdStoreType),
            "guid" => (PropertyType.Guid, "uuid"),
            _ => null
        };
    }

    /// <summary>
    /// MongoDB's <c>$jsonSchema</c> validator: what it requires isn't optional (text it requires
    /// isn't empty), its lengths are kept, and its types decide where the sample didn't.
    /// </summary>
    private static void Validate(RecordModel model, IReadOnlyList<RecordModel> embedded, JsonElement schema, List<string> warnings)
    {
        if (schema.ValueKind != JsonValueKind.Object || !schema.TryGetProperty("properties", out var properties) || properties.ValueKind != JsonValueKind.Object)
            return;
        var required = schema.TryGetProperty("required", out var list) && list.ValueKind == JsonValueKind.Array
            ? list.EnumerateArray().Select(e => e.GetString()).OfType<string>().ToHashSet(StringComparer.Ordinal)
            : [];
        foreach (var declared in properties.EnumerateObject())
        {
            var kinds = BsonTypes(declared.Value);
            var nullable = kinds.Remove("null");
            var property = model.Properties.FirstOrDefault(p => p.StoredName == declared.Name);
            if (property is null && model.Relations.FirstOrDefault(r => r.Embeds && r.StoredName == declared.Name) is { } relation)
            {
                if (embedded.FirstOrDefault(m => m.Name == relation.Target) is { } part)
                    Validate(part, embedded, relation.Kind == RelationKind.EmbedsMany && declared.Value.TryGetProperty("items", out var items) ? items : declared.Value, warnings);
                continue;
            }
            if (property is null)
            {
                // Declared but not in the documents read: its type is the validator's.
                if (TypeOf(kinds) is not { } type || declared.Name == "_id")
                    continue;
                var taken = new HashSet<string>(model.Properties.Select(p => p.Name).Concat(model.Relations.Select(r => r.Name)), StringComparer.OrdinalIgnoreCase) { model.Name };
                property = new PropertyModel
                {
                    Type = type.Type, StoreType = type.Store, StoredName = declared.Name, Nullable = true,
                    Name = DatabaseSchemaReader.PropertyName(declared.Name, model.Properties.Count, model.Name, taken, warnings),
                    Position = model.Properties.Count + model.Relations.Count
                };
                property.Label = ModelImport.Label(declared.Name, property.Name);
                model.Properties.Add(property);
            }
            if (property.Key is not null)
                continue;
            if (required.Contains(declared.Name) && !nullable)
            {
                property.Nullable = false;
                property.Required = property.Type == PropertyType.String && !property.Array;
            }
            if (property.Type == PropertyType.String && declared.Value.TryGetProperty("maxLength", out var max) && max.TryGetInt32(out var length))
                property.MaxLength = length;
        }
    }

    /// <summary>A <c>$jsonSchema</c> property's <c>bsonType</c>s as the kinds sampling names.</summary>
    private static HashSet<string> BsonTypes(JsonElement declared)
    {
        HashSet<string> kinds = new(StringComparer.Ordinal);
        if (!declared.TryGetProperty("bsonType", out var types))
            return kinds;
        foreach (var type in types.ValueKind == JsonValueKind.Array ? [.. types.EnumerateArray()] : new[] { types })
            if (type.GetString() is { } name)
                kinds.Add(name switch { "binData" => "binary", "number" => "double", _ => name });
        return kinds;
    }

    // ---- The stores ----

    /// <summary>A value read from a document: an object, an array, or a scalar of a kind (<c>int</c>, <c>objectId</c>, …).</summary>
    private abstract record Node
    {
        public sealed record Document(IReadOnlyList<(string Name, Node Value)> Fields) : Node;
        public sealed record Array(IReadOnlyList<Node> Items) : Node;
        public sealed record Value(string Kind) : Node;
    }

    /// <summary>A collection: its name, whether it's a view, and MongoDB's <c>$jsonSchema</c> validator.</summary>
    private sealed record CollectionInfo(string Name, bool View, JsonElement? Validator);

    /// <summary>A document database, read only.</summary>
    private abstract class DocumentStore : IDisposable
    {
        public static DocumentStore Open(DataSourceProvider provider, string connectionString)
        {
            if (string.IsNullOrWhiteSpace(connectionString))
                throw new GearsException(GearsError.Validation, "There's no connection string to read the database with.");
            return provider switch
            {
                DataSourceProvider.MongoDb => new MongoStore(connectionString),
                DataSourceProvider.LiteDb => new LiteStore(connectionString),
                DataSourceProvider.Cosmos => new CosmosStore(connectionString),
                _ => throw new GearsException(GearsError.Validation, $"{ExternalDataSources.ProviderName(provider)} isn't a document database.")
            };
        }

        public abstract IReadOnlyList<CollectionInfo> Collections();
        public abstract IEnumerable<Node.Document> Sample(string collection, int size);
        public abstract IReadOnlyList<(string Path, bool Unique)> Indexes(string collection);
        /// <summary>Whether any document of the collection has a value at <paramref name="path"/> (<c>ship_to.zip</c>, through arrays too).</summary>
        public abstract bool Exists(string collection, string path);
        /// <summary>What to know about reading the collection as <paramref name="model"/>, or <see langword="null"/>.</summary>
        public virtual string? Warning(string collection, string model) => null;
        public virtual void Dispose() { }
    }

    private sealed class MongoStore : DocumentStore
    {
        private readonly MongoDriver.IMongoDatabase database;

        public MongoStore(string connectionString)
        {
            var url = MongoDriver.MongoUrl.Create(connectionString);
            if (string.IsNullOrEmpty(url.DatabaseName))
                throw new GearsException(GearsError.Validation, "The MongoDB connection string doesn't name a database (mongodb://…/crm).");
            var settings = MongoDriver.MongoClientSettings.FromUrl(url);
            settings.ServerSelectionTimeout = TimeSpan.FromSeconds(15);
            database = new MongoDriver.MongoClient(settings).GetDatabase(url.DatabaseName);
        }

        public override IReadOnlyList<CollectionInfo> Collections()
            => [.. database.ListCollections().ToList()
                .Where(c => !c["name"].AsString.StartsWith("system.", StringComparison.Ordinal) && c.GetValue("type", "collection").AsString is "collection" or "view")
                .Select(c => new CollectionInfo(c["name"].AsString, c.GetValue("type", "collection").AsString == "view", Validator(c)))];

        private static JsonElement? Validator(Mongo.BsonDocument collection)
            => collection.TryGetValue("options", out var options) && options.IsBsonDocument
                && options.AsBsonDocument.TryGetValue("validator", out var validator) && validator.IsBsonDocument
                && validator.AsBsonDocument.TryGetValue("$jsonSchema", out var schema) && schema.IsBsonDocument
                ? JsonDocument.Parse(Mongo.BsonExtensionMethods.ToJson(schema.AsBsonDocument, new Mongo.IO.JsonWriterSettings { OutputMode = Mongo.IO.JsonOutputMode.RelaxedExtendedJson })).RootElement.Clone()
                : null;

        // A random sample, in _id order, so fields (and models) come in the same order each read.
        public override IEnumerable<Node.Document> Sample(string collection, int size)
            => database.GetCollection<Mongo.BsonDocument>(collection).Aggregate().Sample(size).Sort(new Mongo.BsonDocument("_id", 1)).ToList()
                .Select(d => (Node.Document)ToNode(d));

        public override IReadOnlyList<(string Path, bool Unique)> Indexes(string collection)
            => [.. database.GetCollection<Mongo.BsonDocument>(collection).Indexes.List().ToList()
                .Where(i => i["key"].AsBsonDocument.ElementCount == 1 && i["key"].AsBsonDocument.GetElement(0).Name != "_id")
                .Select(i => (i["key"].AsBsonDocument.GetElement(0).Name, i.GetValue("unique", false).ToBoolean()))];

        public override bool Exists(string collection, string path)
            => database.GetCollection<Mongo.BsonDocument>(collection)
                .CountDocuments(new Mongo.BsonDocument(path, new Mongo.BsonDocument("$exists", true)), new MongoDriver.CountOptions { Limit = 1 }) > 0;

        private static Node ToNode(Mongo.BsonValue value) => value switch
        {
            Mongo.BsonDocument document => new Node.Document([.. document.Select(e => (e.Name, ToNode(e.Value)))]),
            Mongo.BsonArray array => new Node.Array([.. array.Select(ToNode)]),
            Mongo.BsonNull or Mongo.BsonUndefined => new Node.Value("null"),
            Mongo.BsonObjectId => new Node.Value("objectId"),
            Mongo.BsonString => new Node.Value("string"),
            Mongo.BsonInt32 => new Node.Value("int"),
            Mongo.BsonInt64 => new Node.Value("long"),
            Mongo.BsonDouble => new Node.Value("double"),
            Mongo.BsonDecimal128 => new Node.Value("decimal"),
            Mongo.BsonBoolean => new Node.Value("bool"),
            Mongo.BsonDateTime => new Node.Value("date"),
            Mongo.BsonBinaryData { SubType: Mongo.BsonBinarySubType.UuidStandard or Mongo.BsonBinarySubType.UuidLegacy } => new Node.Value("guid"),
            Mongo.BsonBinaryData => new Node.Value("binary"),
            _ => new Node.Value(value.BsonType.ToString())
        };
    }

    private sealed class LiteStore : DocumentStore
    {
        private readonly Lite.LiteDatabase database;

        public LiteStore(string connectionString)
        {
            // Read only, and shared with the application that owns the file.
            var connection = new Lite.ConnectionString(connectionString) { ReadOnly = true };
            if (!connectionString.Contains("Connection=", StringComparison.OrdinalIgnoreCase))
                connection.Connection = Lite.ConnectionType.Shared;
            if (!File.Exists(connection.Filename))
                throw new GearsException(GearsError.Validation, $"There's no LiteDB file at {connection.Filename}.");
            database = new Lite.LiteDatabase(connection);
        }

        public override IReadOnlyList<CollectionInfo> Collections()
            => [.. database.GetCollectionNames().Where(n => !n.StartsWith('$')).Select(n => new CollectionInfo(n, false, null))];

        public override IEnumerable<Node.Document> Sample(string collection, int size)
            => database.GetCollection(collection).FindAll().Take(size).Select(d => (Node.Document)ToNode(d)).ToList();

        public override IReadOnlyList<(string Path, bool Unique)> Indexes(string collection)
        {
            List<(string, bool)> indexes = [];
            using var reader = database.Execute("SELECT $ FROM $indexes");
            while (reader.Read())
            {
                var index = reader.Current.AsDocument;
                if (index["collection"].AsString != collection || index["name"].AsString == "_id")
                    continue;
                // A field's index is "$.city" or "$.ship_to.city"; an array's items "$.lines[*].sku".
                var expression = index["expression"].AsString;
                if (System.Text.RegularExpressions.Regex.Match(expression, @"^\$\.([A-Za-z0-9_\.\[\]\*]+)$") is { Success: true } path)
                    indexes.Add((path.Groups[1].Value.Replace("[*]", ""), index["unique"].AsBoolean));
            }
            return indexes;
        }

        public override bool Exists(string collection, string path)
        {
            var parts = path.Split('.');
            return database.GetCollection(collection).FindAll().Any(d => Has(d, parts, 0));
        }

        private static bool Has(Lite.BsonValue value, string[] parts, int at)
        {
            if (at == parts.Length)
                return !value.IsNull;
            if (value.IsArray)
                return value.AsArray.Any(item => Has(item, parts, at));
            return value.IsDocument && value.AsDocument.TryGetValue(parts[at], out var next) && Has(next, parts, at + 1);
        }

        private static Node ToNode(Lite.BsonValue value)
        {
            if (value.IsDocument)
                return new Node.Document([.. value.AsDocument.Select(e => (e.Key, ToNode(e.Value)))]);
            if (value.IsArray)
                return new Node.Array([.. value.AsArray.Select(ToNode)]);
            return new Node.Value(value.Type switch
            {
                Lite.BsonType.Null => "null",
                Lite.BsonType.ObjectId => "objectId",
                Lite.BsonType.String => "string",
                Lite.BsonType.Int32 => "int",
                Lite.BsonType.Int64 => "long",
                Lite.BsonType.Double => "double",
                Lite.BsonType.Decimal => "decimal",
                Lite.BsonType.Boolean => "bool",
                Lite.BsonType.DateTime => "date",
                Lite.BsonType.Guid => "guid",
                Lite.BsonType.Binary => "binary",
                var other => other.ToString()
            });
        }

        public override void Dispose() => database.Dispose();
    }

    private sealed class CosmosStore : DocumentStore
    {
        /// <summary>Cosmos DB's own fields on every document.</summary>
        private static readonly HashSet<string> SystemFields = new(StringComparer.Ordinal) { "_rid", "_self", "_etag", "_attachments", "_ts", "_lsn" };

        private readonly Microsoft.Azure.Cosmos.CosmosClient client;
        private readonly Microsoft.Azure.Cosmos.Database database;
        private readonly Dictionary<string, Microsoft.Azure.Cosmos.ContainerProperties> properties = new(StringComparer.Ordinal);

        public CosmosStore(string connectionString)
        {
            var connection = Data.CosmosConnection.Parse(connectionString);
            client = connection.Open();
            database = connection.DatabaseOn(client);
        }

        public override IReadOnlyList<CollectionInfo> Collections()
        {
            List<CollectionInfo> found = [];
            using var iterator = database.GetContainerQueryIterator<Microsoft.Azure.Cosmos.ContainerProperties>();
            while (iterator.HasMoreResults)
                foreach (var container in Data.CosmosConnection.Wait(iterator.ReadNextAsync()))
                {
                    properties[container.Id] = container;
                    found.Add(new CollectionInfo(container.Id, false, null));
                }
            return found;
        }

        public override IEnumerable<Node.Document> Sample(string collection, int size)
            => Data.CosmosConnection.Query(database.GetContainer(collection), new($"SELECT TOP {size} * FROM c"))
                .Select(d => (Node.Document)ToNode(d, top: true)).ToList();

        // Cosmos DB indexes every field; its unique keys are what's unique.
        public override IReadOnlyList<(string Path, bool Unique)> Indexes(string collection)
            => [.. (Properties(collection)?.UniqueKeyPolicy?.UniqueKeys ?? [])
                .Where(k => k.Paths.Count == 1)
                .Select(k => (k.Paths[0].Trim('/').Replace('/', '.'), true))];

        public override bool Exists(string collection, string path)
        {
            // Documents with the first field, then the rest of the path through their objects and arrays.
            var parts = path.Split('.');
            var first = Data.CosmosConnection.Path(parts[0]);
            return Data.CosmosConnection.Query(database.GetContainer(collection), new($"SELECT VALUE {first} FROM c WHERE IS_DEFINED({first})"))
                .Any(value => Has(value, parts, 1));
        }

        public override string? Warning(string collection, string model)
        {
            var paths = Properties(collection)?.PartitionKeyPaths ?? [];
            return paths is ["/id"] or []
                ? null
                : $"{model}: {collection} is partitioned on {string.Join(", ", paths)}, not /id. Gears reads it, but the app finds and saves a record by its id as its partition key, so it can't fetch or save one by key.";
        }

        private Microsoft.Azure.Cosmos.ContainerProperties? Properties(string collection)
        {
            if (!properties.TryGetValue(collection, out var found))
                properties[collection] = found = Data.CosmosConnection.Wait(database.GetContainer(collection).ReadContainerAsync()).Resource;
            return found;
        }

        private static bool Has(JsonElement value, string[] parts, int at)
        {
            if (at == parts.Length)
                return value.ValueKind is not (JsonValueKind.Null or JsonValueKind.Undefined);
            if (value.ValueKind == JsonValueKind.Array)
                return value.EnumerateArray().Any(item => Has(item, parts, at));
            return value.ValueKind == JsonValueKind.Object && value.TryGetProperty(parts[at], out var next) && Has(next, parts, at + 1);
        }

        private static Node ToNode(JsonElement value, bool top = false) => value.ValueKind switch
        {
            JsonValueKind.Object => new Node.Document([.. value.EnumerateObject()
                .Where(p => !top || !SystemFields.Contains(p.Name))
                .Select(p => (p.Name, ToNode(p.Value)))]),
            JsonValueKind.Array => new Node.Array([.. value.EnumerateArray().Select(item => ToNode(item))]),
            JsonValueKind.String => new Node.Value(DateText().IsMatch(value.GetString()!) ? "date" : "string"),
            JsonValueKind.Number => new Node.Value(value.TryGetInt32(out _) ? "int" : value.TryGetInt64(out _) ? "long" : "double"),
            JsonValueKind.True or JsonValueKind.False => new Node.Value("bool"),
            _ => new Node.Value("null")
        };

        public override void Dispose() => client.Dispose();
    }

    /// <summary>ISO 8601 text with a time, as Cosmos DB's documents hold dates: <c>2026-11-26T10:00:00.0000000Z</c>.</summary>
    [System.Text.RegularExpressions.GeneratedRegex(@"^\d{4}-\d{2}-\d{2}T\d{2}:\d{2}(:\d{2}(\.\d{1,7})?)?(Z|[+-]\d{2}:\d{2})?$")]
    private static partial System.Text.RegularExpressions.Regex DateText();

    // ---- Helpers ----

    private static T Guard<T>(DataSourceProvider provider, Func<T> read)
    {
        try
        {
            return read();
        }
        catch (Microsoft.Azure.Cosmos.CosmosException e)
        {
            throw new GearsException(GearsError.Validation, $"{ExternalDataSources.ProviderName(provider)}: {Data.CosmosConnection.Describe(e)}", e);
        }
        catch (Exception e) when (e is MongoDriver.MongoException or Mongo.BsonException or Lite.LiteException or TimeoutException
            or FormatException or ArgumentException or InvalidOperationException or IOException or UnauthorizedAccessException or HttpRequestException)
        {
            throw new GearsException(GearsError.Validation, $"{ExternalDataSources.ProviderName(provider)}: {e.GetBaseException().Message}", e);
        }
    }

    private static string Unique(string name, HashSet<string> taken)
    {
        var unique = name;
        for (var n = 2; !taken.Add(unique); n++)
            unique = $"{name}{n}";
        return unique;
    }

    private static readonly JsonSerializerOptions CopyJson = new(JsonSerializerDefaults.Web);

    private static RecordModel Copy(RecordModel model) => JsonSerializer.Deserialize<RecordModel>(JsonSerializer.Serialize(model, CopyJson), CopyJson)!;

    private static RecordModel CopyOf(RecordModel model) => Copy(model);

    private static PropertyModel CopyOf(PropertyModel property) => JsonSerializer.Deserialize<PropertyModel>(JsonSerializer.Serialize(property, CopyJson), CopyJson)!;
}
