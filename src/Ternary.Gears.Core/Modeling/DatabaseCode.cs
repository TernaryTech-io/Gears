using System.Text;
using Ternary.Code.Core;
using Ternary.Data;
using Ternary.Data.Code;

namespace Ternary.Gears.Modeling;

/// <summary>
/// The app's code for its Database Data Sources (Database Data Sources, step 6): each gets its own
/// record interface (<c>ICrmDatabase</c>), a class per model over its table
/// (<see cref="ExternalRecord"/>), and a data source and provider for the database's own provider,
/// <c>[ReadOnlyAccess]</c> on a read-only connection. They're written to the Models library's
/// <c>Data/Generated</c>, apart from the spec's models (<c>.gears/datasources.json</c> is their
/// truth, not the code), and the API registers them on their own connections
/// (<c>GearsDatabases.cs</c>, <see cref="Registration"/>).
/// </summary>
/// <remarks>
/// What Check again marked missing isn't generated: a missing table's model, a missing column's
/// property, and a relation whose key or target is missing. A document database's embedded models
/// (MongoDB, LiteDB) are plain classes saved inside their records' documents
/// (<c>[DbOwnsOne]</c>, <c>[DbOwnsMany]</c>), and its lists of values plain lists.
/// </remarks>
public static class DatabaseCode
{
    /// <summary>The folder under the Models library the code goes in.</summary>
    public const string Folder = "Data/Generated";

    /// <summary>The API host's registration file, which Gears writes.</summary>
    public const string RegistrationFile = "GearsDatabases.cs";

    /// <summary>The attribute <c>ModelLibrary.cs</c> tells a database's interface by.</summary>
    public const string MarkerAttribute = "DatabaseDataSourceAttribute";

    /// <summary>The Database Data Sources among <paramref name="sources"/>.</summary>
    public static IReadOnlyList<DataSourceOptions> Databases(IReadOnlyList<DataSourceOptions> sources)
        => [.. sources.Where(s => s is { Kind: DataSourceKind.Database, Database: not null } && ExternalDataSources.InterfaceName(s.Name).Length > 0)];

    /// <summary>The name configuration uses for a database (<c>TernaryData:DataSources:CrmDatabase</c>): its interface without the <c>I</c>.</summary>
    public static string ConfigurationName(DataSourceOptions source)
        => ExternalDataSources.InterfaceName(source.Name)[1..];

    /// <summary>
    /// The spec of every database's code, in the Models library's namespace
    /// (<paramref name="assemblyName"/>), so the app, automations and workers use the classes
    /// beside the project's own.
    /// </summary>
    public static CodeAssembly Spec(string assemblyName, IReadOnlyList<DataSourceOptions> sources, Converters.ConvertersFile? converters = null)
    {
        var spec = CodeAssembly.Create(assemblyName).WithVersion(1, 0, 0).AsRecordLibrary();
        foreach (var source in Databases(sources))
        {
            var database = source.Database!;
            var category = spec.HasCategory(ExternalDataSources.InterfaceName(source.Name), Blank(source.Description));
            var marker = new CodeAttribute { Type = new CodeTypeRef(MarkerAttribute, assemblyName) };
            marker.HasPositionalArgument(source.Name);
            category.Attributes.Add(marker);

            var models = (source.Models ?? []).Where(m => !m.Missing && !m.Embedded && m.StoredName is { Length: > 0 }).ToList();
            var embedded = (source.Models ?? []).Where(m => m.Embedded && !m.Missing && m.Name.Length > 0).ToList();
            Dictionary<string, CodeClass> records = new(StringComparer.Ordinal);
            foreach (var model in models.Concat(embedded))
            {
                CodeClass record;
                if (model.Embedded)
                {
                    record = spec.HasClass(model.Name);
                    record.Description = Blank(model.Description) ?? $"Part of a document in {source.Name}, saved inside it.";
                }
                else
                    record = spec.HasExternalRecord(category, model.Name, model.StoredName!, model.Schema, Blank(model.Description));
                records[model.Name] = record;
                foreach (var property in model.Properties.Where(p => !p.Missing))
                {
                    var code = Property(property, database.Provider);
                    // Converters run on values written to a read-write connection (step 6c).
                    if (!database.ReadOnly && !model.Embedded)
                        DatabaseConversions.Apply(code, model.Name, property.Name, converters);
                    record.HasProperty(code);
                }
            }
            foreach (var model in models.Concat(embedded))
            {
                var record = records[model.Name];
                // A document's embedded models, saved inside it under their fields.
                foreach (var relation in model.Relations.Where(r => !r.Missing && r.Embeds))
                {
                    if (!records.TryGetValue(relation.Target, out var part) || !embedded.Any(m => m.Name == relation.Target))
                        continue;
                    var code = relation.Kind == RelationKind.EmbedsMany ? record.OwnsMany(relation.Name, part) : record.OwnsOne(relation.Name, part);
                    code.Column(relation.StoredName ?? relation.Name);
                }
                foreach (var relation in model.Relations.Where(r => !r.Missing && r.Kind == RelationKind.HasOne && r.ForeignKey is { Length: > 0 }))
                {
                    // A key or target that's missing (or not read) leaves the relation out.
                    if (!records.TryGetValue(relation.Target, out var target) || !record.Properties.Any(p => p.Name == relation.ForeignKey))
                        continue;
                    record.HasOne(relation.Name, target).ForeignKey(relation.ForeignKey!);
                }
            }
            var (dataSource, provider) = spec.HasDataSource(category, database.Provider, database.ReadOnly);
            // Not partial: they need no developer file.
            dataSource.Modifiers = CodeClassModifiers.None;
            provider.Modifiers = CodeClassModifiers.None;
        }
        spec.Link();
        return spec;
    }

    /// <summary>A column's property: the model's type and checks, its column, store type and place in the key.</summary>
    private static CodeProperty Property(PropertyModel property, DataSourceProvider provider)
    {
        var code = new CodeProperty { Name = property.Name };
        // Values the schema gives; a database's model has no default of Gears' own.
        ModelMapper.ApplyProperty(code, new PropertyModel
        {
            Name = property.Name, Type = property.Type, Array = property.Array, Nullable = property.Nullable && !property.Array, Required = property.Required,
            MaxLength = property.MaxLength, Label = property.Label, Description = property.Description,
            Format = property.Format, TextFormat = property.TextFormat, Indexed = property.Indexed && !property.Array, Unique = property.Unique && !property.Array
        }, provider);
        // A document's list of values is a field of its own, not Ternary.Data's inline collection.
        code.Attributes.RemoveAll(a => a.Type.Name is "DbColumnAttribute" or "DbColumn" or "DbHasManyAttribute" or "DbHasMany");
        code.Column(property.StoredName ?? property.Name);
        if (property.Precision is { } precision)
            code.Precision(precision, property.Scale);
        // A document's store types are for people, but an ObjectId held as text is stored as one.
        if (!string.IsNullOrWhiteSpace(property.StoreType)
            && (!ExternalDataSources.IsDocumentDatabase(provider) || Querying.QuerySchema.IsObjectId(property)))
            code.StoreType(property.StoreType);
        if (property.Key is { } order)
            code.AsKey(order, property.Generated switch
            {
                KeyGenerated.Database => KeyGeneration.Database,
                KeyGenerated.None => KeyGeneration.None,
                _ => KeyGeneration.Default
            });
        return code;
    }

    /// <summary>
    /// Whether the database makes a new record's value of <paramref name="property"/>: a key column
    /// marked so, or, as EF's conventions have it, a table's single whole-number key with no
    /// marking. Forms and tables don't edit it.
    /// </summary>
    public static bool MadeByDatabase(RecordModel model, PropertyModel property)
        => property.Key is not null && (property.Generated == KeyGenerated.Database
            || property.Generated is null && property.Type is PropertyType.Int or PropertyType.Long && model.Properties.Count(p => p.Key is not null) == 1);

    /// <summary>The providers the databases need packages for, beyond <paramref name="projectProvider"/>.</summary>
    public static IReadOnlyList<DataSourceProvider> ExtraProviders(IReadOnlyList<DataSourceOptions> sources, DataSourceProvider projectProvider)
        => [.. Databases(sources).Select(s => s.Database!.Provider).Where(p => p != projectProvider).Distinct().Order()];

    /// <summary>The Ternary.Data package for a provider (<c>Ternary.Data.MsSql</c>).</summary>
    public static string Package(DataSourceProvider provider) => $"Ternary.Data.{provider}";

    /// <summary>
    /// <c>GearsDatabases.cs</c> for the API host: a hosting startup that registers each database's
    /// interface on its own connection (<c>TernaryData:DataSources:{Name}</c>), as an existing
    /// database Gears never migrates or drops (<c>ModelLibrary.DatabaseSettings</c>). A database
    /// without a connection string there isn't registered, so the app still starts (and
    /// <c>gears-db</c>, which Gears runs without them, never reaches one).
    /// </summary>
    public static string Registration(string rootNamespace, IReadOnlyList<DataSourceOptions> sources)
    {
        var databases = Databases(sources);
        var usings = databases.Select(s => $"Ternary.Data.{s.Database!.Provider}")
            .Append("Ternary.Data").Append($"{rootNamespace}.Models").Distinct().Order(StringComparer.Ordinal);
        var text = new StringBuilder();
        text.Append("// <auto-generated>\n")
            .Append("//     Written by Gears from .gears/datasources.json when the model is saved. Changes here are lost.\n")
            .Append("// </auto-generated>\n")
            .Append("#nullable enable\n\n");
        foreach (var name in usings)
            text.Append("using ").Append(name).Append(";\n");
        text.Append('\n')
            .Append("[assembly: HostingStartup(typeof(").Append(rootNamespace).Append(".Api.GearsDatabases))]\n\n")
            .Append("namespace ").Append(rootNamespace).Append(".Api;\n\n")
            .Append("/// <summary>\n")
            .Append("/// Registers the Database Data Sources on their own databases: another application's, which\n")
            .Append("/// Gears never migrates or drops. Each needs <c>TernaryData:DataSources:{Name}:ConnectionString</c>,\n")
            .Append("/// which Gears sets from the environment's Vault when it starts the app; without it, it isn't registered.\n")
            .Append("/// </summary>\n")
            .Append("/// <remarks>Gears owns this file: it's written when the model is saved.</remarks>\n")
            .Append("internal sealed class GearsDatabases : IHostingStartup\n{\n")
            .Append("    public void Configure(IWebHostBuilder builder)\n")
            .Append("        => builder.ConfigureServices((context, services) =>\n        {\n");
        foreach (var source in databases)
        {
            var name = ExternalDataSources.InterfaceName(source.Name);
            var variable = CamelCase(name[1..]);
            text.Append("            if (ModelLibrary.DatabaseSettings(context.Configuration, typeof(").Append(name).Append(")) is { } ").Append(variable).Append(")\n")
                .Append("                services.Use").Append(source.Database!.Provider).Append("DataSource(typeof(").Append(name).Append("), ").Append(variable).Append(");\n");
        }
        if (databases.Count == 0)
            text.Append("            // No Database Data Sources yet.\n");
        text.Append("        });\n}\n");
        return text.ToString();
    }

    /// <summary>
    /// The Worker's <c>GearsWorkDatabases.cs</c>: the same registrations as the API's
    /// <see cref="Registration"/>, for the Worker's host (Automation A4, step 2b), so the External
    /// Database node reads them. Gears gives the Worker the same connection strings, from the
    /// environment's Vault, when it starts it. With no databases, it registers nothing.
    /// </summary>
    public static string WorkerRegistration(string rootNamespace, IReadOnlyList<DataSourceOptions> sources)
    {
        var databases = Databases(sources);
        var usings = databases.Select(s => $"Ternary.Data.{s.Database!.Provider}")
            .Append("Ternary.Data").Append($"{rootNamespace}.Models").Distinct().Order(StringComparer.Ordinal);
        var text = new StringBuilder();
        text.Append("// <auto-generated>\n")
            .Append("//     Written by Gears from .gears/datasources.json when the model is saved. Changes here are lost.\n")
            .Append("// </auto-generated>\n")
            .Append("#nullable enable\n\n");
        foreach (var name in usings)
            text.Append("using ").Append(name).Append(";\n");
        text.Append('\n')
            .Append("namespace ").Append(rootNamespace).Append(".Worker;\n\n")
            .Append("/// <summary>\n")
            .Append("/// Registers the Database Data Sources in the Worker, as the API does: each on its own database, with\n")
            .Append("/// <c>TernaryData:DataSources:{Name}:ConnectionString</c> from the environment's Vault; without it, it isn't registered.\n")
            .Append("/// </summary>\n")
            .Append("/// <remarks>Gears owns this file: it's written when the model is saved.</remarks>\n")
            .Append("internal static class GearsWorkDatabases\n{\n")
            .Append("    public static void Register(IServiceCollection services, IConfiguration configuration)\n    {\n");
        foreach (var source in databases)
        {
            var name = ExternalDataSources.InterfaceName(source.Name);
            var variable = CamelCase(name[1..]);
            text.Append("        if (ModelLibrary.DatabaseSettings(configuration, typeof(").Append(name).Append(")) is { } ").Append(variable).Append(")\n")
                .Append("            services.Use").Append(source.Database!.Provider).Append("DataSource(typeof(").Append(name).Append("), ").Append(variable).Append(");\n");
        }
        if (databases.Count == 0)
            text.Append("        // No Database Data Sources yet.\n");
        text.Append("    }\n}\n");
        return text.ToString();
    }

    /// <summary><c>CRMDatabase</c> → <c>crmDatabase</c>: the leading capitals lowered, all but the one starting the next word.</summary>
    private static string CamelCase(string pascal)
    {
        var upper = 0;
        while (upper < pascal.Length && char.IsUpper(pascal[upper]))
            upper++;
        var lower = upper > 1 && upper < pascal.Length ? upper - 1 : Math.Max(upper, 1);
        return pascal[..lower].ToLowerInvariant() + pascal[lower..];
    }

    private static string? Blank(string? text) => string.IsNullOrWhiteSpace(text) ? null : text.Trim();
}
