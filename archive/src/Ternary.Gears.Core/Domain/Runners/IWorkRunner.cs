using Microsoft.Extensions.Logging;
using Ternary.Data;
using Ternary.Gears.Models;
using Ternary.Gears.Services;

namespace Ternary.Gears.Worker;

public interface IWorkRunner : IGearsBase
{
    ILogger Logger { get; }
    IDataServiceBase Service { get; }
    IWorkStep Step { get; }
    IWorkItem WorkItem { get; }
    Guid CorrelationId { get; }    
    Task<WorkResult> RunAsync(IDataServiceBase service, IRecord item, IGearsContext context);
    IWorkRunner WithService(IDataServiceBase service);
    IWorkRunner WithStep(IWorkStep step);
    IWorkRunner WithWorkItem(IWorkItem item);
    WorkResult Success(string message, bool saveChanges = false);
    WorkResult Cancel(string message, bool saveChanges = false);
    WorkResult Skip(string message, bool saveChanges = false);
    WorkResult Error(string? message);
    WorkResult Faulted(Exception ex, string? message = null, bool saveChanges = false);
    WorkResult Reset();
    void AddCustomNextSteps<TRunner, TWorker>(IRecord record, bool delay = false)
        where TRunner : class, IWorkRunner
        where TWorker : class, IWorkerBase;


}