using Ternary.Data;
using Ternary.Gears.Models;

namespace Ternary.Gears.Data;

public interface IGearsDataSource
    : IDatabaseSource<IGearsDbRecord,Key>
{
    IQueryable<WorkBatch> Batches { get; }
    IQueryable<WorkItem> Items  { get; }
    IQueryable<ExecutionLog> ExecutionLogs { get; }
    IQueryable<ReviewItem> ReviewItems { get; }
}

