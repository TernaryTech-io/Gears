using System.Text.Json;
using System.Text.RegularExpressions;
using Ternary.Code.Core;
using Ternary.Data;

namespace Ternary.Gears.Modeling;

/// <summary>
/// External data sources in a model document. Their models sit among the document's models (each
/// marked with its <see cref="RecordModel.Source"/>), so the Model Builder edits them like any
/// other; reading puts them there from <c>.gears/datasources.json</c> (<see cref="Split"/>), and
/// saving takes them out again (<see cref="Without"/>, <see cref="Options"/>), apart from the
/// Project Database's models, the diff and the merge.
/// </summary>
/// <remarks>
/// Until their code is generated, a data source's model lives only in the options file: the
/// spec holds the Project Database's models.
/// </remarks>
public static partial class ExternalDataSources
{
    /// <summary>The options file, beside the spec.</summary>
    public const string Path = ".gears/datasources.json";

    /// <summary>The most characters in a sheet's name, as Excel allows.</summary>
    public const int MaxSheetName = 31;

    /// <summary>The types a file data source's properties can have: values only.</summary>
    public static readonly IReadOnlySet<PropertyType> ValueTypes = new HashSet<PropertyType>
    {
        PropertyType.String, PropertyType.Int, PropertyType.Long, PropertyType.Double, PropertyType.Decimal, PropertyType.Bool,
        PropertyType.DateTime, PropertyType.Date, PropertyType.Time, PropertyType.Guid
    };

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    /// <summary>The record interface a data source's model implements: "Customer List" → <c>ICustomerList</c>.</summary>
    /// <remarks>The same rule as the project's own interface (<see cref="ModelMapper.BaseInterfaceName"/>).</remarks>
    public static string InterfaceName(string name)
        => IdentifierRules.TryToPascalCase(name, out _) ? Ternary.Data.Code.RecordSpecExtensions.CategoryInterfaceName(name) : string.Empty;

    /// <summary>Adds <paramref name="options"/>' data sources and their models to <paramref name="document"/>, marked as read.</summary>
    public static ModelDocument Split(ModelDocument document, IReadOnlyList<DataSourceOptions> options)
    {
        foreach (var option in options)
        {
            document.DataSources.Add(new DataSourceModel
            {
                Name = option.Name, OriginalName = option.Name, Description = option.Description, Kind = option.Kind,
                Csv = option.Csv, FileName = option.FileName, Columns = [.. option.Columns ?? []], Xlsx = option.Xlsx,
                Sheets = [.. (option.Sheets ?? []).Select(s => new DataSourceSheet { Name = s.Name, Columns = [.. s.Columns] })],
                Database = Copy(option.Database)
            });
            foreach (var stored in (option.Model is { } one ? [one] : option.Models ?? []))
            {
                var model = Copy(stored);
                model.Source = option.Name;
                model.OriginalName = model.Name;
                model.Interface = InterfaceName(option.Name);
                foreach (var property in model.Properties)
                    property.OriginalName = property.Name;
                document.Models.Add(model);
            }
        }
        return document;
    }

    /// <summary>
    /// <paramref name="document"/> with only the Project Database's models (no data sources' models or shapes), and where each of those
    /// was in the full list (for issue paths: see <see cref="Remap"/>).
    /// </summary>
    public static (ModelDocument Document, int[] Positions) Without(ModelDocument document)
    {
        // Shapes aren't stored either: they're kept apart like the data sources' models.
        var kept = document.Models.Select((model, index) => (model, index)).Where(m => m.model.Source is null && !m.model.Shape).ToList();
        var result = new ModelDocument
        {
            BaseCommit = document.BaseCommit, Interface = document.Interface, Datasets = document.Datasets,
            Models = [.. kept.Select(m => m.model)]
        };
        return (result, [.. kept.Select(m => m.index)]);
    }

    /// <summary>Points issue paths found on a document from <see cref="Without"/> back at the full document's models.</summary>
    public static List<ModelIssue> Remap(IEnumerable<ModelIssue> issues, int[] positions)
        => [.. issues.Select(issue => ModelPath().Match(issue.Path) is { Success: true } match && int.Parse(match.Groups[1].Value) is var i && i < positions.Length
            ? issue with { Path = $"models[{positions[i]}]{issue.Path[match.Length..]}" }
            : issue)];

    [GeneratedRegex(@"^models\[(\d+)\]")]
    private static partial Regex ModelPath();

    /// <summary>The options file's entries for <paramref name="document"/>'s data sources, each with its models as read back.</summary>
    public static List<DataSourceOptions> Options(ModelDocument document)
        => [.. document.DataSources.Select(source =>
        {
            var models = document.Models.Where(m => m.Source == source.Name).Select(found =>
            {
                var model = Copy(found);
                model.Source = null;
                model.OriginalName = null;
                model.Interface = null;
                // Its Project Database copy, by its name after this save (it may have been renamed).
                model.ProjectModel = ProjectModelOf(document, found)?.Name ?? found.ProjectModel;
                if (source.Kind != DataSourceKind.Database)
                {
                    // A database's tables keep their own names and foreign keys; a file has neither.
                    model.StoredName = null;
                    model.Relations = [];
                }
                if (source.Kind != DataSourceKind.Xlsx)
                    model.Sheet = null;
                foreach (var property in model.Properties)
                    property.OriginalName = null;
                return model;
            }).ToList();
            var options = new DataSourceOptions(source.Name.Trim(), Blank(source.Description), source.Kind, null, Blank(source.FileName), null);
            if (source.Kind == DataSourceKind.Database)
            {
                var database = Copy(source.Database) ?? new DatabaseConnection();
                database.Secret = database.Secret.Trim();
                database.Connector = Blank(database.Connector);
                database.Credential = database.Connector is null ? null : Blank(database.Credential);
                return options with { FileName = null, Database = database, Models = models };
            }
            return source.Kind == DataSourceKind.Xlsx
                ? options with
                {
                    Xlsx = source.Xlsx ?? new(), Models = models,
                    Sheets = source.Sheets.Count == 0 ? null : [.. source.Sheets.Select(s => new DataSourceSheet { Name = s.Name, Columns = [.. s.Columns] })]
                }
                : options with { Csv = source.Csv ?? new(), Model = models.FirstOrDefault(), Columns = source.Columns.Count == 0 ? null : source.Columns };
        })];

    /// <summary>Whether two sets of options are the same.</summary>
    public static bool Same(IReadOnlyList<DataSourceOptions> a, IReadOnlyList<DataSourceOptions> b)
        => JsonSerializer.Serialize(a, Json) == JsonSerializer.Serialize(b, Json);

    /// <summary>
    /// Checks the data sources and their models: names unique (and not those of models or
    /// datasets), values only, columns read once each; a CSV file has one model, and a workbook's
    /// models each read a sheet of their own.
    /// </summary>
    public static void Validate(ModelDocument document, HashSet<string> otherNames, List<ModelIssue> issues)
    {
        HashSet<string> names = new(StringComparer.OrdinalIgnoreCase);
        HashSet<string> interfaces = new(StringComparer.Ordinal) { document.Interface ?? string.Empty };
        for (var i = 0; i < document.DataSources.Count; i++)
        {
            var source = document.DataSources[i];
            var path = $"dataSources[{i}]";
            var name = source.Name.Trim();
            if (name.Length == 0)
                issues.Add(new ModelIssue($"{path}.name", "Give the data source a name."));
            else if (!char.IsLetter(name[0]))
                issues.Add(new ModelIssue($"{path}.name", $"{name}: start the name with a letter."));
            else if (!names.Add(name))
                issues.Add(new ModelIssue($"{path}.name", $"There's another data source named {name}."));
            else if (InterfaceName(name).Length == 0)
                issues.Add(new ModelIssue($"{path}.name", $"{name} can't be made into an interface name: use letters and digits."));
            else if (!interfaces.Add(InterfaceName(name)))
                issues.Add(new ModelIssue($"{path}.name", $"{name}'s interface, {InterfaceName(name)}, is the project's own or another data source's."));
            if (source.Kind == DataSourceKind.Csv && source.Csv is { } csv)
            {
                if (csv.RowsToSkip < 0)
                    issues.Add(new ModelIssue($"{path}.csv.rowsToSkip", $"{name}: rows to skip can't be negative."));
                if (csv.Separator is { Length: > 1 })
                    issues.Add(new ModelIssue($"{path}.csv.separator", $"{name}: the separator is one character."));
            }
            if (source.Kind == DataSourceKind.Xlsx && source.Xlsx is { HeaderRow: < 1 })
                issues.Add(new ModelIssue($"{path}.xlsx.headerRow", $"{name}: the header row is 1 or more."));
            if (source.Kind == DataSourceKind.Csv && document.Models.Count(m => m.Source == source.Name) > 1)
                issues.Add(new ModelIssue($"{path}.name", $"{name} holds one record type, so it has one model."));
            if (source.Kind == DataSourceKind.Database)
                ValidateConnection(source.Database, name, path, issues);
        }

        for (var m = 0; m < document.Models.Count; m++)
        {
            var model = document.Models[m];
            if (model.Source is null)
                continue;
            var path = $"models[{m}]";
            var modelSource = document.DataSources.FirstOrDefault(s => s.Name == model.Source);
            if (modelSource is null)
                issues.Add(new ModelIssue($"{path}.name", $"{model.Name} reads {model.Source}, but there's no such data source."));
            if (model.ProjectModel is { Length: > 0 } copy && ProjectModelOf(document, model) is null)
                issues.Add(new ModelIssue($"{path}.projectModel", $"{model.Name} was added to the Project Database as {copy}, which isn't one of its models now."));
            if (!IdentifierRules.IsValidIdentifier(model.Name))
                issues.Add(new ModelIssue($"{path}.name", $"{model.Name} isn't a valid name."));
            else if (otherNames.Contains(model.Name) || document.Models.Count(o => o.Name == model.Name) > 1)
                issues.Add(new ModelIssue($"{path}.name", $"There's another model or dataset named {model.Name}."));
            // A database's models follow its schema, as detection reads it (Gears-Plan.md, Database Data Sources, step 3).
            var file = modelSource?.Kind != DataSourceKind.Database;
            if (file && model.Relations.Count > 0)
                issues.Add(new ModelIssue($"{path}.relations[0].name", $"{model.Name} reads a file: it can't have relations."));
            if (document.DataSources.FirstOrDefault(s => s.Name == model.Source) is { Kind: DataSourceKind.Xlsx })
            {
                var sheet = model.Sheet?.Trim() ?? string.Empty;
                if (sheet.Length == 0)
                    issues.Add(new ModelIssue($"{path}.sheet", $"{model.Name}: choose the sheet it reads."));
                else if (sheet.Length > MaxSheetName || sheet.IndexOfAny(SheetNameCharacters) >= 0)
                    issues.Add(new ModelIssue($"{path}.sheet", $"{model.Name}: {sheet} isn't a sheet name Excel allows."));
                else if (document.Models.Count(o => o.Source == model.Source && string.Equals(o.Sheet?.Trim(), sheet, StringComparison.OrdinalIgnoreCase)) > 1)
                    issues.Add(new ModelIssue($"{path}.sheet", $"{model.Name}: another model reads the sheet {sheet}."));
            }
            HashSet<string> properties = new(StringComparer.Ordinal);
            HashSet<int> columns = [];
            for (var p = 0; p < model.Properties.Count; p++)
            {
                var property = model.Properties[p];
                var at = $"{path}.properties[{p}]";
                if (!IdentifierRules.IsValidIdentifier(property.Name))
                    issues.Add(new ModelIssue($"{at}.name", $"{property.Name} isn't a valid name."));
                else if (property.Name == "Id" || !properties.Add(property.Name))
                    issues.Add(new ModelIssue($"{at}.name", $"{model.Name} has another property named {property.Name}."));
                if (!file)
                {
                    // A document's field can hold a list of values; a table's column holds one.
                    var documents = IsDocumentDatabase(modelSource!.Database?.Provider);
                    if ((property.Array && !documents) || !ValueTypes.Contains(property.Type))
                        issues.Add(new ModelIssue($"{at}.type", $"{property.Name}: a database's columns are single values (text, numbers, dates, yes/no)."));
                    if (string.IsNullOrWhiteSpace(property.StoredName))
                        issues.Add(new ModelIssue($"{at}.name", documents ? $"{property.Name}: say which field it reads." : $"{property.Name}: say which column it reads."));
                    if (model.Embedded && property.Key is not null)
                        issues.Add(new ModelIssue($"{at}.name", $"{property.Name}: {model.Name} is saved inside another model's documents, so it has no key."));
                    continue;
                }
                if (property.Array || !ValueTypes.Contains(property.Type))
                    issues.Add(new ModelIssue($"{at}.type", $"{property.Name}: a file's columns are single values (text, numbers, dates, yes/no)."));
                if (property.Column is not { } column || column < 0)
                    issues.Add(new ModelIssue($"{at}.column", $"{property.Name}: choose the column it reads."));
                else if (!columns.Add(column))
                    issues.Add(new ModelIssue($"{at}.column", $"{property.Name}: another property reads column {column}."));
            }
            if (!file)
                ValidateTable(document, modelSource!, model, path, issues);
        }
    }

    /// <summary>
    /// A database's model, as its schema has it: a table, each column read once, a key in order
    /// (none for a view or a table without one, which is read-only), and relations to the same
    /// database's models through a property of the model.
    /// </summary>
    private static void ValidateTable(ModelDocument document, DataSourceModel source, RecordModel model, string path, List<ModelIssue> issues)
    {
        // Converters turn values written to it; a Read-Only Data Source isn't written.
        if (source.Database is { ReadOnly: true })
            for (var p = 0; p < model.Properties.Count; p++)
                if (model.Properties[p].Conversions is { Count: > 0 })
                    issues.Add(new ModelIssue($"{path}.properties[{p}].conversions",
                        $"{model.Properties[p].Name}: {source.Name} is read-only, so nothing is written to it to convert. Remove its Converters, or make the connection read and write."));
        var documents = IsDocumentDatabase(source.Database?.Provider);
        if (model.Embedded)
        {
            if (!documents)
                issues.Add(new ModelIssue($"{path}.name", $"{model.Name}: only a document database (MongoDB, LiteDB, Azure Cosmos DB) saves models inside others."));
            else if (!document.Models.Any(o => o.Source == model.Source && o.Relations.Any(r => r.Embeds && r.Target == model.Name)))
                issues.Add(new ModelIssue($"{path}.name", $"{model.Name} is saved inside another model's documents, but no model embeds it."));
        }
        else if (string.IsNullOrWhiteSpace(model.StoredName))
            issues.Add(new ModelIssue($"{path}.name", documents ? $"{model.Name}: say which collection it reads." : $"{model.Name}: say which table or view it reads."));
        else if (document.Models.Count(o => o.Source == model.Source && string.Equals(o.StoredName, model.StoredName, StringComparison.OrdinalIgnoreCase)
            && string.Equals(o.Schema ?? "", model.Schema ?? "", StringComparison.OrdinalIgnoreCase)) > 1)
            issues.Add(new ModelIssue($"{path}.name", $"{model.Name}: another model reads {model.StoredName}."));
        var columns = model.Properties.Where(p => !string.IsNullOrWhiteSpace(p.StoredName)).GroupBy(p => p.StoredName!, StringComparer.OrdinalIgnoreCase);
        foreach (var twice in columns.Where(g => g.Count() > 1))
            issues.Add(new ModelIssue($"{path}.properties[{model.Properties.IndexOf(twice.Last())}].name", $"{model.Name}: more than one property reads the column {twice.Key}."));
        var keys = model.Properties.Where(p => p.Key is not null).Select(p => p.Key!.Value).Order().ToList();
        if (!keys.SequenceEqual(Enumerable.Range(0, keys.Count)))
            issues.Add(new ModelIssue($"{path}.name", $"{model.Name}: its key columns are numbered from 0, once each."));
        for (var r = 0; r < model.Relations.Count; r++)
        {
            var relation = model.Relations[r];
            var at = $"{path}.relations[{r}]";
            var target = document.Models.FirstOrDefault(o => o.Name == relation.Target && o.Source == model.Source);
            if (target is null)
                issues.Add(new ModelIssue($"{at}.target", $"{relation.Name}: a database's model relates to models of the same database."));
            else if (relation.Embeds != target.Embedded)
                issues.Add(new ModelIssue($"{at}.kind", relation.Embeds
                    ? $"{relation.Name}: {relation.Target} has documents of its own, so {model.Name} relates to it rather than embedding it."
                    : $"{relation.Name}: {relation.Target} is saved inside documents, so {model.Name} embeds it."));
            if (relation.Embeds && string.IsNullOrWhiteSpace(relation.StoredName))
                issues.Add(new ModelIssue($"{at}.name", $"{relation.Name}: say which field it's saved in."));
            if (relation.Kind == RelationKind.HasOne && !model.Properties.Any(p => p.Name == relation.ForeignKey))
                issues.Add(new ModelIssue($"{at}.name", $"{relation.Name}: say which of {model.Name}'s properties holds {relation.Target}'s key."));
        }
    }

    /// <summary>
    /// The Project Database model a data source's model was added as (<see cref="RecordModel.ProjectModel"/>),
    /// found by its name when read or now; null when there's none.
    /// </summary>
    public static RecordModel? ProjectModelOf(ModelDocument document, RecordModel model)
        => model.ProjectModel is not { Length: > 0 } name ? null
            : document.Models.FirstOrDefault(m => m.Source is null && !m.Shape && (m.OriginalName ?? m.Name) == name)
              ?? document.Models.FirstOrDefault(m => m.Source is null && !m.Shape && m.Name == name);

    /// <summary>What saving changes about the data sources, for the review. None of it touches a database, so it's all safe.</summary>
    public static IEnumerable<ModelChange> CompareOptions(IReadOnlyList<DataSourceOptions> before, ModelDocument after)
    {
        var now = Options(after);
        foreach (var source in now)
        {
            var original = after.DataSources.FirstOrDefault(s => s.Name == source.Name)?.OriginalName;
            var old = before.FirstOrDefault(b => b.Name == (original ?? source.Name));
            if (old is null)
                yield return new ModelChange(ChangeRisk.Safe, source.Name, source.Database is { } database
                    ? $"New {(database.ReadOnly ? "read-only " : "")}{ProviderName(database.Provider)} database, connected {(database.Connector is { } kind ? $"by the {kind} connector, from" : "with")} the Vault secret {database.Secret}{Read(source)}."
                    : $"New {source.Kind} data source{Read(source)}.");
            else if (!Same([old with { Name = source.Name }], [source]))
                yield return new ModelChange(ChangeRisk.Safe, source.Name, old.Name != source.Name ? $"Renamed from {old.Name}." : "Changed its settings or model.");
        }
        foreach (var old in before.Where(b => !after.DataSources.Any(s => (s.OriginalName ?? s.Name) == b.Name)))
            yield return new ModelChange(ChangeRisk.Safe, old.Name, old.Kind == DataSourceKind.Database
                ? $"Removed. The database isn't touched, and its connection string stays in each environment's Vault ({old.Database?.Secret})."
                : "Removed. Its files stay in each environment's Project Database.");
    }

    /// <summary>
    /// The providers a Database Data Source can use: the SQL ones, and the document databases (<see cref="IsDocumentDatabase"/>).
    /// DuckDB, Snowflake and Azure Cosmos DB are only for these: never the Gears database or a Project Database
    /// (<see cref="Ternary.Gears.Data.GearsDatabaseExtensions.SupportedProviders"/>, <see cref="Projects.ProjectService.ProjectProviders"/>).
    /// </summary>
    public static readonly IReadOnlyList<DataSourceProvider> DatabaseProviders =
        [DataSourceProvider.MsSql, DataSourceProvider.PgSql, DataSourceProvider.MySql, DataSourceProvider.Sqlite, DataSourceProvider.DuckDb,
         DataSourceProvider.Snowflake, DataSourceProvider.MongoDb, DataSourceProvider.LiteDb, DataSourceProvider.Cosmos];

    /// <summary>
    /// A document database's store type for an ObjectId held as text (Ternary.Data's
    /// <c>DbColumnAttribute.ObjectId</c>): the property is a String of 24 hex digits.
    /// </summary>
    public const string ObjectIdStoreType = "objectId";

    /// <summary>
    /// Whether a database keeps documents (MongoDB, LiteDB, Azure Cosmos DB): collections (Cosmos DB's
    /// containers) rather than tables, read by sampling, whose documents can embed others and hold lists of values.
    /// </summary>
    public static bool IsDocumentDatabase(DataSourceProvider? provider)
        => provider is DataSourceProvider.MongoDb or DataSourceProvider.LiteDb or DataSourceProvider.Cosmos;

    /// <summary>The field a document database keys its documents by: <c>_id</c>, or Azure Cosmos DB's <c>id</c>.</summary>
    public static string DocumentKey(DataSourceProvider? provider) => provider == DataSourceProvider.Cosmos ? "id" : "_id";

    /// <summary>The providers as people know them, listed: "SQL Server, PostgreSQL, …, LiteDB and Azure Cosmos DB".</summary>
    public static string ProviderNames => string.Join(", ", DatabaseProviders.SkipLast(1).Select(ProviderName)) + " and " + ProviderName(DatabaseProviders[^1]);

    /// <summary>
    /// The Vault secret a new Database Data Source's connection string goes in, named like its
    /// record interface: "Sales Database" (<c>ISalesDatabase</c>) → <c>SalesDatabase.ConnectionString</c>.
    /// </summary>
    public static string DefaultSecret(string name)
        => InterfaceName(name) is { Length: > 1 } found ? $"{found[1..]}.ConnectionString" : "ConnectionString";

    /// <summary>A provider as people know it.</summary>
    public static string ProviderName(DataSourceProvider provider) => provider switch
    {
        DataSourceProvider.MsSql => "SQL Server",
        DataSourceProvider.PgSql => "PostgreSQL",
        DataSourceProvider.MySql => "MySQL",
        DataSourceProvider.Sqlite => "SQLite",
        DataSourceProvider.MongoDb => "MongoDB",
        DataSourceProvider.LiteDb => "LiteDB",
        DataSourceProvider.DuckDb => "DuckDB",
        DataSourceProvider.Snowflake => "Snowflake",
        DataSourceProvider.Cosmos => "Azure Cosmos DB",
        _ => provider.ToString()
    };

    private static void ValidateConnection(DatabaseConnection? database, string name, string path, List<ModelIssue> issues)
    {
        if (database is null)
        {
            issues.Add(new ModelIssue($"{path}.database", $"{name}: say which database it connects to."));
            return;
        }
        if (!DatabaseProviders.Contains(database.Provider))
            issues.Add(new ModelIssue($"{path}.database.provider", $"{name}: Gears connects to {ProviderNames} databases, not {ProviderName(database.Provider)}."));
        if (!Vault.ProjectVault.IsSecretName(database.Secret.Trim()))
            issues.Add(new ModelIssue($"{path}.database.secret", $"{name}: the Vault secret's name starts with a letter and has only letters, digits, dots, dashes, underscores and colons, in at most 100 characters."));
        if (database.Connector is { } connector && !string.IsNullOrWhiteSpace(connector) && !Connectors.DatabaseLocation.IsKind(connector.Trim()))
            issues.Add(new ModelIssue($"{path}.database.connector", $"{name}: a connector's database kind has only letters, digits, dots, dashes and underscores."));
        if (!string.IsNullOrWhiteSpace(database.Credential) && !Vault.ProjectVault.IsSecretName(database.Credential.Trim()))
            issues.Add(new ModelIssue($"{path}.database.credential", $"{name}: the credential's name starts with a letter and has only letters, digits, dots, dashes, underscores and colons, in at most 100 characters."));
    }

    private static DatabaseConnection? Copy(DatabaseConnection? database)
        => database is null ? null : new DatabaseConnection
        {
            Provider = database.Provider, ReadOnly = database.ReadOnly, Secret = database.Secret, Connector = database.Connector, Credential = database.Credential
        };

    private static readonly char[] SheetNameCharacters = [':', '\\', '/', '?', '*', '[', ']'];

    private static string Read(DataSourceOptions source)
        => (source.Model is { } one ? [one] : source.Models ?? []) switch
        {
            [] => string.Empty,
            [var m] => $", read as {m.Name} ({m.Properties.Count} columns)",
            var models => $", read as {string.Join(", ", models.Select(m => m.Name))}"
        };

    private static RecordModel Copy(RecordModel model) => JsonSerializer.Deserialize<RecordModel>(JsonSerializer.Serialize(model, Json), Json)!;

    private static string? Blank(string? text) => string.IsNullOrWhiteSpace(text) ? null : text.Trim();
}
