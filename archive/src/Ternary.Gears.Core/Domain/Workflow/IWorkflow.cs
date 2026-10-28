using System;
using System.Collections.Generic;
using System.Text;

namespace Ternary.Gears;

public abstract class Workflow : IWorkflow
{
    private List<WorkAction> _actions { get; set; } = [];
    private PropertyCollection _cache { get; set; }
    public Workflow()
    {
        SetupWorkflow();
        _cache = new(4, 1000, StringComparer.InvariantCultureIgnoreCase);
    }
    public PropertyCollection Cache { get; }
    public IReadOnlyList<WorkAction> Actions => _actions;
    public abstract void SetupWorkflow();
    public Workflow AddTest(WorkAction action)
    {
        _actions.Add(action);
        return this;
    }
    public async Task RunWorkflow(IGearsContext context, CancellationToken cancelToken)
    {
        await Task.Run(() =>
        {
            foreach (var f in _actions)
            {
                f.Start();
                try
                {
                    f.Work.Invoke(f, context, cancelToken);
                }
                catch (Exception ex)
                {
                    f.Faulted(ex);
                }
            }
        });
    }
}

public interface IWorkflow
{
    PropertyCollection Cache { get; }
    IReadOnlyList<WorkAction> Actions { get; }
    Task RunWorkflow(IGearsContext context, CancellationToken cancelToken);
}