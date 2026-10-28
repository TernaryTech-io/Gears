using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Ternary.Gears.Models;


namespace Ternary.Gears.Worker;

public abstract partial class WorkerBase : BackgroundService, IWorkerBase
{
    /// <summary>
    /// This is the main method for the BackgroundService worker. It can be overriden, but it is recommended to override  the "RunAsync" for customization around batch processing.
    /// </summary>
    /// <param name="stoppingToken"></param>
    /// <returns></returns>
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {

        while (!stoppingToken.IsCancellationRequested)
        {       
            ExecutionLog? log = null;
            try
            {                
                Logger.LogInformation($"Worker {GetType().Name} is starting with steps {string.Join(" -> ", WorkSteps.Select(w => w.Name))}");
                if (await Gears.QueryWorkExists(WorkSteps))
                {
                    log = await CreatLogEntry($"Pending work detected. Starting execution for Worker {GetType().Name} ({CorrelationId}).") as ExecutionLog;
                    //Logger.LogDebug("Workflow steps: {Steps}", string.Join(" -> ", WorkSteps.Select(w => w.Process)));
                    await Parallel.ForEachAsync(WorkSteps, ParallelOptions, async (step, token) =>
                    {
                        try
                        {
                            Logger.LogInformation($"Checking if step {step.Name} has pending work...");
                            if (await Gears.QueryWorkExists(step))
                            {
                                var batch = await Gears.QueryForWork(step, _config.WorkerOptions.DefaultBatchSize) as WorkBatch;
                                var results = await ProcessBatch(step, (GearsContext)CreateGearsContext(), batch);
                                await Gears.InsertAsync(results);
                            }
                            else
                            {
                                log = await CreatLogEntry($"No Pending work detected for step {step.Name}, Queueing any delayed work.") as ExecutionLog;
                                Logger.LogInformation($"No Pending work detected for step {step.Name}, checking for delayed work...");
                                await QueueDelayedJobs(step);
                            }
                        }
                        catch (Exception ex)
                        {
                            Logger.LogError(ex.InnerException ?? ex, ex.InnerException?.Message ?? ex.Message);
                        }
                    });
                    log.Success();
                }
                else
                    Logger.LogInformation($"There is no pending work for Worker {GetType().Name}.");
            }
            catch (Exception ex)
            {
                Logger.LogError(ex.InnerException ?? ex, $"Execution cycle failed: {ex.InnerException?.Message ?? ex.Message}");
                //Logger.LogTrace(ex, "Full exception details: {StackTrace}", ex.StackTrace);
                if (log != null) log.Error(ex);
                else
                {
                    log = await CreatLogEntry() as ExecutionLog;
                    log.Error(ex);
                }
            }
            finally
            {
                if (log != null)
                {
                    if (log.Status == ProcessStatus.Completed)
                    {
                        Logger.LogInformation($"Execution cycle completed successfully in {log.DurationMinutes} minutes.");
                        Logger.LogDebug($"Execution details - Started: {log.Started}, Finished: {log.Finished}");
                    }

                    await Gears.InsertAsync(log);
                }
            }
            Logger.LogInformation($"Waiting {_config.WorkerOptions.WorkerInterval} minutes before next cycle...");
            GC.Collect();
            await Task.Delay(TimeSpan.FromMinutes(_config.WorkerOptions.WorkerInterval), stoppingToken);
        }
    }
    /// <summary>
    /// Define the work that is executed before WorkItems begin to process. 
    /// </summary>
    /// <param name="context"></param>
    /// <returns></returns>
    /// <exception cref="NotImplementedException"></exception>
    protected virtual async Task OnBeforeExecute()
    {
        
    }
    /// <summary>
    /// Queues any delayed WorkItems
    /// </summary>
    /// <param name="step"></param>
    /// <returns></returns>
    protected virtual async Task QueueDelayedJobs(WorkStep step)
    {
        try
        {
            Logger.LogTrace($"Checking step '{step.Name}' for delayed jobs...");
            var delayedJobs = await Gears.QueryForDelayedWork(step);

            if (delayedJobs == null)
            {
                Logger.LogTrace($"No delayed jobs found for step '{step.Name}'.");
            }
            else
            {
                Logger.LogDebug($"Found {delayedJobs.Items.Count()} delayed job(s) for step '{step.Name}'. Queueing for execution...");

                delayedJobs.Items.ForEach(i => i.Status = ProcessStatus.NotStarted);
                await Gears.InsertAsync(delayedJobs);
                Logger.LogInformation($"Successfully queued {delayedJobs.Items.Count()} delayed job(s) from step '{step.Name}'.");
            }
        }
        catch(Exception ex)
        {
            Logger.LogError(ex.InnerException ?? ex, "Failed to queue delayed work.");
        }
    }
}