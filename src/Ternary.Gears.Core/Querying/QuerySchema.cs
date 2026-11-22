using Ternary.Data;
using Ternary.Data.Query;
using Ternary.Gears.Modeling;

namespace Ternary.Gears.Querying;

/// <summary>A queryable model.</summary>
/// <param name="Source">The model as a query source.</param>
/// <param name="Relations">The relationships a query of it can join along (<see cref="QueryRelations.Of"/>).</param>
public sealed record QuerySourceInfo(QuerySource Source, IReadOnlyList<QueryRelation> Relations);

/// <summary>Turns a project's model into query sources, with the names and types Ternary.Data stores.</summary>
public static class QuerySchema
{
    /// <summary>
    /// Every model of <paramref name="document"/>: its <c>Id</c>, value properties and the foreign
    /// keys it holds (<see cref="ModelMapper.ForeignKeysOf"/>: <c>CustomerId</c>, and <c>OrderId</c>
    /// for a single-sided <c>Order.Lines</c>), under their stored names.
    /// </summary>
    /// <param name="document">The project's model.</param>
    /// <param name="provider">Its database's provider.</param>
    /// <param name="joinTables">The join tables its database has (<see cref="JoinTables.Parse"/>), for joins along many-to-manys; none without.</param>
    public static IReadOnlyList<QuerySourceInfo> Build(ModelDocument document, DataSourceProvider provider, IReadOnlyList<JoinTable>? joinTables = null)
    {
        // Document databases keep the key in _id.
        var idName = provider is DataSourceProvider.MongoDb or DataSourceProvider.LiteDb ? "_id" : "Id";
        // External Data Sources' models aren't in the Project Database: see DataSourceLoads and DatabaseReads.
        return [.. from record in document.Models
                   where record.Name.Length > 0 && record.Source is null
                   select new QuerySourceInfo(new QuerySource(record.Name, record.StoredName ?? record.Name,
                   [
                       new QueryField("Id", idName, QueryFieldType.Key, Nullable: false),
                       .. record.Properties.Where(p => p.Name.Length > 0)
                           .Select(p => new QueryField(p.Name, p.StoredName ?? p.Name, FieldType(p.Type), p.Nullable)),
                       .. ModelMapper.ForeignKeysOf(document, record).Select(k => k.Name).Distinct()
                           .Select(key => new QueryField(key, key, QueryFieldType.Key))
                   ]), QueryRelations.Of(document, record.Name, joinTables ?? []))];
    }

    /// <summary>
    /// The datasets of <paramref name="document"/> as query sources, which queries join (a
    /// dataset property's values): <c>Id</c>, <c>Order</c>, <c>Value</c>, <c>DisplayValue</c> and <c>Retired</c>.
    /// </summary>
    public static IReadOnlyList<QuerySource> Datasets(ModelDocument document, DataSourceProvider provider)
        => [.. Build(new ModelDocument { Models = [.. document.Datasets.Where(d => d.Name.Length > 0).Select(Modeling.Datasets.Record)] }, provider)
            .Select(s => s.Source)];

    /// <summary>
    /// A Database Data Source's model as a query source: its table (in its schema), and each
    /// property its column, typed as the model has it. It has no <c>Id</c>: its keys are its own
    /// columns. What Check again marked missing is left out.
    /// </summary>
    /// <remarks>
    /// A document database's model (MongoDB, LiteDB) is its collection: an ObjectId held as text
    /// is matched as one (a key), and lists of values and embedded models aren't fields to
    /// filter or sort on.
    /// </remarks>
    public static QuerySource ForDatabase(RecordModel model)
        => new(model.Name, model.StoredName ?? model.Name,
            [.. model.Properties.Where(p => p.Name.Length > 0 && !p.Missing && !p.Array)
                .Select(p => new QueryField(p.Name, p.StoredName ?? p.Name, IsObjectId(p) ? QueryFieldType.Key : FieldType(p.Type), p.Nullable))],
            model.Schema);

    /// <summary>Whether a document database's property is an ObjectId held as text (<c>[DbColumn(TypeName = "objectId")]</c>).</summary>
    public static bool IsObjectId(PropertyModel property)
        => property.Type == PropertyType.String && string.Equals(property.StoreType, ExternalDataSources.ObjectIdStoreType, StringComparison.OrdinalIgnoreCase);

    /// <summary>The dialect a provider's queries are written in.</summary>
    /// <exception cref="GearsException">The provider can't be queried.</exception>
    public static QueryDialect DialectOf(DataSourceProvider provider) => provider switch
    {
        DataSourceProvider.PgSql => QueryDialect.PostgreSql,
        DataSourceProvider.MsSql => QueryDialect.SqlServer,
        DataSourceProvider.MySql => QueryDialect.MySql,
        DataSourceProvider.SqlLite => QueryDialect.Sqlite,
        DataSourceProvider.MongoDb => QueryDialect.MongoDb,
        DataSourceProvider.LiteDb => QueryDialect.LiteDb,
        _ => throw new GearsException(GearsError.Validation, $"{provider} databases can't be queried.")
    };

    internal static QueryFieldType FieldType(PropertyType type) => type switch
    {
        PropertyType.Int or PropertyType.Long => QueryFieldType.Integer,
        PropertyType.Decimal => QueryFieldType.Decimal,
        PropertyType.Double => QueryFieldType.Double,
        PropertyType.Bool => QueryFieldType.Boolean,
        PropertyType.DateTime => QueryFieldType.DateTime,
        PropertyType.Date => QueryFieldType.Date,
        PropertyType.Time => QueryFieldType.Time,
        PropertyType.Guid => QueryFieldType.Guid,
        _ => QueryFieldType.Text
    };
}
