using Microsoft.Extensions.DependencyInjection;
using Ternary.Data;
using Ternary.Gears.Configuration;
using Ternary.Gears.Services;

namespace Ternary.Gears;


public interface IGearsContext
{
    IServiceProvider ServiceProvider { get; }
    IWorkerOptions Options { get; }
    IPropertyCollection Properties { get; }
    IDataSourceProviderResolver DataSourceProviderResolver { get; }
    ParallelOptions ParallelOptions { get; }
    CancellationToken CancelToken { get; }
    IDataServiceBase? GetDataService(object obj);
    IServiceScope CreateScope();
    IServiceScope CreateAsyncScope();
}
