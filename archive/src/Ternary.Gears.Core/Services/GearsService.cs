using Microsoft.Extensions.Logging;
using Ternary.Data;
using Ternary.Data.LiteDb;
using Ternary.Data.MongoDb;
using Ternary.Data.MsSql;
using Ternary.Data.MySql;
using Ternary.Data.PgSql;
using Ternary.Data.SqlLite;
using Ternary.Gears.Configuration;
using Ternary.Gears.Data;
using Ternary.Gears.Models;

namespace Ternary.Gears.Services;

[DataSourceProvider(DataSourceProvider.LiteDb)]
public class GearsLiteDbService : GearsService<GearsLiteDbDataSource>
{
    public GearsLiteDbService(ILogger<GearsLiteDbService> logger, IDataSourceFactory providerFactory,
        GearsContext context, GearsConfiguration config) : base(logger, providerFactory, context, config)
    {
    }    
    public override IFileStore OpenFileStore()
    {
        return ProviderFactory.OpenFileStore(typeof(LiteDbFileStore));
    }
}

[DataSourceProvider(DataSourceProvider.SqlLite)]
public class GearsSqlLiteService : GearsService<GearsSqlLiteDataSource>
{
    public GearsSqlLiteService(ILogger<GearsSqlLiteService> logger, IDataSourceFactory providerFactory,
        GearsContext context, GearsConfiguration config) : base(logger, providerFactory, context, config)
    {
    }
    public override IFileStore OpenFileStore()
    {
        return ProviderFactory.OpenFileStore(typeof(SqlLiteFileStore));
    }
}

[DataSourceProvider(DataSourceProvider.PgSql)]
public class GearsPgSqlService : GearsService<GearsPgSqlDataSource>
{
    public GearsPgSqlService(ILogger<GearsPgSqlService> logger, IDataSourceFactory providerFactory,
        GearsContext context, GearsConfiguration config) : base(logger, providerFactory, context, config)
    {
    }
    public override IFileStore OpenFileStore()
    {
        return ProviderFactory.OpenFileStore(typeof(PgSqlFileStore));
    }
}

[DataSourceProvider(DataSourceProvider.MsSql)]
public class GearsMsSqlService : GearsService<GearsMsSqlDataSource>
{
    public GearsMsSqlService(ILogger<GearsMsSqlService> logger, IDataSourceFactory providerFactory,
        GearsContext context, GearsConfiguration config) : base(logger, providerFactory, context, config)
    {
    }
    public override IFileStore OpenFileStore()
    {
        return ProviderFactory.OpenFileStore(typeof(MsSqlFileStore));
    }
}

[DataSourceProvider(DataSourceProvider.MySql)]
public class GearsMySqlService : GearsService<GearsMsSqlDataSource>
{
    public GearsMySqlService(ILogger<GearsMsSqlService> logger, IDataSourceFactory providerFactory,
        GearsContext context, GearsConfiguration config) : base(logger, providerFactory, context, config)
    {
    }
    public override IFileStore OpenFileStore()
    {
        return ProviderFactory.OpenFileStore(typeof(MySqlFileStore));
    }
}

[DataSourceProvider(DataSourceProvider.MongoDb)]
public class GearsMongoService : GearsService<GearsMongoDbDataSource>
{
    public GearsMongoService(ILogger<GearsMongoService> logger, IDataSourceFactory providerFactory, 
        GearsContext context, GearsConfiguration config) : base(logger, providerFactory, context, config)
    {
    }
    public override IFileStore OpenFileStore()
    {
        return ProviderFactory.OpenFileStore(typeof(MongoDbFileStore));
    }
}

public abstract class GearsService<TData> : ServiceBase<TData, IGearsDbRecord, Key>, IGearsService
    where TData : class, IGearsDataSource
{
    public GearsService(ILogger<GearsService<TData>> logger, IDataSourceFactory providerFactory, GearsContext context, GearsConfiguration config) :
        base(logger, providerFactory, context, config)
    {
        
    }
    public async Task<bool> QueryWorkExists(WorkStep step)
    {
        using var db = OpenDataSource();
        var work = db.Items
            .Where(i =>
                i.Step == step.Name
                && i.Worker == step.Worker
                && i.Status == ProcessStatus.NotStarted)
            .OrderBy(i => i.Version)
            .ToList();
        if (work.Count > 0)
            return true;
        else
            return false;
    }
    public async Task<bool> QueryWorkExists(IEnumerable<WorkStep> steps)
    {
        List<bool> results = [];
        foreach (var step in steps)
        {
            results.Add(await QueryWorkExists(step));
        }
        return results.Any(b => b == true);
    }
    public Task<IWorkBatch?> QueryForWork(WorkStep step, int? numberOfItems = null)
        => _queryForWork(ProcessStatus.NotStarted, step, numberOfItems);
    public Task<IWorkBatch?> QueryForDelayedWork(WorkStep step, int? numberOfItems = null)
        => _queryForWork(ProcessStatus.Delay, step, numberOfItems);
    private async Task<IWorkBatch?> _queryForWork(ProcessStatus status, WorkStep step, int? numberOfItems = null)
    {
        List<WorkItem> itemList = [];
        WorkBatch? batch = null;
        using var db = OpenDataSource();
        int quantity = 0;
        if (numberOfItems != null && numberOfItems.HasValue)
            quantity = numberOfItems.Value;
        else
            quantity = Configuration.WorkerOptions.DefaultBatchSize;

        itemList = db.Items
            .Where(i =>
                i.Step == step.Name
                && i.Worker == step.Worker
                && i.Status == status)
            .OrderBy(i => i.Version)
            .Take(quantity)
            .ToList();

        itemList.ForEach(i =>
        {
            i.Status = ProcessStatus.Processing;
        });

        if (itemList.Count > 0)
        {            
            batch = new WorkBatch(step, itemList);
            await InsertAsync<WorkBatch>(batch, default);
        }
        return batch;
    }
    public Task SaveWorkAsync(IWorkRecord item)
        => UpsertAsync(item, Context.CancelToken);

    public Task SaveWorkAsync(IEnumerable<IWorkRecord> items)
        => UpsertAsync(items, Context.CancelToken);

    public async Task<IEnumerable<T>> ResolveWorkBatchAsync<T>(WorkBatch batch) where T : class, IRecord
    {
        List<IRecord> items = [];
        var groups = batch.Items.GroupBy(i => i.RecordType);
        foreach (var group in groups)
        {
            var service = GetService(group.Key);
            var ids = group.Select(e => e.RecordId);
            var recs = service.Fetch(typeof(T),ids);
            items.AddRange(recs);
        }
        return items.Cast<T>();
    }
    public async Task<IEnumerable<IRecord>> ResolveWorkBatchAsync(WorkBatch batch) 
    {
        List<IRecord> items = [];
        var groups = batch.Items.GroupBy(i => i.RecordType);
        foreach (var group in groups)
        {
            var service = GetService(group.Key);
            if (service == null)
                throw new Exception($"Could not resolve the service for type '{group.Key}'");
            var type = Type.GetType(group.Key);
            if (type == null)
                throw new Exception($"Could not resolve the type of '{group.Key}'");
            var ids = group.Select(e => e.RecordId);
            var recs = service.Fetch(type, ids);
            items.AddRange(recs);
        }
        return items;
    }
    public async Task<IEnumerable<IRecord>> ResolveWorkBatchAsync(Type entityType, WorkBatch batch)
    {
        List<IRecord> items = [];
        var groups = batch.Items.GroupBy(i => i.RecordType);
        foreach (var group in groups)
        {
            var type = Type.GetType(group.Key);
            if (type == null)
                throw new Exception("Could not resolve the type of " + group.Key);
            var service = GetService(group.Key);
            var ids = group.Select(e => e.RecordId);
            var recs = await service.FetchAsync(type, ids, Context.CancelToken);
            items.AddRange(recs);
        }
        return items;
    }
    public Task<IRecord> ResolveWorkItemAsync(WorkItem item)
    {
        var service = GetService(item.RecordType);
        if (service == null)
            throw new Exception($"Could not resolve the service for type '{item.RecordType}'");
        var type = Type.GetType(item.RecordType);
        if (type == null)
            throw new Exception($"Could not resolve the type of '{item.RecordType}'");
        var i = service.Fetch(type, item.Id);
        return Task.FromResult(i); //service.FetchAsync<IRecord>(item.RecordId, Context.CancelToken);
    }
    public Task<IRecord> ResolveWorkItemAsync(Type type, WorkItem item)
    {
        var service = GetService(type);
        return service.FetchAsync(type, item.RecordId, Context.CancelToken);
    }
    public async Task<TRecord> ResolveWorkItemAsync<TRecord>(WorkItem item) where TRecord : class, IRecord
    {
        var service = Context.GetDataService(item);
        if (service == null)
            throw new Exception($"Could not resolve the service for type '{item.RecordType}'");
        var type = Type.GetType(item.RecordType);
        if (type == null)
            throw new Exception($"Could not resolve the type of '{item.RecordType}'");
        if (type != typeof(TRecord))
            throw new Exception($"The type identified in the WorkItem record, {type.Name},is not the same as the type variable passed, {typeof(TRecord).Name}");
        var task = service.FetchAsync(typeof(TRecord), item.RecordId, Context.CancelToken);
        if (task.IsFaulted)
            throw task.Exception;
        return (TRecord)task.Result;
    }
    public Task<ExecutionLog> SaveLogEntry(ExecutionLog log)
        => UpsertAsync(log, Context.CancelToken);
    
}