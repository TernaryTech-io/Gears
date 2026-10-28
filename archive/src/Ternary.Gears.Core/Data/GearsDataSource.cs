using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Ternary.Data;
using Ternary.Data.LiteDb;
using Ternary.Data.MongoDb;
using Ternary.Data.MsSql;
using Ternary.Data.PgSql;
using Ternary.Data.SqlLite;
using Ternary.Gears.Models;

namespace Ternary.Gears.Data;

[DataSourceProvider(DataSourceProvider.LiteDb)]
public sealed class GearsLiteDbDataSource : LiteDbDataSource<GearsLiteDbDataSource, IGearsDbRecord>, IGearsDataSource
{
    public GearsLiteDbDataSource(LiteDbOptions options, DatabaseSettings settings, ILogger logger)
        : base(options, settings, logger)
    {

    }
    public IQueryable<WorkBatch> Batches => db.GetCollection<WorkBatch>().AsQueryable();
    public IQueryable<WorkItem> Items => db.GetCollection<WorkItem>().AsQueryable();
    public IQueryable<ExecutionLog> ExecutionLogs => db.GetCollection<ExecutionLog>().AsQueryable();
    public IQueryable<ReviewItem> ReviewItems => db.GetCollection<ReviewItem>().AsQueryable();
}

[DataSourceProvider(DataSourceProvider.MongoDb)]
public sealed class GearsMongoDbDataSource : MongoDbDataSource<GearsMongoDbDataSource, IGearsDbRecord>, IGearsDataSource
{   
    public GearsMongoDbDataSource(DatabaseSettings settings, DbContextOptions options, ILogger logger) : base(settings, options, logger)
    {

    }
    public IQueryable<WorkBatch> Batches => Set<WorkBatch>().AsNoTracking();
    public IQueryable<WorkItem> Items => Set<WorkItem>().AsNoTracking();
    public IQueryable<ExecutionLog> ExecutionLogs => Set<ExecutionLog>().AsNoTracking();
    public IQueryable<ReviewItem> ReviewItems => Set<ReviewItem>().AsNoTracking();
}

[DataSourceProvider(DataSourceProvider.SqlLite)]
public sealed class GearsSqlLiteDataSource : SqlLiteDataSource<GearsSqlLiteDataSource, IGearsDbRecord>, IGearsDataSource
{
    public GearsSqlLiteDataSource(DatabaseSettings settings, DbContextOptions options, ILogger logger) : base(settings, options, logger)
    {

    }
    public IQueryable<WorkBatch> Batches => Set<WorkBatch>().AsNoTracking();
    public IQueryable<WorkItem> Items => Set<WorkItem>().AsNoTracking();
    public IQueryable<ExecutionLog> ExecutionLogs => Set<ExecutionLog>().AsNoTracking();
    public IQueryable<ReviewItem> ReviewItems => Set<ReviewItem>().AsNoTracking();
}

[DataSourceProvider(DataSourceProvider.PgSql)]
public sealed class GearsPgSqlDataSource : PgSqlDataSource<GearsPgSqlDataSource, IGearsDbRecord>, IGearsDataSource
{
    
    public GearsPgSqlDataSource(DatabaseSettings settings, DbContextOptions options, ILogger logger) : base(settings, options, logger)
    {

    }
    public IQueryable<WorkBatch> Batches => Set<WorkBatch>();
    public IQueryable<WorkItem> Items => Set<WorkItem>();
    public IQueryable<ExecutionLog> ExecutionLogs => Set<ExecutionLog>();
    public IQueryable<ReviewItem> ReviewItems => Set<ReviewItem>();
}

[DataSourceProvider(DataSourceProvider.MsSql)]
public sealed class GearsMsSqlDataSource : MsSqlDataSource<GearsMsSqlDataSource, IGearsDbRecord>, IGearsDataSource
{
    public GearsMsSqlDataSource(DatabaseSettings settings, DbContextOptions options, ILogger logger) : base(settings, options, logger)
    {
        
    }
    public IQueryable<WorkBatch> Batches => Set<WorkBatch>();
    public IQueryable<WorkItem> Items => Set<WorkItem>();
    public IQueryable<ExecutionLog> ExecutionLogs => Set<ExecutionLog>();
    public IQueryable<ReviewItem> ReviewItems => Set<ReviewItem>();
}
