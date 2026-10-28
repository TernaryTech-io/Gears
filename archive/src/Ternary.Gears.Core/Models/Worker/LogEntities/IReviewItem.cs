namespace Ternary.Gears.Models;

public interface IReviewItem : ILogRecord
{    
    IWorkItem WorkItem { get; }
    string? Worker { get; set; }
    string? Step { get; set; }
    ReviewStatus Status { get; set; }
}
