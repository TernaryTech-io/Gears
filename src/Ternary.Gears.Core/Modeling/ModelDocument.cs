using System.Text.Json.Serialization;
using Ternary.Data.Types;

namespace Ternary.Gears.Modeling;

/// <summary>
/// What the model designer edits: a project's models, properties and relations. Every model
/// implements the project's base interface (<c>IOnlineShop</c> for "Online Shop").
/// It's a view of the spec (<c>.gears/model.json</c>), not a second source of truth: reading
/// builds it from the spec, and saving merges it back, keeping whatever the designer doesn't
/// show (developers' attributes, methods).
/// </summary>
/// <remarks>
/// Every item carries <c>OriginalName</c>: its name in the spec it was read from, or
/// <see langword="null"/> when it's new. That's how a rename is told apart from a delete plus an
/// add, which would lose data.
/// </remarks>
public sealed class ModelDocument
{
    /// <summary>The commit the document was read at. Saving is refused if the project has moved on.</summary>
    public string? BaseCommit { get; set; }

    /// <summary>
    /// The project's base interface, which every model implements (<c>IOnlineShop</c>). The server
    /// sets it from the project; read from a spec, it's the spec's record interface when it has
    /// exactly one.
    /// </summary>
    public string? Interface { get; set; }

    /// <summary>The models.</summary>
    public List<RecordModel> Models { get; set; } = [];

    /// <summary>
    /// The datasets: lists of values that models' relations choose from. Each is a record class
    /// with <c>Order</c> and <c>Value</c>; its options are kept in <c>.gears/datasets.json</c>.
    /// </summary>
    public List<DatasetModel> Datasets { get; set; } = [];

    /// <summary>
    /// The external data sources: files (CSV and XLSX) the project's app reads as data, and other
    /// databases it connects to. A CSV file has one model in <see cref="Models"/> (its
    /// <see cref="RecordModel.Source"/>), a workbook one per sheet, a database one per table; they're
    /// kept in <c>.gears/datasources.json</c>, each environment's file in its Project Database, and
    /// each environment's connection string in its Vault.
    /// </summary>
    public List<DataSourceModel> DataSources { get; set; } = [];
}

/// <summary>An external data source: a file the app reads as data (see <c>ExternalDataSources</c>).</summary>
public sealed class DataSourceModel
{
    /// <summary>Its name, as people know it ("Customer List"); its model's interface is <c>I</c> plus it in PascalCase.</summary>
    public string Name { get; set; } = string.Empty;

    /// <summary>The name it had when read; <see langword="null"/> when new.</summary>
    public string? OriginalName { get; set; }

    /// <summary>What the data is, and where it comes from.</summary>
    public string? Description { get; set; }

    /// <summary>What kind of file it is.</summary>
    public DataSourceKind Kind { get; set; } = DataSourceKind.Csv;

    /// <summary>How a CSV file is read; set for <see cref="DataSourceKind.Csv"/>.</summary>
    public CsvSettings? Csv { get; set; }

    /// <summary>The name of the file it was made from (each environment uploads its own).</summary>
    public string? FileName { get; set; }

    /// <summary>The file's columns when it was made, in order: the headers, or <c>Header0</c>, <c>Header1</c>, ….</summary>
    public List<string> Columns { get; set; } = [];

    /// <summary>How an XLSX workbook is read; set for <see cref="DataSourceKind.Xlsx"/>.</summary>
    public XlsxSettings? Xlsx { get; set; }

    /// <summary>An XLSX workbook's sheets when it was made, with their columns: each model reads one (<see cref="RecordModel.Sheet"/>).</summary>
    public List<DataSourceSheet> Sheets { get; set; } = [];

    /// <summary>How a database is reached; set for <see cref="DataSourceKind.Database"/>.</summary>
    public DatabaseConnection? Database { get; set; }
}

/// <summary>
/// A Database Data Source's connection: the database, whether the project only reads it, and the
/// Vault secret holding each environment's connection (never in git): a connection string, or a
/// connector's settings that resolve one (Connectors C4). See Gears-Plan.md,
/// "Database Data Sources".
/// </summary>
public sealed class DatabaseConnection
{
    /// <summary>The database's provider.</summary>
    [JsonConverter(typeof(JsonStringEnumConverter<Ternary.Data.DataSourceProvider>))]
    public Ternary.Data.DataSourceProvider Provider { get; set; } = Ternary.Data.DataSourceProvider.MsSql;

    /// <summary>A Read-Only Data Source: no creates, updates or deletes, anywhere.</summary>
    public bool ReadOnly { get; set; } = true;

    /// <summary>
    /// The Vault secret with each environment's connection: one name, each environment's own value.
    /// Without <see cref="Connector"/>, the connection string; with it, the connector's settings
    /// as JSON (<see cref="Connectors.DatabaseLocation"/>).
    /// </summary>
    public string Secret { get; set; } = string.Empty;

    /// <summary>The database kind of the connector that resolves the connection (<c>AzureSqlEntra</c>); null for a connection string.</summary>
    public string? Connector { get; set; }

    /// <summary>The Vault name of the credential the connector signs in with, the same in every environment; null when its kind needs none.</summary>
    public string? Credential { get; set; }
}

/// <summary>A workbook's sheet when its data source was made: its name and columns, in order.</summary>
public sealed class DataSourceSheet
{
    /// <summary>The sheet's name.</summary>
    public string Name { get; set; } = string.Empty;

    /// <summary>Its headers by position; a blank header is its column's letter.</summary>
    public List<string> Columns { get; set; } = [];
}

/// <summary>How an XLSX workbook is read, as the Spreadsheet provider reads it.</summary>
public sealed class XlsxSettings
{
    /// <summary>The 1-based header row of sheets without an Excel Table (a table uses its own); rows above it are skipped.</summary>
    public int HeaderRow { get; set; } = 1;
}

/// <summary>The kinds of external data source.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<DataSourceKind>))]
public enum DataSourceKind
{
    /// <summary>A CSV file: one model, a row per record.</summary>
    Csv,
    /// <summary>An Excel workbook: a sheet per model.</summary>
    Xlsx,
    /// <summary>Another database, connected live: a table or view per model.</summary>
    Database
}

/// <summary>
/// How a CSV file is read: the Csv library's <c>CsvOptions</c>, one field each, minus <c>SkipRow</c>
/// (empty rows and rows starting with # are skipped) and the header comparer.
/// </summary>
public sealed class CsvSettings
{
    /// <summary>Rows before the header row, such as a title.</summary>
    public int RowsToSkip { get; set; }

    /// <summary>The character between values; empty detects it from the header row.</summary>
    public string? Separator { get; set; }

    /// <summary>Whether spaces around values are removed.</summary>
    public bool TrimData { get; set; }

    /// <summary>Whether the first row is the header; without one, columns are Header0, Header1, ….</summary>
    public CsvHeaderMode HeaderMode { get; set; } = CsvHeaderMode.HeaderPresent;

    /// <summary>Whether every row must have as many values as the header.</summary>
    public bool ValidateColumnCount { get; set; }

    /// <summary>Whether a missing value reads as empty rather than an error.</summary>
    public bool ReturnEmptyForMissingColumn { get; set; }

    /// <summary>Groups of names for one column, such as Qty and Quantity.</summary>
    public List<List<string>> Aliases { get; set; } = [];

    /// <summary>Whether a quoted value can span lines.</summary>
    public bool AllowNewLineInEnclosedFieldValues { get; set; }

    /// <summary>Whether <c>"</c> escapes a quote, besides <c>""</c>.</summary>
    public bool AllowBackSlashToEscapeQuote { get; set; }

    /// <summary>Whether single quotes enclose values too.</summary>
    public bool AllowSingleQuoteToEncloseFieldValues { get; set; }

    /// <summary>Whether values can be enclosed in quotes; otherwise quotes are plain characters.</summary>
    public bool AllowEnclosedFieldValues { get; set; } = true;

    /// <summary>Whether duplicate headers are renamed (A, A2) rather than an error.</summary>
    public bool AutoRenameHeaders { get; set; } = true;

    /// <summary>The new line written into values that span lines; empty for the system's.</summary>
    public string? NewLine { get; set; }
}

/// <summary>Whether a CSV file's first row is its header.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<CsvHeaderMode>))]
public enum CsvHeaderMode
{
    /// <summary>The first row names the columns.</summary>
    HeaderPresent,
    /// <summary>There's no header row.</summary>
    HeaderAbsent
}

/// <summary>
/// A dataset: a list of values, such as a ticket's priorities, that properties choose from. A
/// relation to it is a has one (select one) or a one-sided many-to-many (multi-select).
/// </summary>
public sealed class DatasetModel
{
    /// <summary>The C# class name.</summary>
    public string Name { get; set; } = string.Empty;

    /// <summary>The name it had when read; <see langword="null"/> when new.</summary>
    public string? OriginalName { get; set; }

    /// <summary>What it's for.</summary>
    public string? Description { get; set; }

    /// <summary>The value's type: <see cref="PropertyType.String"/>, or a number type.</summary>
    public PropertyType ValueType { get; set; } = PropertyType.String;

    /// <summary>Whether a property using it holds several values (multi-select) rather than one.</summary>
    public bool Multiple { get; set; }

    /// <summary>Whether app users can add a value from a form, beside picking one.</summary>
    public bool AllowNew { get; set; }

    /// <summary>Whether promoting copies its values to the next environment.</summary>
    public bool PromoteValues { get; set; }

    /// <summary>How its values are kept in order: by the list's order, or sorted by the data or display value.</summary>
    public DatasetSort Sort { get; set; }

    /// <summary>
    /// Its values, in order: kept with the schema and written to the database when the model is
    /// saved (and, with <see cref="PromoteValues"/>, when it's promoted). Values app users add
    /// stay in the database alongside them.
    /// </summary>
    public List<DatasetValue> Values { get; set; } = [];
}

/// <summary>How a dataset keeps its values in order.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<DatasetSort>))]
public enum DatasetSort
{
    /// <summary>The list's order, as set by dragging.</summary>
    None,
    /// <summary>By the data value, smallest first.</summary>
    ValueAscending,
    /// <summary>By the data value, largest first.</summary>
    ValueDescending,
    /// <summary>By the display value, A to Z.</summary>
    DisplayAscending,
    /// <summary>By the display value, Z to A.</summary>
    DisplayDescending
}

/// <summary>A dataset's value: its data value as text (numbers in invariant form), and what people see.</summary>
public sealed class DatasetValue
{
    /// <summary>The data value: what's stored and compared, of the dataset's type.</summary>
    public string Value { get; set; } = string.Empty;

    /// <summary>What people see; <see langword="null"/> or empty for the data value as text.</summary>
    public string? Display { get; set; }

    /// <summary>The value it had when read; <see langword="null"/> when new. A change is a rename: records using it keep it.</summary>
    public string? OriginalValue { get; set; }
}

/// <summary>A model: one record type and its table or collection.</summary>
public sealed class RecordModel
{
    /// <summary>The C# class name.</summary>
    public string Name { get; set; } = string.Empty;

    /// <summary>The name it had when read; <see langword="null"/> when new.</summary>
    public string? OriginalName { get; set; }

    /// <summary>What it's for.</summary>
    public string? Description { get; set; }

    /// <summary>The stored table name when it differs from <see cref="Name"/> (kept by renames). Read-only.</summary>
    public string? StoredName { get; set; }

    /// <summary>
    /// The record interface it implemented when read (<c>IOnlineShop</c>); <see langword="null"/>
    /// when new. Read-only: projects from before categories were removed can have several, which
    /// saving merges into the project's base interface.
    /// </summary>
    public string? Interface { get; set; }

    /// <summary>The external data source it reads (<see cref="DataSourceModel.Name"/>); <see langword="null"/> for the Project Database.</summary>
    public string? Source { get; set; }

    /// <summary>For an XLSX data source's model: the sheet it reads (the generated <c>[DbTable]</c>).</summary>
    public string? Sheet { get; set; }

    /// <summary>For a database's model: its table's schema (<c>dbo</c>, <c>public</c>, <c>crm</c>); <see langword="null"/> for the default.</summary>
    public string? Schema { get; set; }

    /// <summary>For a database's model: it reads a view. Without a key it's read-only.</summary>
    public bool View { get; set; }

    /// <summary>
    /// For a database's model: Check again didn't find its table. It's kept, so pages and the API
    /// that use it aren't changed unseen; nothing reads it until the table is back or it's removed.
    /// </summary>
    public bool Missing { get; set; }

    /// <summary>
    /// For a document database's model (MongoDB, LiteDB): a part of another model's documents (an
    /// order's address, its lines), saved inside them, not a collection of its own. It has no
    /// key, no <see cref="StoredName"/>, and isn't queried, listed or given routes by itself; the
    /// models that embed it name it with <see cref="RelationKind.EmbedsOne"/> or
    /// <see cref="RelationKind.EmbedsMany"/>.
    /// </summary>
    public bool Embedded { get; set; }

    /// <summary>
    /// A shape (Automation): a structure only, such as a pipeline's target. It has a class but no
    /// table, migrations, routes or forms; <c>.gears/shapes.json</c> keeps it (see <c>Shapes</c>).
    /// Not written when false, so the files that keep other models (<c>.gears/datasources.json</c>) don't change.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool Shape { get; set; }

    /// <summary>
    /// A file type (File-Storage-Plan S5): its records describe files in the catalog, one per
    /// file, each keyed by the file's id (<c>[DbFileType]</c> on the class). A file names its type
    /// by the model's name; one with none is Unclassified.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool FileType { get; set; }

    /// <summary>
    /// A file type's File Category (File-Storage-Plan S6b step 2), by name: every file type is in
    /// one of the project's. Kept in <c>.gears/file-categories.json</c>, not in the spec. Null for
    /// a model that isn't a file type.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? FileCategory { get; set; }

    /// <summary>
    /// For an External Data Source's model: the Project Database model it was added as (Add to the
    /// Project Database), with its own class and table. The Data Source node writes the records it
    /// reads there, as the source records. Null for none (and not written then).
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? ProjectModel { get; set; }

    /// <summary>The scalar and array properties.</summary>
    public List<PropertyModel> Properties { get; set; } = [];

    /// <summary>The relations to other models.</summary>
    public List<RelationModel> Relations { get; set; } = [];
}

/// <summary>What short text must look like (DataAnnotations).</summary>
[JsonConverter(typeof(JsonStringEnumConverter<TextCheck>))]
public enum TextCheck
{
    /// <summary><c>[EmailAddress]</c>.</summary>
    Email,
    /// <summary><c>[Phone]</c>.</summary>
    Phone,
    /// <summary><c>[Url]</c>.</summary>
    Url,
    /// <summary><c>[RegularExpression]</c> with <see cref="PropertyModel.Pattern"/>.</summary>
    Pattern
}

/// <summary>What a long text holds, which decides how apps edit and show it (<c>[DataType]</c>).</summary>
[JsonConverter(typeof(JsonStringEnumConverter<TextFormat>))]
public enum TextFormat
{
    /// <summary>Plain text over several lines (<c>[DataType(DataType.MultilineText)]</c>).</summary>
    Plain,
    /// <summary>Markdown, edited with a rich text editor (<c>[DataType("Markdown")]</c>).</summary>
    Markdown,
    /// <summary>Source code, edited with a code editor (<c>[DataType("Code")]</c>).</summary>
    Code,
    /// <summary>JSON, edited with a code editor and stored in a JSON column where the database has one (<c>[DataType("Json")]</c>).</summary>
    Json
}

/// <summary>A property's value type.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<PropertyType>))]
public enum PropertyType
{
    /// <summary><c>string</c>.</summary>
    String,
    /// <summary><c>int</c>.</summary>
    Int,
    /// <summary><c>long</c>.</summary>
    Long,
    /// <summary><c>decimal</c>: money and exact amounts.</summary>
    Decimal,
    /// <summary><c>double</c>.</summary>
    Double,
    /// <summary><c>bool</c>.</summary>
    Bool,
    /// <summary><c>DateTime</c>.</summary>
    DateTime,
    /// <summary><c>DateOnly</c>.</summary>
    Date,
    /// <summary><c>TimeOnly</c>.</summary>
    Time,
    /// <summary><c>Guid</c>.</summary>
    Guid
}

/// <summary>A scalar property and the settings the designer manages.</summary>
public sealed class PropertyModel
{
    /// <summary>The C# property name.</summary>
    public string Name { get; set; } = string.Empty;

    /// <summary>
    /// For a file data source's model: the column it reads, by position (<c>[DbColumn(n)]</c>), so
    /// renaming it keeps the column.
    /// </summary>
    public int? Column { get; set; }

    /// <summary>The name it had when read; <see langword="null"/> when new.</summary>
    public string? OriginalName { get; set; }

    /// <summary>The value type; for an array, the type of each item.</summary>
    public PropertyType Type { get; set; } = PropertyType.String;

    /// <summary>
    /// A list of values (<c>List&lt;T&gt;</c>) stored with the record (<c>[DbHasMany(StoreAsCollection = true)]</c>)
    /// rather than one value. Arrays are never null, and take no length, precision or default.
    /// </summary>
    public bool Array { get; set; }

    /// <summary>Long text: unlimited text and what it holds. <see langword="null"/> for short text and other types.</summary>
    public TextFormat? TextFormat { get; set; }

    /// <summary>
    /// A file kept in File Storage (<c>[DataType(DataType.Upload)]</c> on a string): the value is
    /// the stored file's id, name, size and type, as JSON.
    /// </summary>
    public bool File { get; set; }

    /// <summary>How forms show and check it (<c>.gears/model-forms.json</c>); <see langword="null"/> for the defaults.</summary>
    public PropertyForm? Form { get; set; }

    /// <summary>
    /// The Converters that turn incoming values into its type, tried in turn (<c>.gears/converters.json</c>);
    /// <see langword="null"/> for none. See Gears-Plan.md, "Converters".
    /// </summary>
    public List<PropertyConversion>? Conversions { get; set; }

    /// <summary>
    /// Where it's listed among the model's properties and relations (the class's member order).
    /// <see langword="null"/>: after the others, in list order.
    /// </summary>
    public int? Position { get; set; }

    /// <summary>Whether it can be empty (null).</summary>
    public bool Nullable { get; set; }

    /// <summary><c>[Required]</c>: must have a value (for strings, not empty).</summary>
    public bool Required { get; set; }

    /// <summary><c>[MaxLength]</c>, strings only.</summary>
    public int? MaxLength { get; set; }

    /// <summary><c>[MinLength]</c>, short text only.</summary>
    public int? MinLength { get; set; }

    /// <summary>What short text must look like: an email address, a phone number, a URL, or <see cref="Pattern"/>.</summary>
    public TextCheck? Check { get; set; }

    /// <summary>The regular expression a <see cref="TextCheck.Pattern"/> check matches (<c>[RegularExpression]</c>).</summary>
    public string? Pattern { get; set; }

    /// <summary>What forms say when the pattern doesn't match (its <c>ErrorMessage</c>).</summary>
    public string? PatternMessage { get; set; }

    /// <summary>The least a number, date or time may be, as invariant text (<c>[Range]</c>); <see langword="null"/>: none.</summary>
    public string? Minimum { get; set; }

    /// <summary>The most a number, date or time may be, as invariant text (<c>[Range]</c>); <see langword="null"/>: none.</summary>
    public string? Maximum { get; set; }

    /// <summary>Total digits, decimals only.</summary>
    public int? Precision { get; set; }

    /// <summary>Digits after the point, decimals only.</summary>
    public int? Scale { get; set; }

    /// <summary>The database default, written as text (<c>"0"</c>, <c>"true"</c>, <c>"active"</c>).</summary>
    public string? Default { get; set; }

    /// <summary>The label UIs show (<c>[Display(Name)]</c>).</summary>
    public string? Label { get; set; }

    /// <summary>What it's for (also the XML doc comment).</summary>
    public string? Description { get; set; }

    /// <summary>How UIs display it (<c>[DbFormat]</c>).</summary>
    public DataTypeFormat? Format { get; set; }

    /// <summary>Indexed (<c>[DbIndex]</c>).</summary>
    public bool Indexed { get; set; }

    /// <summary>Indexed and unique.</summary>
    public bool Unique { get; set; }

    /// <summary>The index is in descending order (<c>[DbIndex(IsDecendng = true)]</c>), such as a dataset sorted by it, largest first.</summary>
    public bool IndexDescending { get; set; }

    /// <summary>
    /// For a database's model: its place in the table's primary key, from 0 (<c>[Key(Order = n)]</c>);
    /// <see langword="null"/> when it isn't part of it.
    /// </summary>
    public int? Key { get; set; }

    /// <summary>For a key property: who makes a new record's value (<c>[Key(Generated = …)]</c>).</summary>
    public KeyGenerated? Generated { get; set; }

    /// <summary>For a database's model: the column's type as the database has it (<c>nvarchar(100)</c>). Read-only.</summary>
    public string? StoreType { get; set; }

    /// <summary>
    /// For a database's model: Check again didn't find its column. It's kept for the pages and
    /// forms that use it; it isn't read or written until the column is back or it's removed.
    /// </summary>
    public bool Missing { get; set; }

    /// <summary>The stored column name when it differs from <see cref="Name"/> (kept by renames). Read-only.</summary>
    public string? StoredName { get; set; }
}

/// <summary>Who makes a new record's key (Ternary.Data's <c>KeyGeneration</c>).</summary>
[JsonConverter(typeof(JsonStringEnumConverter<KeyGenerated>))]
public enum KeyGenerated
{
    /// <summary>The database: an identity, a sequence or a default.</summary>
    Database,
    /// <summary>The app gives it.</summary>
    None
}

/// <summary>How a relation's property holds the target.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<RelationKind>))]
public enum RelationKind
{
    /// <summary>One target record (<c>[DbHasOne]</c>).</summary>
    HasOne,
    /// <summary>A list of target records (<c>[DbHasMany]</c>).</summary>
    HasMany,
    /// <summary>A document database's: one embedded model, saved inside the record's document (<c>[DbOwnsOne]</c>).</summary>
    EmbedsOne,
    /// <summary>A document database's: a list of an embedded model, saved inside the record's document (<c>[DbOwnsMany]</c>).</summary>
    EmbedsMany
}

/// <summary>A relation to another model.</summary>
public sealed class RelationModel
{
    /// <summary>The C# property name.</summary>
    public string Name { get; set; } = string.Empty;

    /// <summary>The name it had when read; <see langword="null"/> when new.</summary>
    public string? OriginalName { get; set; }

    /// <summary>One or many.</summary>
    public RelationKind Kind { get; set; }

    /// <summary>The target model's name.</summary>
    public string Target { get; set; } = string.Empty;

    /// <summary>The property on the target that points back, if any.</summary>
    public string? InverseProperty { get; set; }

    /// <summary>
    /// What the other side holds (<c>DbRelationAttribute.InverseRelation</c>). <see langword="null"/>:
    /// worked out from <see cref="Kind"/>: one-sided without an inverse property, otherwise the
    /// inverse of a has-many is one (each order line points to one order) and of a has-one is many.
    /// </summary>
    public InverseKind? InverseRelation { get; set; }

    /// <summary>Has-many only: store the targets inline with the record instead of as linked rows (<c>DbHasMany.StoreAsCollection</c>).</summary>
    public bool StoreAsCollection { get; set; }

    /// <summary>
    /// For a database's model: the property holding the target's key, as the table's foreign key
    /// has it (<c>DbHasOne(ForeignKey = …)</c>).
    /// </summary>
    public string? ForeignKey { get; set; }

    /// <summary>For a database's model: Check again didn't find its foreign key (or its column). Kept, but not read.</summary>
    public bool Missing { get; set; }

    /// <summary>For an embedded relation: the field of the document it's saved in (<c>ship_to</c>), when it differs from <see cref="Name"/>. Read-only.</summary>
    public string? StoredName { get; set; }

    /// <summary>Whether it's an embedded model's (<see cref="RelationKind.EmbedsOne"/>, <see cref="RelationKind.EmbedsMany"/>), saved inside the record.</summary>
    [JsonIgnore]
    public bool Embeds => Kind is RelationKind.EmbedsOne or RelationKind.EmbedsMany;

    /// <summary>Where it's listed among the model's properties and relations; see <see cref="PropertyModel.Position"/>.</summary>
    public int? Position { get; set; }
}

/// <summary>What the other side of a relation holds (mirrors Ternary.Data's <c>DbRelationType</c>).</summary>
[JsonConverter(typeof(JsonStringEnumConverter<InverseKind>))]
public enum InverseKind
{
    /// <summary>The target has a list pointing back.</summary>
    ToMany,
    /// <summary>The target points back to one.</summary>
    ToOne,
    /// <summary>The target doesn't point back.</summary>
    SingleSided
}

/// <summary>
/// A key a model's records hold (<c>ModelMapper.ForeignKeysOf</c>): a has-one's on its own
/// model (<c>Order.CustomerId</c>), or the one a single-sided has many keeps on its target
/// (<c>OrderLine.OrderId</c>, for <c>Order.Lines</c>).
/// </summary>
/// <param name="Name">The key property.</param>
/// <param name="Target">The model (or dataset) it points to.</param>
/// <param name="Model">The model the relation is on.</param>
/// <param name="Relation">The relation.</param>
public sealed record RecordKey(string Name, string Target, string Model, RelationModel Relation)
{
    /// <summary>Whether a single-sided has many on <see cref="Model"/> keeps it (rather than a has-one).</summary>
    public bool Kept => Relation.Kind == RelationKind.HasMany;
}

/// <summary>
/// One of a property's Converters: <see cref="Converter"/> (by name), for values from
/// <see cref="Source"/> (an External Data Source, by name) or, without one, from any source.
/// </summary>
public sealed class PropertyConversion
{
    /// <summary>The Converter's name (Schema › Converters).</summary>
    public string Converter { get; set; } = "";

    /// <summary>The data source it's for; <see langword="null"/> for any.</summary>
    public string? Source { get; set; }
}

/// <summary>
/// How forms show and check a property, beyond what the spec holds. Kept in
/// <c>.gears/model-forms.json</c> by model and property (<c>ModelFormSettings</c>).
/// </summary>
public sealed class PropertyForm
{
    /// <summary>A File property's accepted files: <c>images</c>, <c>documents</c>, or extensions such as <c>.pdf,.docx</c>. <see langword="null"/>: any.</summary>
    public string? Accept { get; set; }

    /// <summary>A File property's largest file, in MB. <see langword="null"/>: its storage's own limit (App files: 100 MB).</summary>
    public int? MaxSize { get; set; }

    /// <summary>
    /// A File property's storage (<c>.gears/storage.json</c>), where its files go; <see langword="null"/>:
    /// App files, the Project Database's own (File-Storage-Plan S3 decision 3).
    /// </summary>
    public string? Storage { get; set; }

    /// <summary>
    /// The input where there's a choice: <c>textArea</c> for short text; <c>stepper</c>, <c>number</c>,
    /// <c>currency</c> or <c>percent</c> for a number. <see langword="null"/>: the kind's own.
    /// </summary>
    public string? Input { get; set; }

    /// <summary>The input's placeholder.</summary>
    public string? Placeholder { get; set; }

    /// <summary>A line under the input.</summary>
    public string? Help { get; set; }

    /// <summary>A text input's mask (0 a digit, a a letter, * either).</summary>
    public string? Mask { get; set; }

    /// <summary>A number's decimals shown.</summary>
    public int? Decimals { get; set; }

    /// <summary>Left out of the forms Gears makes.</summary>
    public bool Hidden { get; set; }

    /// <summary>
    /// Shown but not changed on forms: a Database Data Source's column the app reads but leaves to
    /// the other application. Always so on a Read-Only Data Source.
    /// </summary>
    public bool ReadOnly { get; set; }

    /// <summary>Whether nothing is set (it's left out of the file).</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public bool IsEmpty => string.IsNullOrWhiteSpace(Accept) && MaxSize is null && string.IsNullOrWhiteSpace(Storage) && string.IsNullOrWhiteSpace(Input) && string.IsNullOrWhiteSpace(Placeholder)
        && string.IsNullOrWhiteSpace(Help) && string.IsNullOrWhiteSpace(Mask) && Decimals is null && !Hidden && !ReadOnly;
}
