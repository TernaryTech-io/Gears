using System.ComponentModel.DataAnnotations;
using Ternary.Data;

namespace Ternary.Gears.Pipelines;

// The work tables' columns. An app's Gears-owned GearsWork.cs derives a record from each, on its
// own record interface, because Ternary.Data finds an interface's data sources only in that
// interface's assembly, and an app references only its own provider:
//
//   public interface IGearsWorkRecord : IRecord { }
//   [DbTable("gears_work_run")]   public class GearsWorkRun : WorkRunRecord, IGearsWorkRecord { }
//   [DbTable("gears_work_item")]  public class GearsWorkItem : WorkItemRecord, IGearsWorkRecord { }
//   [DbTable("gears_work_state")] public class GearsWorkState : WorkStateRecord, IGearsWorkRecord { }
//   (and gears_work_lineage, gears_work_count, gears_work_host and gears_work_profile likewise)
//
// Records refer to each other by Guid, never by navigation, so the tables work on every provider.

/// <summary>A run's columns (<see cref="WorkRun"/>).</summary>
public abstract class WorkRunRecord : RecordBase
{
    [DbIndex(Unique = true)]
    public Guid RunId { get; set; }

    [MaxLength(200)]
    public string Pipeline { get; set; } = string.Empty;

    [MaxLength(100)]
    public string? Commit { get; set; }

    [MaxLength(200)]
    public string? StartedBy { get; set; }

    public DateTime Started { get; set; }
    public RunStatus Status { get; set; }

    /// <summary>The worker gathering one of the run's barriers, so two never split a set.</summary>
    [MaxLength(300)]
    public string? LockOwner { get; set; }

    public DateTime? LockUntil { get; set; }

    public DateTime? StatesDeleted { get; set; }
}

/// <summary>A work item's columns (<see cref="WorkItem"/>).</summary>
public abstract class WorkItemRecord : RecordBase
{
    [DbIndex(Unique = true)]
    public Guid ItemId { get; set; }

    [DbIndex]
    public Guid RunId { get; set; }

    [MaxLength(200)]
    public string Pipeline { get; set; } = string.Empty;

    [MaxLength(200)]
    public string NodeId { get; set; } = string.Empty;

    /// <summary>Pipeline and node together: what a worker claims by.</summary>
    [MaxLength(401)]
    [DbIndex(GroupId = 1)]
    public string NodeKey { get; set; } = string.Empty;

    [DbIndex(GroupId = 1)]
    public WorkStatus Status { get; set; }

    public int Attempt { get; set; }
    public DateTime? NotBefore { get; set; }

    [MaxLength(300)]
    public string? LeaseOwner { get; set; }

    public DateTime? LeaseUntil { get; set; }

    [DbIndex]
    public Guid? ParentId { get; set; }

    public int Depth { get; set; }

    [MaxLength(200)]
    public string? SourceType { get; set; }

    [MaxLength(400)]
    public string? SourceId { get; set; }

    [MaxLength(200)]
    public string? Output { get; set; }

    public string? Message { get; set; }
    public DateTime Created { get; set; }
    public DateTime? Started { get; set; }
    public DateTime? Finished { get; set; }
}

/// <summary>A stored state's columns (<see cref="StateEntry"/>).</summary>
public abstract class WorkStateRecord : RecordBase
{
    [DbIndex]
    public Guid ItemId { get; set; }

    public bool Input { get; set; }
    public StateKind Kind { get; set; }
    public string Json { get; set; } = "{}";
}

/// <summary>A lineage link's columns (<see cref="LineageEntry"/>).</summary>
public abstract class WorkLineageRecord : RecordBase
{
    [DbIndex]
    public Guid RunId { get; set; }

    [MaxLength(200)]
    public string Pipeline { get; set; } = string.Empty;

    [MaxLength(200)]
    public string NodeId { get; set; } = string.Empty;

    public LineageKind Kind { get; set; }
    public Guid ItemId { get; set; }
    public Guid? TargetItemId { get; set; }

    [MaxLength(200)]
    [DbIndex(GroupId = 1)]
    public string? SourceType { get; set; }

    [MaxLength(400)]
    [DbIndex(GroupId = 1)]
    public string? SourceId { get; set; }

    [MaxLength(200)]
    public string? TargetType { get; set; }

    [MaxLength(400)]
    public string? TargetId { get; set; }

    public DateTime Created { get; set; }
    public bool TargetCreated { get; set; }
    public string? Before { get; set; }
}

/// <summary>
/// One worker's count of a field's results at a node in a run. Each worker keeps its own rows, so
/// workers never write the same one; a run's total is their sum.
/// </summary>
public abstract class WorkCountRecord : RecordBase
{
    [DbIndex(GroupId = 1, Unique = true)]
    public Guid RunId { get; set; }

    [MaxLength(200)]
    [DbIndex(GroupId = 1, Unique = true)]
    public string NodeId { get; set; } = string.Empty;

    [MaxLength(200)]
    [DbIndex(GroupId = 1, Unique = true)]
    public string Field { get; set; } = string.Empty;

    [DbIndex(GroupId = 1, Unique = true)]
    public FieldStatus Status { get; set; }

    [MaxLength(300)]
    [DbIndex(GroupId = 1, Unique = true)]
    public string Owner { get; set; } = string.Empty;

    public int Count { get; set; }
}

/// <summary>
/// One worker's count of a profile measure at a node in a run (Analyze's, decision 40): a value,
/// a format, a misfit, or an extreme (Min, Max and the lengths keep the furthest key). Each worker
/// keeps its own rows, as with <see cref="WorkCountRecord"/>; a run's profile is their sum.
/// </summary>
public abstract class WorkProfileRecord : RecordBase
{
    [DbIndex(GroupId = 1)]
    public Guid RunId { get; set; }

    [MaxLength(200)]
    [DbIndex(GroupId = 1)]
    public string NodeId { get; set; } = string.Empty;

    [MaxLength(200)]
    public string Property { get; set; } = string.Empty;

    public ProfileKind Kind { get; set; }

    /// <summary>The value, format or reason (cut to <see cref="ValueProfiler.KeyLength"/>); empty for plain counts.</summary>
    [MaxLength(100)]
    public string Key { get; set; } = string.Empty;

    [MaxLength(300)]
    public string Owner { get; set; } = string.Empty;

    public int Count { get; set; }
}

/// <summary>A worker's registration (<see cref="WorkerHost"/>).</summary>
public abstract class WorkHostRecord : RecordBase
{
    [MaxLength(300)]
    [DbIndex(Unique = true)]
    public string Owner { get; set; } = string.Empty;

    [MaxLength(200)]
    public string Worker { get; set; } = string.Empty;

    [MaxLength(200)]
    public string Machine { get; set; } = string.Empty;

    public int ProcessId { get; set; }

    /// <summary>The Worker it runs in (<see cref="WorkWorkerRecord"/>'s id), when it was started with one.</summary>
    [MaxLength(100)]
    public string? WorkerId { get; set; }

    /// <summary>The runtime's version (<c>Version</c> is the record's own, from RecordBase).</summary>
    [MaxLength(50)]
    public string? RuntimeVersion { get; set; }

    public DateTime Started { get; set; }
    public DateTime LastSeen { get; set; }
}

/// <summary>
/// One of an environment's Workers (Project-Build-Plan step 5): a Worker process started with
/// <c>--worker-id</c> reads its row by its id, and runs the pools it lists with their settings
/// (<see cref="WorkerConfiguration"/>).
/// </summary>
public abstract class WorkWorkerRecord : RecordBase
{
    [MaxLength(100)]
    [DbIndex(Unique = true)]
    public string WorkerId { get; set; } = string.Empty;

    /// <summary><see cref="WorkerRunBy"/>: whether Gears starts it.</summary>
    [MaxLength(20)]
    public string RunBy { get; set; } = nameof(WorkerRunBy.Gears);

    public bool Enabled { get; set; } = true;

    /// <summary>The pools it runs, as a JSON array of names; empty for every pool.</summary>
    public string Pools { get; set; } = "[]";

    /// <summary>Its settings per pool, as a JSON object of <see cref="PoolSettings"/> by pool name.</summary>
    public string Settings { get; set; } = "{}";

    public DateTime Updated { get; set; }
}
