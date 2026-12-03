using System.Collections.Concurrent;
using System.Text;
using Microsoft.Extensions.Logging;
using Ternary.Data;
using Ternary.Gears.Records;

namespace Ternary.Gears.Workspaces;

/// <summary>What a job reports back.</summary>
/// <param name="Status"><see cref="BuildStatus.Succeeded"/>, <see cref="BuildStatus.Warning"/> or <see cref="BuildStatus.Failed"/>.</param>
/// <param name="Commit">The commit it made, if any.</param>
public sealed record BuildOutcome(BuildStatus Status, string? Commit = null);

/// <summary>What a running job gets: its log and cancellation.</summary>
public sealed class BuildContext(Action<string> log, CancellationToken token)
{
    /// <summary>Adds a line to the run's log.</summary>
    public void Log(string line) => log(line);

    /// <summary>Cancelled when the server stops.</summary>
    public CancellationToken Token { get; } = token;
}

/// <summary>
/// Runs project jobs (save the model, update a database) one at a time per project, recording
/// each as a <see cref="BuildRun"/> with its log. Callers take the project's lock first
/// (<see cref="LockAsync"/>), check what they need, then hand the lock to <see cref="Start"/>.
/// </summary>
public sealed class BuildQueue(IDataSourceProvider<IGearsRecord, Key> db, ILogger<BuildQueue> logger) : IDisposable
{
    private readonly ConcurrentDictionary<string, SemaphoreSlim> _locks = new();
    private readonly ConcurrentDictionary<string, Task<BuildRun>> _running = new();
    private readonly CancellationTokenSource _stopping = new();

    /// <summary>
    /// Takes <paramref name="project"/>'s lock, waiting at most <paramref name="wait"/>.
    /// Dispose the result to release it, unless it's handed to <see cref="Start"/>.
    /// </summary>
    /// <exception cref="GearsException"><see cref="GearsError.Conflict"/> when a job is still running.</exception>
    public async Task<IDisposable> LockAsync(GearsProject project, TimeSpan? wait = null)
    {
        var gate = _locks.GetOrAdd(project.Id.ToString(), _ => new SemaphoreSlim(1, 1));
        if (!await gate.WaitAsync(wait ?? TimeSpan.FromSeconds(2)))
            throw new GearsException(GearsError.Conflict, "A build is running for this project. Wait for it to finish.");
        return new Releaser(gate);
    }

    /// <summary>Whether the project's lock is taken now (a build, a recreate, a commit): for background work that should wait its turn.</summary>
    public bool IsBusy(GearsProject project)
        => _locks.TryGetValue(project.Id.ToString(), out var gate) && gate.CurrentCount == 0;

    /// <summary>
    /// Records a run and starts <paramref name="job"/> in the background, holding
    /// <paramref name="projectLock"/> until it ends. An exception fails the run.
    /// </summary>
    public BuildRun Start(GearsProject project, GearsUser user, string title, IDisposable projectLock, Func<BuildContext, Task<BuildOutcome>> job)
    {
        var run = db.Insert(new BuildRun
        {
            ProjectId = project.Id,
            UserId = user.Id,
            Title = title,
            Status = BuildStatus.Running,
            Started = DateTime.UtcNow
        });
        var id = run.Id.ToString();
        _running[id] = Task.Run(async () =>
        {
            var log = new StringBuilder();
            var lastSave = DateTime.UtcNow;
            void Log(string line)
            {
                lock (log)
                {
                    log.AppendLine(line);
                    if (DateTime.UtcNow - lastSave < TimeSpan.FromSeconds(1))
                        return;
                    lastSave = DateTime.UtcNow;
                    run.Log = log.ToString();
                }
                Save(run);
            }

            try
            {
                var outcome = await job(new BuildContext(Log, _stopping.Token));
                run.Status = outcome.Status;
                run.Commit = outcome.Commit;
            }
            catch (Exception ex)
            {
                Log(ex is GearsException ? ex.Message : $"Unexpected error: {ex.Message}");
                if (ex is not GearsException)
                    logger.LogError(ex, "Build run {RunId} for project {Project} failed.", id, project.Slug);
                run.Status = BuildStatus.Failed;
            }
            finally
            {
                projectLock.Dispose();
                _running.TryRemove(id, out _);
            }
            lock (log)
                run.Log = log.ToString();
            run.Finished = DateTime.UtcNow;
            Save(run);
            return run;
        });
        return run;
    }

    /// <summary>Waits for a run started by this process (tests, and callers that want to block).</summary>
    public Task<BuildRun> WaitAsync(BuildRun run)
        => _running.TryGetValue(run.Id.ToString(), out var task) ? task : Task.FromResult(Get(run.Id));

    /// <summary>A run.</summary>
    /// <exception cref="GearsException"><see cref="GearsError.NotFound"/>.</exception>
    public BuildRun Get(Key id)
        => db.Find<BuildRun>(q => q.ToList()).FirstOrDefault(r => r.Id == id) ?? throw new GearsException(GearsError.NotFound, "No such build run.");

    /// <summary>A project's latest runs, newest first.</summary>
    public IReadOnlyList<BuildRun> List(GearsProject project, int count = 20)
        => [.. db.Find<BuildRun>(q => q.ToList()).Where(r => r.ProjectId == project.Id).OrderByDescending(r => r.Started).Take(count)];

    private void Save(BuildRun run)
    {
        lock (run)
            db.Update(run);
    }

    /// <inheritdoc/>
    public void Dispose()
    {
        _stopping.Cancel();
        _stopping.Dispose();
    }

    private sealed class Releaser(SemaphoreSlim gate) : IDisposable
    {
        private int _released;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _released, 1) == 0)
                gate.Release();
        }
    }
}
