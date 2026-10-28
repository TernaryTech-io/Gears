using Microsoft.Extensions.Logging;
using System.Runtime.CompilerServices;
using Ternary.Gears.Models;
using Ternary.Gears.Services;
using Ternary.Gears.Worker.Models;

namespace Ternary.Gears.Worker;

public interface IWorkerBase : IGearsBase
{
    Guid CorrelationId { get; }
    IPropertyCollection Properties { get; }
    ILogger Logger { get; }
    IDataServiceBase Service { get; }
    IGearsService Gears { get; }
    IList<WorkStep> WorkSteps { get; }
    ParallelOptions ParallelOptions { get; }
    Task CancelAsync();
    Task<ExecutionLog> CreatLogEntry([CallerMemberName] string caller = "", [CallerLineNumber] int line = 0);
    IGearsContext CreateGearsContext();
}