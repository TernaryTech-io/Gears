using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using System.Diagnostics;
using Ternary.Logging.Core;
using Ternary.Gears.Models;

namespace Ternary.Gears.Worker;

public abstract partial class WorkerBase : BackgroundService, IWorkerBase
{
    public async Task<IEnumerable<IWorkRecord>> ProcessBatch(WorkStep step, GearsContext context, WorkBatch batch)
    {
        while(!context.CancelToken.IsCancellationRequested)
        {
            try
            {
                context.CancelToken.ThrowIfCancellationRequested();
                StartBatch(batch);
                await Parallel.ForEachAsync(batch.Items, context.ParallelOptions, async (item, ct) =>
                {
                    while (!ct.IsCancellationRequested)
                    {
                        try
                        {
                            ct.ThrowIfCancellationRequested();               
                            Logger.LogInformation($"{batch.Step} ({batch.Id}) Starting WorkItem {item.Id}, CorrelationId: {CorrelationId}");
                            var record = await Gears.ResolveWorkItemAsync(item);
                            if (record == null)
                                throw new Exception($"Could not resolve the work item {item.RecordType} with Id {item.RecordId}");
                            Stopwatch sw = Stopwatch.StartNew();
                            var task = step.RunAsync(Service, context, item, record);
                            await task.WaitAsync(ct);
                            sw.Stop();
                            Logger.LogTrace($"Step {step.Name} ran in {sw.ElapsedMilliseconds} milleseconds.");
                            if(task.IsFaulted)
                                throw task.Exception.InnerException ?? task.Exception;                            
                        }
                        catch (Exception ex)
                        {
                            if (ex is OperationCanceledException)
                            {
                                item.Cancel(ex.InnerException ?? ex);
                            }
                            else
                                item.Fail(ex.InnerException ?? ex);
                            Logger.LogError(ex.InnerException ?? ex, ex.InnerException?.Message ?? ex.Message);
                        }
                        finally
                        {
                            item.Complete();
                            ct.ThrowIfCancellationRequested();
                        }
                        break;
                    }
                });
                break;
            }
            catch (Exception ex)
            {        
                Logger.LogError(ex.InnerException ?? ex, ex.InnerException?.Message ?? ex.Message);
                batch.Error(ex);
            }
            finally
            {
                batch.Complete();
                //Logger.LogWorkBatch(batch);
            }            
        }
        return QueueNextSteps(step, batch);
    }

    /// <summary>
    /// Mark the batch as started and create an Information Level log.
    /// </summary>
    /// <param name="batch"></param>
    protected WorkBatch StartBatch(WorkBatch batch)
    {
        Logger.LogInformation($"Starting Batch '{batch.Step}' (ID: {batch.Id}) with {batch.Items.Count()} job(s). Process: {this.GetType().Name}, Correlation ID: {CorrelationId}");
        Logger.LogDebug($"Queue details - Status: {batch.Status}, Process: {this.GetType().Name}, Correlation: {CorrelationId}");
        Logger.LogTrace($"Queue started at {DateTime.UtcNow}");
        return batch.Start(this);
    }
    /// <summary>
    /// Mark the batch as finished and create an Information Level log.
    /// </summary>
    /// <param name="batch"></param>
    protected WorkBatch CompleteBatch(WorkBatch batch)
    {
        batch.Complete();

        var jobStats = batch.Items.GroupBy(j => j.Status)
            .Select(g => $"{g.Key}: {g.Count()}")
            .ToList();

        Logger.LogInformation("Work Batch '{batch.Process}' (ID: {batch.Id}) completed in {batch.DurationMinutes} minutes with status {batch.Status}.");
        Logger.LogDebug($"Work statistics - {string.Join("", "", jobStats)}");

        if (batch.Status != ProcessStatus.Completed)
        {
            Logger.LogWarning($"Queue completed with non-success status: {batch.Status}. Review may be required.");
            if (!string.IsNullOrEmpty(batch.ExceptionMessage))
            {
                Logger.LogDebug($"Batch exception message: {batch.ExceptionMessage}");
            }
        }
        return batch;
    }

    /// <summary>
    /// A virtual Task that can be overrided to perform a specific steps in queueing the next batch of items.
    /// </summary>
    /// <param name="batch"></param>
    /// <returns></returns>
    public virtual IEnumerable<IWorkRecord> QueueNextSteps(WorkStep step, WorkBatch batch)
    {
        Logger.LogDebug($"Analyzing job results to batch next steps. Batch: {batch.Id}, Process: {batch.Step}");

        List<IWorkRecord> newItems = [batch];

        var completed = batch.Items.Where(j => j.Status == ProcessStatus.Completed).ToList();
        var failed = batch.Items.Where(j => j.Status == ProcessStatus.Error || j.Status == ProcessStatus.Incomplete).ToList();
        var other = batch.Items.Where(j => j.Status != ProcessStatus.Completed
            && j.Status != ProcessStatus.Error
            && j.Status != ProcessStatus.Incomplete).ToList();
        var custom = batch.Items.Where(j => j.CustomNextSteps.Count > 0).ToList();

        if (completed != null && completed.Count > 0)
        {
            Logger.LogDebug($"Processing {completed.Count} completed items for success work steps...");
            var cq = QueueOnSuccessItems(step, completed);
            if (cq != null && cq.Count > 0)
            {
                newItems.AddRange(cq);
                Logger.LogDebug($"Created {cq.Count} success work batches.");
            }
        }

        if (failed != null && failed.Count > 0)
        {
            Logger.LogWarning($"Processing {failed.Count} failed items for failure work steps...");
            var fq = QueueOnFailureItems(step, failed);
            if (fq != null && fq.Count > 0)
            {
                newItems.AddRange(fq);
                Logger.LogDebug($"Created {fq.Count} failure workflow batch(es).");
            }
        }
        if (custom != null && custom.Count > 0)
        {
            var cs = QueueCustomNextSteps(custom);
            if (cs != null && cs.Count > 0)
            {
                Logger.LogInformation($"Creating {cs.Count} new WorkItems from from Custom Next Steps");
                newItems.AddRange(cs);
            }
        }

        if (other.Count > 0)
        {
            Logger.LogTrace($"Items in other states: {string.Join(", ", other.GroupBy(j => j.Status).Select(g => $"{g.Key}: {g.Count()}"))}");
        }

        Logger.LogInformation($"Queued {newItems.Count} new work items for next steps.");

        return newItems;
    }

    protected List<WorkItem> QueueCustomNextSteps(List<WorkItem> custom)
    {
        List<WorkItem> newItems = [];
        custom.ForEach(item =>
        {
            item.CustomNextSteps.ForEach(c =>
            {
                newItems.Add(c);
            });
        });
        return newItems;
    }

    /// <summary>
    /// A method to send specific work items that are considered successful. It will create all batches for configured next steps. 
    /// </summary>
    /// <param name="completed"></param>
    /// <returns></returns>
    protected List<WorkItem> QueueOnSuccessItems(WorkStep step, List<WorkItem> completed)
    {
        List<WorkItem> newItems = [];
        if (step.OnSuccessSteps.Count > 0 && !step.BreakOnSuccess)
        {
            Logger.LogDebug($"Creating {step.OnSuccessSteps.Count} success workflow batch(es) for {completed.Count} completed item(s).");

            step.OnSuccessSteps.ForEach(step =>
            {
                completed.ForEach(item =>
                {
                    var newItem = new WorkItem(step, item);
                    if (step.Delay)
                        newItem.Status = ProcessStatus.Delay;
                    newItems.Add(newItem);
                });
            });
        }
        else
        {
            Logger.LogTrace($"No OnSuccessSteps configured.");
        }
        return newItems;
    }
    /// <summary>
    /// A method to send specific job items that are considered failed. It will create all batches for configured next steps. 
    /// </summary>
    /// <param name="failed"></param>
    /// <returns></returns>
    protected List<WorkItem> QueueOnFailureItems(WorkStep step, List<WorkItem> failed)
    {
        List<WorkItem> newItems = [];
        if (step.OnFailureSteps.Count > 0 && !step.BreakOnFailure)
        {
            Logger.LogWarning($"Creating {step.OnFailureSteps.Count} failure workflow batch(s) for {failed.Count} failed job(s).");

            step.OnFailureSteps.ForEach(step =>
            {
                failed.ForEach(item =>
                {
                    var newItem = new WorkItem(step, item);
                    if (step.Delay)
                        newItem.Status = ProcessStatus.Delay;
                    newItems.Add(newItem);
                });
            });
        }
        else
        {
            Logger.LogTrace($"No OnFailureSteps configured.");
        }
        return newItems;
    }
}
