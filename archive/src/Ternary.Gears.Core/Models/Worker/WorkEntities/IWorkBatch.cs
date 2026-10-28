using Ternary.Data;

namespace Ternary.Gears.Models;

public interface IWorkBatch : IWorkRecord, IRecord
{
    Guid CorrelationId { get; set; }
    string? Worker { get; set; }
    string? Step { get; set; }
    List<WorkItem> Items { get; }
}