using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using System.Runtime.CompilerServices;
using Ternary.Gears.Configuration;
using Ternary.Gears.Models;
using Ternary.Gears.Services;

namespace Ternary.Gears.Worker;

public abstract class WorkerBase<TService> : WorkerBase
    where TService : class, IDataServiceBase
{
    public WorkerBase(IServiceProvider serviceProvider, GearsConfiguration config, IGearsService service, TService baseService,
        ILogger logger, CancellationTokenSource tokenSource) : base(serviceProvider, config, service, baseService, logger, tokenSource)
    {

    }
    public override TService Service => (TService)base.Service;
}

public abstract partial class WorkerBase : BackgroundService, IWorkerBase
{
    private readonly ILogger _logger;
    private readonly GearsConfiguration _config;
    private readonly IGearsService _gearsService;
    private readonly IDataServiceBase _serviceBase;
    private readonly CancellationTokenSource _cancellationTokenSource;
    private readonly Guid _correlationId;
    private readonly IServiceProvider _serviceProvider;
    public WorkerBase(IServiceProvider serviceProvider, GearsConfiguration config, IGearsService service, IDataServiceBase baseService, 
        ILogger logger, CancellationTokenSource tokenSource)
    {
        _serviceProvider = serviceProvider;
        _correlationId = Guid.NewGuid();
        _config = config;
        Properties = config.Properties;
        WorkSteps = _config.WorkSteps.Where(s => s.Worker == this.GetType().Name).ToList();
        _logger = logger;
        _cancellationTokenSource = tokenSource;
    }
    public Guid CorrelationId => _correlationId;
    public GearsConfiguration Config => _config;
    public PropertyCollection Properties { get; protected set; }
    IPropertyCollection IWorkerBase.Properties => Properties;
    public ILogger Logger => _logger;
    public IGearsService Gears => _gearsService;
    public virtual IDataServiceBase Service => _serviceBase;
    public List<WorkStep> WorkSteps { get; protected set; }
    IList<WorkStep> IWorkerBase.WorkSteps => WorkSteps;
    public ParallelOptions ParallelOptions => GetParallelOptions();
    protected Func<WorkItem, IGearsContext, Task<WorkItem>> OverrideRunItemAsync { get; set; }
    public GearsContext CreateGearsContext()
        => _serviceProvider.GetRequiredService<GearsContext>();
    IGearsContext IWorkerBase.CreateGearsContext()
        => CreateGearsContext();
    protected ParallelOptions GetParallelOptions()
    {
        return new ParallelOptions()
        {
            CancellationToken = _cancellationTokenSource.Token,
            MaxDegreeOfParallelism = _config.WorkerOptions.MaxLevelConcurrency
        };
    }
    public Task<ExecutionLog> CreatLogEntry([CallerMemberName] string caller = "", [CallerLineNumber] int line = 0)
        => Gears.SaveLogEntry(ExecutionLog.Init(this, CorrelationId, caller, line));
    public Task CancelAsync()
        => _cancellationTokenSource.CancelAsync();

    public override async Task StartAsync(CancellationToken cancellationToken)
    {
        await base.StartAsync(cancellationToken);
        try
        {
            if (WorkSteps.Count == 0)
            {
                Logger.LogInformation("The worker does not have any steps to perform. Shutting down.");
                await StopAsync(cancellationToken);
                return;
            }
            Logger.LogTrace($"Performing Prework");
            try
            {                
                await OnBeforeExecute();
            }
            catch (Exception ex)
            {
                Logger.LogError(ex.InnerException ?? ex, "Failed to execute OnBeforeExecute");
                throw;
            }

        }
        catch (Exception ex)
        {
            Logger.LogError(ex.InnerException ?? ex, "Failed to queue delayed work.");
        }
    }
    public override async Task StopAsync(CancellationToken cancellationToken)
    {
        await CancelAsync();
        await base.StopAsync(cancellationToken);
    }    
}