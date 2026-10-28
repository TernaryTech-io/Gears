using Ternary.Data;
using Ternary.Gears.Configuration;

namespace Ternary.Gears.Services;


public interface IDataServiceBase<TRecord,TKey> : IDataServiceBase, IDataSourceProvider<TRecord,TKey>
    where TRecord : IRecord
    where TKey : class, IKey
{
    
}

public interface IDataServiceBase : IDataSourceProvider
{
    IGearsContext Context { get; }
    IGearsConfiguration Configuration { get; }    
        
}