using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Ternary.Data;
using Ternary.Data.LiteDb;
using Ternary.Data.MongoDb;
using Ternary.Data.MsSql;
using Ternary.Data.MySql;
using Ternary.Data.PgSql;
using Ternary.Data.SqlLite;
using Ternary.Gears.Records;

namespace Ternary.Gears.Data;

// One data source and provider per supported provider. Ternary.Data finds them by the record
// interface's assembly, so they must stay in this assembly next to IGearsRecord.

/// <summary>The Gears database on SQLite.</summary>
public class GearsSqlLiteDb(DatabaseSettings settings, DbContextOptions options, ILogger logger)
    : SqlLiteDataSource<GearsSqlLiteDb, IGearsRecord>(settings, options, logger);

/// <summary>The Gears provider on SQLite.</summary>
public class GearsSqlLiteProvider(ILogger<GearsSqlLiteProvider> logger, SqlLiteDataSourceFactory factory)
    : SqlLiteProvider<GearsSqlLiteDb, IGearsRecord>(logger, factory);

/// <summary>The Gears database on SQL Server.</summary>
public class GearsMsSqlDb(DatabaseSettings settings, DbContextOptions options, ILogger logger)
    : MsSqlDataSource<GearsMsSqlDb, IGearsRecord>(settings, options, logger);

/// <summary>The Gears provider on SQL Server.</summary>
public class GearsMsSqlProvider(ILogger<GearsMsSqlProvider> logger, MsSqlDataSourceFactory factory)
    : MsSqlDataSourceProvider<GearsMsSqlDb, IGearsRecord>(logger, factory);

/// <summary>The Gears database on PostgreSQL.</summary>
public class GearsPgSqlDb(DatabaseSettings settings, DbContextOptions options, ILogger logger)
    : PgSqlDataSource<GearsPgSqlDb, IGearsRecord>(settings, options, logger);

/// <summary>The Gears provider on PostgreSQL.</summary>
public class GearsPgSqlProvider(ILogger<GearsPgSqlProvider> logger, PgSqlDataSourceFactory factory)
    : PgSqlDataProvider<GearsPgSqlDb, IGearsRecord>(logger, factory);

/// <summary>The Gears database on MySQL.</summary>
public class GearsMySqlDb(DatabaseSettings settings, DbContextOptions options, ILogger logger)
    : MySqlDataSource<GearsMySqlDb, IGearsRecord>(settings, options, logger);

/// <summary>The Gears provider on MySQL.</summary>
public class GearsMySqlProvider(ILogger<GearsMySqlProvider> logger, MySqlDataSourceFactory factory)
    : MySqlDataSourceProvider<GearsMySqlDb, IGearsRecord>(logger, factory);

/// <summary>The Gears database on MongoDB.</summary>
public class GearsMongoDb(DatabaseSettings settings, DbContextOptions options, ILogger logger)
    : MongoDbDataSource<GearsMongoDb, IGearsRecord>(settings, options, logger);

/// <summary>The Gears provider on MongoDB.</summary>
public class GearsMongoProvider(ILogger<GearsMongoProvider> logger, MongoDbDataSourceFactory factory)
    : MongoDbDataProvider<GearsMongoDb, IGearsRecord>(logger, factory);

/// <summary>The Gears database on LiteDB.</summary>
public class GearsLiteDb(LiteDbOptions options, DatabaseSettings settings, ILogger logger)
    : LiteDbDataSource<GearsLiteDb, IGearsRecord>(options, settings, logger);

/// <summary>The Gears provider on LiteDB.</summary>
public class GearsLiteDbProvider(ILogger<GearsLiteDbProvider> logger, LiteDbDataSourceFactory factory)
    : LiteDbDataProvider<GearsLiteDb, IGearsRecord>(logger, factory);
