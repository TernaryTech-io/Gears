using System.ComponentModel.DataAnnotations.Schema;
using Ternary.Data;

namespace Ternary.Gears.Models;

[DbTable("WorkBatches", Schema = "gears")]
public class WorkBatch : WorkRecord, IWorkBatch, IRecord
{
    public WorkBatch() { }
    public WorkBatch(IWorkStep step, IEnumerable<WorkItem>? items = null)
    {
        Step = step.Name;
        Worker = step.Worker;
        if (items != null)
            this.AddItems(items);
    }
    public WorkBatch(string worker, string process, IEnumerable<IWorkItem>? items = null)
    {
        Step = process;
        Worker = worker;
        if (items != null)
            this.AddItems(items.Cast<WorkItem>());
    }
    [DbIndex()]
    [DbColumn("correlation_id")]
    public Guid CorrelationId { get; set; }
    [DbColumn("worker")]
    public string? Worker { get; set; }
    [DbColumn("step")]
    public string? Step { get; set; }
    [DbHasMany(InverseProperty = nameof(WorkItem.Batch), InverseRelation = DbRelationType.ToOne)]
    public List<WorkItem> Items { get; set; } = [];
}
