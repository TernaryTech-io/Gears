using Microsoft.Extensions.DependencyInjection;
using Ternary.Data;

namespace Ternary.Gears.CommandLine;

public abstract class GearsCommand : IGearsCommand
{    
    private readonly IGearsContext _context;
    public GearsCommand(IGearsContext context)
    {
        _context = context;
    }
    public IGearsContext Context => _context;
    public IEnumerable<DataSourceConfiguration> DataSourceTypes => _context.DataSourceProviderResolver.RegisteredConfiguration.Values;
    public IServiceScope GetScope() => _context.CreateScope();
    public IServiceProvider Services => _context.ServiceProvider;
    public IDataSourceBuilder? GetDataSourceBuilder(string name)
    {
        var config = DataSourceTypes.First(b => b.DataSourceType.Name == name);
        if (config.BuilderType == null)
            throw new Exception("This data source does not have a registered builder");
        return (IDataSourceBuilder?)Services.GetRequiredService(config.BuilderType);
    }
    public IDataSource? OpenDataSource(string name)
    {
        var config = DataSourceTypes.First(d => d.DataSourceType.Name == name);
        var factory = (IDataSourceFactory)Services.GetRequiredService(config.FactoryType);
        return (IDatabaseSource?)factory.OpenDataSource(config.DataSourceType);
    }
    public IDataSource? OpenDataSource(Type type)
    {
        var config = DataSourceTypes.First(d => d.DataSourceType == type);
        var factory = (IDataSourceFactory)Services.GetRequiredService(config.FactoryType);
        return (IDatabaseSource?)factory.OpenDataSource(config.DataSourceType);
    }
    public TDataSource? OpenDataSource<TDataSource>() where TDataSource : class, IDataSource
    {
        var config = DataSourceTypes.First(d => d.DataSourceType == typeof(TDataSource));
        var factory = (IDataSourceFactory)Services.GetRequiredService(config.FactoryType);
        return factory.OpenDataSource<TDataSource>();
    }
}

public interface IGearsCommand
{
    IGearsContext Context { get; }
    IEnumerable<DataSourceConfiguration> DataSourceTypes { get; }
    IDataSourceBuilder? GetDataSourceBuilder(string name);
    IDataSource? OpenDataSource(string name);
    IDataSource? OpenDataSource(Type type);
    TDataSource? OpenDataSource<TDataSource>() where TDataSource : class, IDataSource;
}