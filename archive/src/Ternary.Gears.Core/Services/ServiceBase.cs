using Microsoft.Extensions.Logging;
using Ternary.Data;
using Ternary.Gears.Configuration;

namespace Ternary.Gears.Services;

public abstract class ServiceBase<TData,TRecord,TKey> : DataSourceProvider<TData,TRecord,TKey>, IDataServiceBase<TRecord,TKey>
    where TData : class, IDataSource<TRecord, TKey>
    where TRecord : IRecord
    where TKey : class, IKey
{
    private readonly IGearsConfiguration _config;
    private readonly IGearsContext _context;
    public ServiceBase(ILogger logger, IDataSourceFactory providerFactory, IGearsContext context,
        IGearsConfiguration configuration) : base(logger, providerFactory)
    {
        _context = context;
    }
    public GearsContext Context => (GearsContext)_context;
    IGearsContext IDataServiceBase.Context => Context;
    public GearsConfiguration Configuration => (GearsConfiguration)_config;
    IGearsConfiguration IDataServiceBase.Configuration => Configuration;
    public IDataServiceBase GetService(Type type)
    {
        var service = Context.GetDataService(type);
        if (service == null)
            throw new Exception($"Could not resolve the data service from the type {type.Name}");
        return service;
    }
    public IDataServiceBase GetService(string recordTypeName)
        => GetService(IGearsBase.FindType(recordTypeName));
    public IDataServiceBase GetService(IRecord record)
        => GetService(record.GetType());
    public IDataServiceBase GetService<T,R,K>() 
        where R : class, IRecord
        where T : class, IDataSource<R,K>
        where K : class, IKey
        => GetService(typeof(T));
    public void UseDataService<T>(Action<IDataServiceBase> action) where T : class, IRecord
        => UseDataService(typeof(T), action);
    public void UseDataService(Type recordType, Action<IDataServiceBase> action)
    {
        var service = GetService(recordType);
        action(service);
    }
    public Task UseDataServiceAsync<T>(Func<IDataServiceBase, Task> function) where T : class, IRecord
        => UseDataServiceAsync(typeof(T), function);
    public Task UseDataServiceAsync(Type recordType, Func<IDataServiceBase, Task> function)
    {
        var service = GetService(recordType);
        return function(service);
    }    
}
