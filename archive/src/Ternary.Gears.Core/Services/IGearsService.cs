using Microsoft.Extensions.Logging;
using Ternary.Data;
using Ternary.Gears.Models;
using Ternary.Gears.Worker.Models;

namespace Ternary.Gears.Services;

public interface IGearsService : IDataServiceBase<IGearsDbRecord,Key>
{
    Task<IEnumerable<T>> ResolveWorkBatchAsync<T>(WorkBatch batch) where T : class, IRecord;    
    Task<IEnumerable<IRecord>> ResolveWorkBatchAsync(WorkBatch batch);
    Task<IEnumerable<IRecord>> ResolveWorkBatchAsync(Type recordType, WorkBatch batch);
    Task<IRecord> ResolveWorkItemAsync(Type recordType, WorkItem items);
    Task<IRecord> ResolveWorkItemAsync(WorkItem items);
    Task<T> ResolveWorkItemAsync<T>(WorkItem item) where T : class, IRecord;
    Task<bool> QueryWorkExists(IEnumerable<WorkStep> steps);
    Task<bool> QueryWorkExists(WorkStep step);
    Task<IWorkBatch?> QueryForWork(WorkStep step, int? numberOfItems = null);
    Task<IWorkBatch?> QueryForDelayedWork(WorkStep step, int? numberOfItems = null);
    Task SaveWorkAsync(IWorkRecord item);
    Task SaveWorkAsync(IEnumerable<IWorkRecord> items);
    Task<ExecutionLog> SaveLogEntry(ExecutionLog log);
    
}
