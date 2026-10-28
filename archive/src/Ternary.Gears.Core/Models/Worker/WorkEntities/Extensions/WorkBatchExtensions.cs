using Ternary.Data;
using Ternary.Gears.Worker;

namespace Ternary.Gears.Models;

public static class WorkBatchExtensions
{
    public static WorkBatch CreateWorkItem(this WorkBatch _this, IRecord record, string? worker = null, string? process = null)
    {
        var item = new WorkItem();
        item.BatchId = _this.Id;
        item.RecordId = record.Id;
        item.RecordType = record.GetType().Name;
        item.Step = process ?? _this.Step ?? "undefined";
        item.Worker = worker ?? _this.Worker ?? "undefined";
        _this.Items.Add(item);
        return _this;
    }
    public static WorkBatch CreateWorkItems(this WorkBatch _this, IEnumerable<IRecord> entities, string? worker = null, string? process = null)
    {
        foreach (var record in entities)
        {
            _this.CreateWorkItem(record, worker, process);
        }
        return _this;
    }
    public static WorkBatch AddItems(this WorkBatch _this, IEnumerable<WorkItem> items)
    {
        foreach (var item in items)
        {
            _this.AddItem(item);
        }
        return _this;
    }
    public static WorkBatch AddItem(this WorkBatch _this, WorkItem workItem)
    {
        workItem.BatchId = _this.Id;
        _this.Items.Add(workItem);
        return _this;
    }
    public static WorkBatch Start(this WorkBatch _this, IWorkerBase worker)
    {
        _this.CorrelationId = worker.CorrelationId;
        _this.ExecutionStart = DateTime.Now;
        return _this;
    }
    public static WorkBatch Error(this WorkBatch _this, Exception ex)
    {
        _this.Status = ProcessStatus.Error;
        _this.ExceptionMessage = ex.Message;
        _this.ExceptionStack = ex.StackTrace;
        return _this;
    }
    public static WorkBatch Complete(this WorkBatch _this)
    {
        foreach (var item in _this.Items.Where(j => j.Status == ProcessStatus.Processing))
        {
            item.Status = ProcessStatus.NotStarted;
        }
        if (_this.Items.All(j => j.Status == ProcessStatus.NotStarted))
        {
            _this.Status = ProcessStatus.NotStarted;
            return _this;
        }
        foreach (var item in _this.Items.Where(j => j.Status != ProcessStatus.NotStarted))
        {
            TimeSpan span = item.ExecutionEnd.Value - item.ExecutionStart.Value;
            item.Duration = span.TotalMilliseconds;
        }
        _this.ExecutionEnd = DateTime.Now;
        TimeSpan spn = _this.ExecutionEnd.Value - _this.ExecutionStart.Value;
        _this.Duration = spn.TotalMinutes;

        if (_this.Items.Any(j => j.Status != ProcessStatus.Completed && j.Status != ProcessStatus.Skipped))
            _this.Status = ProcessStatus.Incomplete;
        else if (_this.Items.All(j => j.Status == ProcessStatus.Error))
            _this.Status = ProcessStatus.Error;
        else if (_this.Items.All(j => j.Status == ProcessStatus.Skipped))
            _this.Status = ProcessStatus.Skipped;
        else if (_this.Items.All(j => j.Status == ProcessStatus.Completed))
            _this.Status = ProcessStatus.Completed;
        else
            _this.Status = ProcessStatus.Incomplete;
        return _this;
    }
}