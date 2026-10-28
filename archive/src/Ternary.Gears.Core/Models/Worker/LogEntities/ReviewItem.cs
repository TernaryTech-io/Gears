using Microsoft.Extensions.Logging;
using System.ComponentModel.DataAnnotations.Schema;
using System.Runtime.CompilerServices;
using Ternary.Data;

namespace Ternary.Gears.Models;

[DbTable("ReviewItems", Schema = "gears")]
public class ReviewItem : LogRecord, IReviewItem
{
    public ReviewItem() { }
    public ReviewItem(WorkItem workItem, string message, string? recordType, Key? recordId = null, Exception? exception = null,
        Guid? correlationId = null, LogLevel logLevel = LogLevel.Information,
        [CallerMemberName] string caller = "", [CallerLineNumber] int line = 0)
        : base(message, workItem.RecordType, workItem.RecordId, exception, correlationId, logLevel, caller, line)
    {
        
        Worker = workItem.Worker;
        Step = workItem.Step;
    }
    //[ForeignKey("WorkItem")]
    [DbColumn("workitem_id")]
    public Key WorkItemId { get; set; }
    [DbHasOne(InverseRelation = DbRelationType.SingleSided)]
    public WorkItem WorkItem { get; set; }
    [DbColumn("worker")]
    public string? Worker { get; set; }
    [DbColumn("step")]
    public string? Step { get; set; }
    public ReviewStatus Status { get; set; } = ReviewStatus.PendingReview;
    [NotMapped]
    IWorkItem IReviewItem.WorkItem => WorkItem;
}