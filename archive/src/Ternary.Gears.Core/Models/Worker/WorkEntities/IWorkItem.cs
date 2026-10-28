using Ternary.Data;

namespace Ternary.Gears.Models;

/// <summary>
/// Represents the job item being executed. 
/// </summary>
public interface IWorkItem : IWorkRecord
{
    Key BatchId { get; set; }
    WorkBatch? Batch { get; }    
    string Worker { get; set; }
    string Step { get; set; }
    string RecordType { get; set; }
    Key RecordId { get; set; }
    List<WorkItem> CustomNextSteps { get; }
}