using System.ComponentModel.DataAnnotations.Schema;
using Ternary.Data;
using Ternary.Gears.Worker;

namespace Ternary.Gears.Models;

[DbTable("WorkItems", Schema = "gears")]
public class WorkItem : WorkRecord, IWorkItem
{
    public WorkItem() { }
    public WorkItem(IWorkStep step, WorkItem oldItem)
    {
        Worker = step.Worker ?? "undefined";
        Step = step.Name;
        RecordId = oldItem.RecordId;
        RecordType = oldItem.RecordType;
    }
    public WorkItem(string processName, string workerName, WorkItem oldItem)
    {
        Worker = workerName;
        Step = processName;
        RecordId = oldItem.RecordId;
        RecordType = oldItem.RecordType;
    }
    public WorkItem(string processName, string workerName, IRecord record)
    {
        Worker = workerName;
        Step = processName;
        RecordId = record.Id;
        RecordType = record.GetType().Name;
    }
    //[ForeignKey("Batch")]
    [DbColumn("batch_id")]
    public Key BatchId { get; set; }
    [DbHasOne(InverseProperty = nameof(WorkBatch.Items), InverseRelation = DbRelationType.ToMany)]
    public WorkBatch? Batch { get; set; }
    [DbIndex]
    [DbColumn("worker")]
    public string Worker { get; set; }
    [DbColumn("step")]
    public string Step { get; set; }
    [DbIndex(GroupId = 0)]
    [DbColumn("record_type")]
    public string RecordType { get; set; }
    [DbIndex(GroupId = 0)]
    [DbColumn("record_id")]
    [DbHasConversion<string>()]
    public Key RecordId { get; set; }    
    [NotMapped]
    public List<WorkItem> CustomNextSteps { get; set; } = [];
    public static WorkItem Create<TRunner, TWorker>(IRecord record)
        where TRunner : IWorkRunner
        where TWorker : IWorkerBase
    {
        return WorkItem.Create(record, typeof(TRunner).Name, typeof(TWorker).Name);
    }
    public static WorkItem Create(IRecord record, string processName, string workerName)
    {
        var item = new WorkItem();
        item.RecordId = record.Id;
        item.RecordType = record.GetType().Name;
        item.Step = processName;
        item.Worker = workerName;
        return item;
    }
    public static WorkItem Create(WorkStep step, IRecord record) => Create(record, step.Name, step.Worker ?? "Undefined");
}
