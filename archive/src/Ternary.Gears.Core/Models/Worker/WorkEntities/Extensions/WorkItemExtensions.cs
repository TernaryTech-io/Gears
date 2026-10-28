using Ternary.Data;
using Ternary.Gears.Worker;

namespace Ternary.Gears.Models;

public static class WorkItemExtensions
{
    public static WorkItem Start(this WorkItem _this)
    {
        _this.ExecutionStart = DateTime.Now;
        _this.Status = ProcessStatus.Processing;
        return _this;
    }
    public static WorkItem Success(this WorkItem _this)
    {
        _this.Status = ProcessStatus.Completed;
        return _this.Complete();
    }
    public static WorkItem Skip(this WorkItem _this, string? message = null)
    {
        _this.ExceptionMessage = message;
        _this.Status = ProcessStatus.Skipped;
        return _this.Complete();
    }
    public static WorkItem Reset(this WorkItem _this)
    {
        _this.Status = ProcessStatus.NotStarted;
        return _this;
    }
    public static WorkItem AddCustomNextSteps<TRunner, TWorker>(this WorkItem _this, IRecord record, bool delay = false)
        where TRunner : IWorkRunner
        where TWorker : IWorkerBase
    {
        var item = WorkItem.Create(record, typeof(TRunner).Name, typeof(TWorker).Name);
        if (delay)
            item.Status = ProcessStatus.Delay;
        _this.CustomNextSteps.Add(item);
        return _this;
    }
    public static WorkItem AddCustomNextSteps<TRunner, TWorker>(this WorkItem _this, IEnumerable<IRecord> entities)
        where TRunner : IWorkRunner
        where TWorker : IWorkerBase
    {
        foreach (var record in entities)
        {
            var item = WorkItem.Create(record, typeof(TRunner).Name, typeof(TWorker).Name);
            _this.CustomNextSteps.Add(item);
        }
        return _this;
    }
    public static WorkItem Fail(this WorkItem _this, Exception? ex)
    {
        if (ex != null)
        {
            _this.ExceptionMessage = ex.Message;
            _this.ExceptionStack = ex.StackTrace;
        }
        _this.Status = ProcessStatus.Error;
        return _this.Complete();
    }
    public static WorkItem Cancel(this WorkItem _this, Exception? ex = null)
    {
        if (ex != null)
        {
            _this.ExceptionMessage = ex.Message;
            _this.ExceptionStack = ex.StackTrace;
        }
        _this.Status = ProcessStatus.Cancelled;
        return _this.Complete();

    }
    internal static WorkItem Complete(this WorkItem _this)
    {
        if (_this.Status == ProcessStatus.NotStarted)
            return _this;
        _this.ExecutionEnd = DateTime.Now;
        TimeSpan span = _this.ExecutionEnd.Value - _this.ExecutionStart.Value;
        _this.Duration = span.TotalMilliseconds;
        return _this;
    }
}