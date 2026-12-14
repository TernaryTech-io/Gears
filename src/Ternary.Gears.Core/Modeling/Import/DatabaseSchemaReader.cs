using Microsoft.EntityFrameworkCore.Design;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Scaffolding;
using Microsoft.EntityFrameworkCore.Scaffolding.Metadata;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.DependencyInjection;
using Ternary.Data;

namespace Ternary.Gears.Modeling.Import;

/// <summary>A table or view of a database, for picking which become models.</summary>
/// <param name="Schema">Its schema; <see langword="null"/> where the database has none (SQLite).</param>
/// <param name="Name">Its name in the database.</param>
/// <param name="View">Whether it's a view.</param>
/// <param name="Columns">How many columns it has.</param>
/// <param name="Keyed">Whether it has a primary key; without one its model is read-only.</param>
/// <param name="Comment">The database's comment on it.</param>
public sealed record SchemaTable(string? Schema, string Name, bool View, int Columns, bool Keyed, string? Comment);

/// <summary>A table or view by name.</summary>
public sealed record SchemaTableName(string? Schema, string Name);

/// <summary>A model already read from the database, which new models' foreign keys can point to.</summary>
/// <param name="Schema">Its table's schema.</param>
/// <param name="Table">Its table's name.</param>
/// <param name="Model">Its name.</param>
public sealed record SchemaModel(string? Schema, string Table, string Model);

/// <summary>
/// Reads a database's schema into models, for a Database Data Source (Gears-Plan.md, Database Data
/// Sources, step 3), with EF Core's database model factory: what <c>dotnet ef dbcontext scaffold</c>
/// uses, built from each provider's own design-time services.
/// </summary>
/// <remarks>
/// <list type="bullet">
/// <item>A model per table or view: PascalCase and singular, keeping the table's name and schema.</item>
/// <item>A property per column, keeping the column's name: the type its provider maps it to, its
/// nullability, length, precision, place in the primary key, and whether the database makes it. A
/// column of a type models don't hold (binary, spatial, …) is left out, with a warning.</item>
/// <item>Single-column indexes; a has-one per single-column foreign key to a model read.</item>
/// <item>Title Case labels and the database's comments.</item>
/// </list>
/// Nothing is written to the database: a SQLite or DuckDB file is opened read-only. MongoDB,
/// LiteDB and Azure Cosmos DB are read by <see cref="DocumentSchemaReader"/>, by sampling.
/// </remarks>
public static partial class DatabaseSchemaReader
{
    /// <summary>The tables and views of the database, by schema and name.</summary>
    /// <exception cref="GearsException">It couldn't be reached or read.</exception>
    public static IReadOnlyList<SchemaTable> Tables(DataSourceProvider provider, string connectionString)
        => ExternalDataSources.IsDocumentDatabase(provider) ? DocumentSchemaReader.Tables(provider, connectionString) : [.. Read(provider, connectionString, null).Model.Tables
            .Select(t => new SchemaTable(Blank(t.Schema), t.Name, t is DatabaseView, t.Columns.Count, t.PrimaryKey is not null, Blank(t.Comment)))
            .OrderBy(t => t.Schema, StringComparer.OrdinalIgnoreCase).ThenBy(t => t.Name, StringComparer.OrdinalIgnoreCase)];

    /// <summary>Models for <paramref name="tables"/>, named apart from <paramref name="taken"/>.</summary>
    /// <param name="provider">The database's provider.</param>
    /// <param name="connectionString">Where it is.</param>
    /// <param name="tables">The tables and views to read.</param>
    /// <param name="taken">Model and dataset names already used.</param>
    /// <param name="existing">The data source's models already read, which foreign keys can point to.</param>
    /// <exception cref="GearsException">It couldn't be reached or read, or a table isn't there.</exception>
    public static ModelParseResult Models(DataSourceProvider provider, string connectionString, IReadOnlyList<SchemaTableName> tables,
        IEnumerable<string>? taken = null, IReadOnlyList<SchemaModel>? existing = null)
    {
        if (ExternalDataSources.IsDocumentDatabase(provider))
            return DocumentSchemaReader.Models(provider, connectionString, tables, taken);
        if (tables.Count == 0)
            throw new GearsException(GearsError.Validation, "Choose the tables and views to read.");
        var (database, mappings) = Read(provider, connectionString, null);
        return Build(provider, database, mappings, tables, taken, existing);
    }

    /// <summary><see cref="Models"/> on a schema already read.</summary>
    private static ModelParseResult Build(DataSourceProvider provider, DatabaseModel database, IRelationalTypeMappingSource mappings,
        IReadOnlyList<SchemaTableName> tables, IEnumerable<string>? taken, IReadOnlyList<SchemaModel>? existing)
    {
        ColumnType Types(string? storeType) => Resolve(provider, mappings, storeType);
        List<string> warnings = [];
        Dictionary<DatabaseColumn, PropertyModel> columns = [];
        HashSet<string> names = new(taken ?? [], StringComparer.OrdinalIgnoreCase);

        List<(DatabaseTable Table, RecordModel Model)> read = [];
        foreach (var wanted in tables)
        {
            var table = database.Tables.FirstOrDefault(t => Same(t, wanted.Schema, wanted.Name))
                ?? throw new GearsException(GearsError.Validation, $"The database has no table or view {Display(wanted.Schema, wanted.Name)}.");
            if (read.Any(r => r.Table == table))
                continue;
            read.Add((table, Model(table, Unique(ModelImport.ModelName(table.Name, "Table"), names), Types, columns, warnings)));
        }

        // Foreign keys, to models read now or before.
        var targets = read.Select(r => (Schema: Blank(r.Table.Schema), Table: r.Table.Name, Model: r.Model.Name))
            .Concat((existing ?? []).Select(e => (Schema: Blank(e.Schema), e.Table, e.Model))).ToList();
        foreach (var (table, model) in read)
            foreach (var key in table.ForeignKeys)
                Relate(model, key, targets, columns, warnings);

        return new ModelParseResult([.. read.Select(r => r.Model)], warnings);
    }

    // ---- The models ----

    private static RecordModel Model(DatabaseTable table, string name, Func<string?, ColumnType> types, Dictionary<DatabaseColumn, PropertyModel> columns,
        List<string> warnings)
    {
        var model = new RecordModel
        {
            Name = name, StoredName = table.Name, Schema = Blank(table.Schema), View = table is DatabaseView, Description = Blank(table.Comment)
        };
        HashSet<string> taken = new(StringComparer.OrdinalIgnoreCase) { name };
        var keyColumns = table.PrimaryKey?.Columns.ToList() ?? [];
        for (var i = 0; i < table.Columns.Count; i++)
        {
            var column = table.Columns[i];
            var mapping = types(column.StoreType);
            if (mapping.Type is not { } type)
            {
                var what = keyColumns.Contains(column) ? $" It's in the primary key, so {name} has none and is read-only." : "";
                warnings.Add($"{name}: {column.Name} ({column.StoreType ?? "an unknown type"}) isn't a type models hold, so it's left out.{what}");
                if (keyColumns.Contains(column))
                    keyColumns.Clear();
                continue;
            }
            var property = new PropertyModel
            {
                Name = PropertyName(column.Name, i, name, taken, warnings),
                StoredName = column.Name,
                StoreType = column.StoreType,
                Type = type,
                Nullable = column.IsNullable,
                Description = Blank(column.Comment),
                Position = model.Properties.Count
            };
            property.Label = ModelImport.Label(column.Name, property.Name);
            if (type == PropertyType.String)
            {
                property.MaxLength = mapping.Size is > 0 and var size ? size : null;
                property.Required = !column.IsNullable && column.DefaultValueSql is null && column.ValueGenerated is null or ValueGenerated.Never;
            }
            if (type == PropertyType.Decimal)
                (property.Precision, property.Scale) = (mapping.Precision, mapping.Scale);
            model.Properties.Add(property);
            columns[column] = property;
        }

        // The key: its columns in order, and whether the database makes a new record's.
        foreach (var (column, order) in keyColumns.Select((c, n) => (c, n)))
            if (columns.TryGetValue(column, out var property))
            {
                property.Key = order;
                if (column.ValueGenerated is ValueGenerated.OnAdd or ValueGenerated.OnAddOrUpdate || column.DefaultValueSql is not null)
                    property.Generated = KeyGenerated.Database;
                else if (keyColumns.Count > 1 || property.Type is PropertyType.String)
                    property.Generated = KeyGenerated.None;
            }
        if (model.View && keyColumns.Count == 0)
            warnings.Add($"{name} reads the view {Display(table.Schema, table.Name)}, which has no key: it's read-only.");
        else if (keyColumns.Count == 0)
            warnings.Add($"{name}: {Display(table.Schema, table.Name)} has no primary key, so its model is read-only.");

        // Single-column indexes.
        foreach (var index in table.Indexes.Where(x => x.Columns.Count == 1))
            if (columns.TryGetValue(index.Columns[0]!, out var property))
            {
                property.Indexed = true;
                property.Unique |= index.IsUnique;
                property.IndexDescending = index.IsDescending is [true];
            }
        foreach (var unique in table.UniqueConstraints.Where(u => u.Columns.Count == 1))
            if (columns.TryGetValue(unique.Columns[0], out var property))
                (property.Indexed, property.Unique) = (true, true);
        return model;
    }

    /// <summary>A has-one for a single-column foreign key to a model read; <paramref name="columns"/> are the properties read, by column.</summary>
    private static void Relate(RecordModel model, DatabaseForeignKey key, List<(string? Schema, string Table, string Model)> targets,
        Dictionary<DatabaseColumn, PropertyModel> columns, List<string> warnings)
    {
        var principal = key.PrincipalTable;
        var target = targets.FirstOrDefault(t => Same(principal, t.Schema, t.Table));
        var shown = $"{model.Name}: the foreign key {key.Name ?? string.Join(", ", key.Columns.Select(c => c.Name))} to {Display(principal.Schema, principal.Name)}";
        if (target.Model is null)
        {
            warnings.Add($"{shown} isn't a relation: {Display(principal.Schema, principal.Name)} hasn't been read. Read it too, and read {model.Name} again.");
            return;
        }
        if (key.Columns.Count != 1)
        {
            warnings.Add($"{shown} has several columns; relations on composite keys aren't made yet.");
            return;
        }
        if (!columns.TryGetValue(key.Columns[0], out var property))
            return;
        var name = property.Name.EndsWith("Id", StringComparison.Ordinal) && property.Name.Length > 2 ? property.Name[..^2] : target.Model;
        var unique = name;
        for (var n = 2; model.Properties.Any(p => p.Name == unique) || model.Relations.Any(r => r.Name == unique); n++)
            unique = $"{name}{n}";
        model.Relations.Add(new RelationModel
        {
            Name = unique, Kind = RelationKind.HasOne, Target = target.Model, ForeignKey = property.Name, InverseRelation = InverseKind.SingleSided,
            Position = model.Properties.Count + model.Relations.Count
        });
    }

    /// <summary>A column's property name: its name as a C# name; <c>Id</c> is the model's (<c>CustomerId</c>), as every record has an <c>Id</c>.</summary>
    internal static string PropertyName(string column, int index, string model, HashSet<string> taken, List<string> warnings)
    {
        var name = ModelImport.IdentifierName(column) ?? $"Column{index + 1}";
        if (string.Equals(name, "Id", StringComparison.OrdinalIgnoreCase))
            name = model + "Id";
        else if (name is "Version" or "TimeStamp" || name == model)
        {
            var renamed = $"{name}Value";
            warnings.Add($"{model}: {name} is built in to every record, so the column {column} is {renamed}.");
            name = renamed;
        }
        var unique = name;
        for (var n = 2; !taken.Add(unique); n++)
            unique = $"{name}{n}";
        return unique;
    }

    /// <summary>The model types a column's CLR type maps to; <see langword="null"/> for types models don't hold.</summary>
    private static PropertyType? TypeOf(Type? clr) => (Nullable.GetUnderlyingType(clr ?? typeof(void)) ?? clr) switch
    {
        var t when t == typeof(string) || t == typeof(char) => PropertyType.String,
        var t when t == typeof(int) || t == typeof(short) || t == typeof(byte) || t == typeof(sbyte) || t == typeof(ushort) => PropertyType.Int,
        var t when t == typeof(long) || t == typeof(uint) || t == typeof(ulong) => PropertyType.Long,
        var t when t == typeof(decimal) => PropertyType.Decimal,
        var t when t == typeof(double) || t == typeof(float) => PropertyType.Double,
        var t when t == typeof(bool) => PropertyType.Bool,
        var t when t == typeof(DateTime) || t == typeof(DateTimeOffset) => PropertyType.DateTime,
        var t when t == typeof(DateOnly) => PropertyType.Date,
        var t when t == typeof(TimeOnly) || t == typeof(TimeSpan) => PropertyType.Time,
        var t when t == typeof(Guid) => PropertyType.Guid,
        _ => null
    };

    /// <summary>A column's type as a model holds it, with its length, precision and scale.</summary>
    private sealed record ColumnType(PropertyType? Type, int? Size = null, int? Precision = null, int? Scale = null);

    /// <summary>
    /// A store type's model type: the provider's own mapping (as scaffolding uses), and for SQLite,
    /// which takes any declared type, its affinity rules where the mapping knows none (<c>NUMERIC(10, 2)</c>).
    /// </summary>
    private static ColumnType Resolve(DataSourceProvider provider, IRelationalTypeMappingSource types, string? storeType)
    {
        if (string.IsNullOrWhiteSpace(storeType))
            return new(null);
        RelationalTypeMapping? mapping;
        try
        {
            mapping = types.FindMapping(storeType);
        }
        catch (Exception e) when (e is InvalidOperationException or ArgumentException or NotSupportedException)
        {
            mapping = null;
        }
        if (mapping is not null && TypeOf(mapping.ClrType) is { } type)
        {
            // SQLite's mapping doesn't keep a declared length (VARCHAR(50)), though people declare one.
            if (provider == DataSourceProvider.Sqlite && type == PropertyType.String && mapping.Size is null)
                return new(type, SqliteAffinity(storeType).Size);
            return new(type, mapping.Size, mapping.Precision, mapping.Scale);
        }
        return provider == DataSourceProvider.Sqlite ? SqliteAffinity(storeType) : new(null);
    }

    /// <summary>SQLite's affinity rules for a declared type (sqlite.org/datatype3.html), with decimals, dates and yes/no as people declare them.</summary>
    private static ColumnType SqliteAffinity(string storeType)
    {
        var upper = storeType.ToUpperInvariant();
        var sizes = System.Text.RegularExpressions.Regex.Matches(upper, @"\d+").Select(m => int.Parse(m.Value, System.Globalization.CultureInfo.InvariantCulture)).ToList();
        int? first = sizes.Count > 0 ? sizes[0] : null, second = sizes.Count > 1 ? sizes[1] : null;
        if (upper.Contains("INT"))
            return new(PropertyType.Long);
        if (upper.Contains("CHAR") || upper.Contains("CLOB") || upper.Contains("TEXT"))
            return new(PropertyType.String, first);
        if (upper.Contains("BLOB"))
            return new(null);
        if (upper.Contains("REAL") || upper.Contains("FLOA") || upper.Contains("DOUB"))
            return new(PropertyType.Double);
        if (upper.Contains("BOOL"))
            return new(PropertyType.Bool);
        if (upper.Contains("DATETIME") || upper.Contains("TIMESTAMP"))
            return new(PropertyType.DateTime);
        if (upper.Contains("DATE"))
            return new(PropertyType.Date);
        if (upper.Contains("TIME"))
            return new(PropertyType.Time);
        if (upper.Contains("GUID") || upper.Contains("UUID"))
            return new(PropertyType.Guid);
        // NUMERIC affinity: DECIMAL(10, 2), NUMERIC, MONEY.
        return new(PropertyType.Decimal, null, first, second);
    }

    // ---- Reading ----

    private static (DatabaseModel Model, IRelationalTypeMappingSource Mappings) Read(DataSourceProvider provider, string connectionString, IEnumerable<string>? tables)
    {
        if (!ExternalDataSources.DatabaseProviders.Contains(provider))
            throw new GearsException(GearsError.Validation, $"Gears reads {ExternalDataSources.ProviderNames} databases, not {ExternalDataSources.ProviderName(provider)}.");
        if (string.IsNullOrWhiteSpace(connectionString))
            throw new GearsException(GearsError.Validation, "There's no connection string to read the database with.");
        using var services = Services(provider);
        try
        {
            var factory = services.GetRequiredService<IDatabaseModelFactory>();
            // Files are opened read-only: a missing one fails rather than being made.
            var connection = provider switch
            {
                DataSourceProvider.Sqlite => Data.SqlitePools.ReadOnly(connectionString),
                DataSourceProvider.DuckDb => Data.DuckDbFiles.ReadOnly(connectionString),
                _ => connectionString
            };
            var model = factory.Create(connection, new DatabaseModelFactoryOptions(tables, []));
            // MySQL's schema is the database connected to, which each environment names its own way.
            if (provider == DataSourceProvider.MySql)
                foreach (var table in model.Tables)
                    table.Schema = null;
            return (model, services.GetRequiredService<IRelationalTypeMappingSource>());
        }
        catch (Exception e) when (e is System.Data.Common.DbException or InvalidOperationException or ArgumentException or FormatException)
        {
            throw new GearsException(GearsError.Validation, $"{provider}: {e.GetBaseException().Message}", e);
        }
    }

    private static ServiceProvider Services(DataSourceProvider provider)
    {
        var services = new ServiceCollection();
        services.AddLogging();
        IDesignTimeServices design = provider switch
        {
            DataSourceProvider.MsSql => new Microsoft.EntityFrameworkCore.SqlServer.Design.Internal.SqlServerDesignTimeServices(),
            DataSourceProvider.PgSql => new Npgsql.EntityFrameworkCore.PostgreSQL.Design.Internal.NpgsqlDesignTimeServices(),
            // Oracle's provider keeps its design-time services internal; EF's tools find them by name too.
            DataSourceProvider.MySql => (IDesignTimeServices)Activator.CreateInstance(
                Type.GetType("MySql.EntityFrameworkCore.Design.Internal.MySQLDesignTimeServices, MySql.EntityFrameworkCore", throwOnError: true)!, nonPublic: true)!,
            DataSourceProvider.DuckDb => new DuckDB.EFCoreProvider.Design.Internal.DuckDBDesignTimeServices(),
            DataSourceProvider.Snowflake => new EFCore.Snowflake.Design.Internal.SnowflakeDesignTimeServices(),
            _ => new Microsoft.EntityFrameworkCore.Sqlite.Design.Internal.SqliteDesignTimeServices()
        };
        design.ConfigureDesignTimeServices(services);
        return services.BuildServiceProvider();
    }

    private static bool Same(DatabaseTable table, string? schema, string name)
        => string.Equals(table.Name, name, StringComparison.OrdinalIgnoreCase)
            && (schema is null || string.Equals(Blank(table.Schema), Blank(schema), StringComparison.OrdinalIgnoreCase));

    private static string Unique(string name, HashSet<string> taken)
    {
        var unique = name;
        for (var n = 2; !taken.Add(unique); n++)
            unique = $"{name}{n}";
        return unique;
    }

    private static string Display(string? schema, string name) => Blank(schema) is { } s ? $"{s}.{name}" : name;

    private static string? Blank(string? text) => string.IsNullOrWhiteSpace(text) ? null : text.Trim();
}
