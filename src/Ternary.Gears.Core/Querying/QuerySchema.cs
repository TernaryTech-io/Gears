using Ternary.Data;
using Ternary.Data.Query;
using Ternary.Gears.Modeling;

namespace Ternary.Gears.Querying;

/// <summary>A queryable model and the category it's in.</summary>
/// <param name="Category">The category's name.</param>
/// <param name="Source">The model as a query source.</param>
public sealed record QuerySourceInfo(string Category, QuerySource Source);

/// <summary>Turns a project's model into query sources, with the names and types Ternary.Data stores.</summary>
public static class QuerySchema
{
    /// <summary>
    /// Every model of <paramref name="document"/>: its <c>Id</c>, value properties and has-one
    /// relations' foreign keys (<c>OrderId</c>), under their stored names.
    /// </summary>
    public static IReadOnlyList<QuerySourceInfo> Build(ModelDocument document, DataSourceProvider provider)
    {
        // Document databases keep the key in _id.
        var idName = provider is DataSourceProvider.MongoDb or DataSourceProvider.LiteDb ? "_id" : "Id";
        return [.. from category in document.Categories
                   from record in category.Models
                   where record.Name.Length > 0
                   select new QuerySourceInfo(category.Name, new QuerySource(record.Name, record.StoredName ?? record.Name,
                   [
                       new QueryField("Id", idName, QueryFieldType.Key, Nullable: false),
                       .. record.Properties.Where(p => p.Name.Length > 0)
                           .Select(p => new QueryField(p.Name, p.StoredName ?? p.Name, FieldType(p.Type), p.Nullable)),
                       .. record.Relations.Select(ModelMapper.ForeignKeyOf).OfType<string>()
                           .Select(key => new QueryField(key, key, QueryFieldType.Key))
                   ]))];
    }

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

    private static QueryFieldType FieldType(PropertyType type) => type switch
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
