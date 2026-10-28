using System.Text.Json.Serialization;
using Ternary.Data;
using Ternary.Gears.Services;
using Ternary.Gears.Worker;

namespace Ternary.Gears.Models;

[DbTable("WorkSteps", Schema = "gears")]
public class WorkStep : RecordBase, IWorkStep
{
    [DbIgnore]
    protected IWorkRunner? _runner { get; set; }
    [DbColumn("worker")]
    public string? Worker { get; set; }
    [DbColumn("name")]
    public required string Name{ get; set; }
    [DbColumn("delay")]
    public bool Delay { get; set; }
    [DbColumn("break_on_success")]
    public bool BreakOnSuccess { get; set; }
    [DbIgnore]
    public List<WorkStep> OnSuccessSteps { get; set; } = [];
    [DbColumn("break_on_failure")]
    public bool BreakOnFailure { get; set; }
    [DbIgnore]
    public List<WorkStep> OnFailureSteps { get; set; } = [];
    [JsonIgnore]
    [DbIgnore]
    public IWorkRunner? Runner => _runner;   
    public WorkStep WithOnFailureStep(WorkStep step)
    {
        BreakOnSuccess = false;
        OnSuccessSteps.Add(step);
        return this;
    }
    public WorkStep WithOnSuccessStep(WorkStep step)
    {
        BreakOnFailure = false;
        OnFailureSteps.Add(step);
        return this;
    }
    protected void SetRunner(IWorkRunner runner)
    {
        _runner = runner;
    }
    protected T? GetRunner<T>() where T : class, IWorkRunner
    {
        return _runner as T;
    }
    public Task<WorkResult> RunAsync(IDataServiceBase service, IGearsContext context, IWorkItem item, IRecord record)
    {
        _runner = IWorkRunner.Activate<IWorkRunner>(Name)
            ?? throw new Exception($"Could not activate Runner with name {Name}");        
        return _runner.WithStep(this)
            .WithService(service)            
            .WithWorkItem(item)
            .RunAsync(service, record, context);
    }
}