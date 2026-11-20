namespace Ternary.Gears.Pipelines.Data;

/// <summary>Where an item was added: the pipeline, and the run of added items it joined.</summary>
public sealed record PipelineAdded(string Pipeline, Guid RunId);

/// <summary>
/// The environment's pipelines, as the Add to pipeline node adds items to them: in the Worker,
/// its own runtime; on the server (a workflow), the environment's running Worker.
/// </summary>
public interface IGearsPipelines
{
    /// <summary>Adds an item to a pipeline's queue (<see cref="PipelineRuntime.AddAsync"/>).</summary>
    /// <exception cref="InvalidOperationException">It can't be added; the message says why (no such pipeline, the Worker isn't running).</exception>
    Task<PipelineAdded> AddAsync(string pipeline, WorkSeed seed, CancellationToken cancellation = default);
}

/// <summary>A runtime's own pipelines (the Worker's).</summary>
public sealed class RuntimePipelines(PipelineRuntime runtime) : IGearsPipelines
{
    public async Task<PipelineAdded> AddAsync(string pipeline, WorkSeed seed, CancellationToken cancellation = default)
    {
        try
        {
            var run = await runtime.AddAsync(pipeline, [seed], cancellation);
            return new PipelineAdded(run.Pipeline, run.Id);
        }
        catch (Exception e) when (e is KeyNotFoundException or ArgumentException)
        {
            throw new InvalidOperationException(e.Message, e);
        }
    }
}
