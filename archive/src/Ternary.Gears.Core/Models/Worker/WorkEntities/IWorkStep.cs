using Ternary.Data;
using Ternary.Gears.Services;
using Ternary.Gears.Worker;

namespace Ternary.Gears.Models;
public interface IWorkStep : IGearsDbRecord, IGearsBase
{
    string? Worker { get; set; }
    string Name { get; set; }
    IWorkRunner? Runner { get; }
    bool Delay { get; set; }
    bool BreakOnSuccess { get; set; }
    bool BreakOnFailure { get; set; }
    List<WorkStep> OnSuccessSteps { get; }
    List<WorkStep> OnFailureSteps { get; }
    WorkStep WithOnSuccessStep(WorkStep step);
    WorkStep WithOnFailureStep(WorkStep step);
    Task<WorkResult> RunAsync(IDataServiceBase service, IGearsContext context, IWorkItem item, IRecord record);
}
