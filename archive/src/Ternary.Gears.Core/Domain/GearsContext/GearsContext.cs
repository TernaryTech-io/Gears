using Microsoft.Extensions.DependencyInjection;
using Ternary.Gears.Configuration;
using Ternary.Gears.Services;

namespace Ternary.Gears;

public class GearsContext : IGearsContext
{
    private readonly IServiceProvider _serviceProvider;
    private readonly PropertyCollection _propertyCollection;
    private readonly WorkerOptions _workerOptions;
    private readonly CancellationTokenSource _cancellationTokenSource;
    private readonly DataSourceProviderResolver _providerResolver;
    public GearsContext(IServiceProvider serviceProvider, DataSourceProviderResolver providerResolver,
        IWorkerOptions workerOptions, IPropertyCollection properties, CancellationTokenSource source)
    {
        _serviceProvider = serviceProvider;
        _propertyCollection = (PropertyCollection)properties;
        _cancellationTokenSource = source;
        _workerOptions = (WorkerOptions)workerOptions;
        _providerResolver = providerResolver;
    }
    public DataSourceProviderResolver DataProviderResolver => _providerResolver;
    IDataSourceProviderResolver IGearsContext.DataSourceProviderResolver => DataProviderResolver;
    public IServiceProvider ServiceProvider => _serviceProvider;
    public WorkerOptions Options => _workerOptions;
    IWorkerOptions IGearsContext.Options => Options;
    public PropertyCollection Properties => _propertyCollection;
    IPropertyCollection IGearsContext.Properties => Properties;
    public ParallelOptions ParallelOptions
        => new ParallelOptions() { MaxDegreeOfParallelism = Options.MaxLevelConcurrency, CancellationToken = _cancellationTokenSource.Token };
    public CancellationToken CancelToken => _cancellationTokenSource.Token;
    public IDataServiceBase? GetDataService(object obj)
    {
        var config = _providerResolver.GetDynamicConfig(obj);
        if (!config.HasValue)
            return null;
        return (IDataServiceBase?)ServiceProvider.GetService(config.Value.ServiceType);
    }
    public IServiceScope CreateAsyncScope()
        => ServiceProvider.CreateAsyncScope();
    public IServiceScope CreateScope()
        => ServiceProvider.CreateScope();
}
