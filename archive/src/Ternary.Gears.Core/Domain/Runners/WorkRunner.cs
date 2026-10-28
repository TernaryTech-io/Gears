using Microsoft.Extensions.Logging;
using Ternary.Data;
using Ternary.Gears.Models;
using Ternary.Gears.Services;

namespace Ternary.Gears.Worker;

public abstract class WorkRunner : IWorkRunner
{
    private IWorkItem _item { get; set; }
    private IDataServiceBase _service { get; set; }
    private WorkStep _step { get; set; }
    private Guid _correlationId { get; set; }
    public ILogger Logger { get => _service.Logger; }
    public virtual IDataServiceBase Service => _service;
    public WorkStep Step => _step;
    public WorkItem WorkItem => (WorkItem)_item;
    IWorkItem IWorkRunner.WorkItem => WorkItem;
    IWorkStep IWorkRunner.Step => Step;
    public Guid CorrelationId => _correlationId;

    /// <summary>
    /// Required method for WorkItem processing logic.
    /// </summary>
    /// <param name="item"></param>
    /// <param name="context"></param>
    /// <returns></returns>
    public abstract Task<WorkResult> RunAsync(IDataServiceBase service, IRecord item, IGearsContext context);
    
    public IWorkRunner WithCorrelationId(Guid correlationId)
    {
        _correlationId = correlationId;
        return this;
    }
    public IWorkRunner WithService(IDataServiceBase service)
    {
        _service = service;
        return this;
    }
    public IWorkRunner WithStep(IWorkStep step)
    {
        _step = (WorkStep)step;
        return this;
    }
    public IWorkRunner WithWorkItem(IWorkItem item)
    {
        _item = item;
        return this;
    }  
    public void AddCustomNextSteps<TRunner, TWorker>(IRecord record, bool delay = false)
        where TRunner : class, IWorkRunner
        where TWorker : class, IWorkerBase
    {
        WorkItem.AddCustomNextSteps<TRunner,TWorker>(record, delay);
    }

    public WorkResult Success(string message, bool saveChanges = false)
       => new WorkResult
       {
           Message = message,
           SaveWorkRecord = saveChanges,
           Status = ProcessStatus.Completed
       };
    public WorkResult Cancel(string message, bool saveChanges = false)
        => new WorkResult
        {
            Message = message,
            SaveWorkRecord = saveChanges,
            Status = ProcessStatus.Cancelled
        };
    public WorkResult Skip(string message, bool saveChanges = false)
        => new WorkResult
        {
            Message = message,
            SaveWorkRecord = saveChanges,
            Status = ProcessStatus.Skipped
        };
    public WorkResult Error(string? message) => new WorkResult { Message = message, SaveWorkRecord = false, Status = ProcessStatus.Error };
    public WorkResult Faulted(Exception ex, string? message = null, bool saveChanges = false)
        => new WorkResult
        {
            Exception = ex,
            Message = message,
            SaveWorkRecord = saveChanges,
            Status = ProcessStatus.Error
        };
    public static WorkResult Reset() => new WorkResult { SaveWorkRecord = false, Status = ProcessStatus.NotStarted };
}
