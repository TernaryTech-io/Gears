namespace Ternary.Gears.Pipelines;

/// <summary>One start of a pipeline. It owns the work items, states and logs it made.</summary>
public sealed class WorkRun
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Pipeline { get; set; } = string.Empty;

    /// <summary>The commit whose definition it runs.</summary>
    public string? Commit { get; set; }

    /// <summary>Who or what started it: a user's id, a trigger.</summary>
    public string? StartedBy { get; set; }

    public DateTime Started { get; set; }
    public RunStatus Status { get; set; } = RunStatus.Running;

    /// <summary>When its items' states were deleted, after the time its pipeline keeps them (UTC).</summary>
    public DateTime? StatesDeleted { get; set; }
}

public enum RunStatus { Running, Completed, Cancelled }

/// <summary>
/// An item at one node: a record on its way through a pipeline. Each hop to another node is a
/// new item whose <see cref="ParentId"/> is the one before, so an item's path is its chain of
/// parents. The record's state after the node is stored beside it (<see cref="StateEntry"/>).
/// </summary>
public sealed class WorkItem
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid RunId { get; set; }
    public string Pipeline { get; set; } = string.Empty;
    public string NodeId { get; set; } = string.Empty;
    public WorkStatus Status { get; set; } = WorkStatus.Queued;

    /// <summary>The try it's on, from 1.</summary>
    public int Attempt { get; set; } = 1;

    /// <summary>It isn't claimed before this (UTC): a retry's wait.</summary>
    public DateTime? NotBefore { get; set; }

    /// <summary>The worker holding it, while it runs.</summary>
    public string? LeaseOwner { get; set; }

    /// <summary>When the holder's claim runs out (UTC) unless renewed; then it's queued again.</summary>
    public DateTime? LeaseUntil { get; set; }

    /// <summary>The item before it on its path, or the one that emitted it.</summary>
    public Guid? ParentId { get; set; }

    /// <summary>Hops since its whole state was last stored (0 when it's stored whole).</summary>
    public int Depth { get; set; }

    /// <summary>The source record it came from, by model and key.</summary>
    public string? SourceType { get; set; }
    public string? SourceId { get; set; }

    /// <summary>The output it left by, once done.</summary>
    public string? Output { get; set; }

    /// <summary>Why it failed, was skipped or needs review.</summary>
    public string? Message { get; set; }

    public DateTime Created { get; set; }
    public DateTime? Started { get; set; }
    public DateTime? Finished { get; set; }

    /// <summary>The worker's claim key: pipeline and node.</summary>
    public string NodeKey => NodeKeyOf(Pipeline, NodeId);

    public static string NodeKeyOf(string pipeline, string nodeId) => $"{pipeline}/{nodeId}";
}

public enum WorkStatus
{
    /// <summary>Waiting for a worker.</summary>
    Queued,
    /// <summary>Claimed by a worker.</summary>
    Running,
    /// <summary>Done; it left by <see cref="WorkItem.Output"/>.</summary>
    Done,
    /// <summary>It failed; it left by Failure, or ended there.</summary>
    Failed,
    /// <summary>The node had nothing to do with it.</summary>
    Skipped,
    /// <summary>Waiting for a person.</summary>
    Review,
    Cancelled,
    /// <summary>Waiting until its node has nothing else queued, then queued again.</summary>
    Delayed,
    /// <summary>Run again: a new item took its place at its node, or it came after one that did.</summary>
    Replaced,
    /// <summary>Rolled back: its node (or one before it) was undone, with what its imports wrote.</summary>
    RolledBack
}

/// <summary>How one record led to another.</summary>
public enum LineageKind
{
    /// <summary>The item carried on as another record (a mapped target, a combined set).</summary>
    HandOff,
    /// <summary>The item was one of several combined into a new item.</summary>
    Combine,
    /// <summary>The item's record was written to a target.</summary>
    Import
}

/// <summary>
/// A link from a source record to the record made from it, kept so a rerun updates the target
/// rather than making it again, and so a rollback knows what an import wrote (the Migrator's
/// SourceMap).
/// </summary>
public sealed class LineageEntry
{
    public Guid RunId { get; set; }
    public string Pipeline { get; set; } = string.Empty;
    public string NodeId { get; set; } = string.Empty;
    public LineageKind Kind { get; set; }

    /// <summary>The item that made the link.</summary>
    public Guid ItemId { get; set; }

    /// <summary>The item the link leads to, when it's one (a combined item).</summary>
    public Guid? TargetItemId { get; set; }

    public string? SourceType { get; set; }
    public string? SourceId { get; set; }
    public string? TargetType { get; set; }
    public string? TargetId { get; set; }
    public DateTime Created { get; set; }

    /// <summary>An import: whether it created the target record (rather than changing it).</summary>
    public bool TargetCreated { get; set; }

    /// <summary>An import that changed the target: its values before, as JSON, so a rollback can restore them (decision 37).</summary>
    public string? Before { get; set; }
}

/// <summary>How many of a run's items at a node have a status.</summary>
public sealed record NodeCount(string NodeId, WorkStatus Status, int Count);

/// <summary>How many items a run holds at a node for a person: the Reviews list.</summary>
public sealed record HeldCount(Guid RunId, string Pipeline, string NodeId, int Count);

/// <summary>How many of a run's items left a node by an output: the canvas's counts.</summary>
public sealed record OutputCount(string NodeId, string Output, int Count);

/// <summary>How many of a run's items left a node with a field in a status: the 80/20, per field.</summary>
public sealed record FieldCount(string NodeId, string Field, FieldStatus Status, int Count);

/// <summary>Field results a worker counted for a run, to add to its totals.</summary>
public sealed record FieldTally(Guid RunId, string NodeId, string Field, FieldStatus Status, int Count);

/// <summary>What a profile counts of a property (decision 38): Analyze's measures.</summary>
public enum ProfileKind
{
    /// <summary>Items that had the property, or should have (the target's).</summary>
    Seen,
    /// <summary>Missing or null.</summary>
    Null,
    /// <summary>Text that's empty or only spaces.</summary>
    Empty,
    /// <summary>A value (its text, cut short), counted while there are few enough to list.</summary>
    Value,
    /// <summary>Values beyond those listed: there are too many distinct ones to count each.</summary>
    Other,
    /// <summary>Text's format: digits as 9, letters as A or a (a run of them as one), the rest as it is.</summary>
    Format,
    /// <summary>The smallest number or date seen.</summary>
    Min,
    /// <summary>The largest number or date seen.</summary>
    Max,
    /// <summary>The shortest text.</summary>
    MinLength,
    /// <summary>The longest text.</summary>
    MaxLength,
    /// <summary>Values that won't fit the target, by why (decision 39).</summary>
    Misfit
}

/// <summary>
/// A count of a profile measure for a run's node (or, for Min and Max and the lengths, the
/// extreme seen, with how many items it covers): added up across workers like field results.
/// </summary>
public sealed record ProfileTally(Guid RunId, string NodeId, string Property, ProfileKind Kind, string Key, int Count);

/// <summary>A worker as it reports itself: where it runs and when it was last seen. The Workers page.</summary>
public sealed class WorkerHost
{
    /// <summary>Its claims' owner name, unique per worker process.</summary>
    public string Owner { get; set; } = string.Empty;

    /// <summary>The worker it is (<see cref="WorkerSettings.Name"/>).</summary>
    public string Worker { get; set; } = string.Empty;

    public string Machine { get; set; } = string.Empty;
    public int ProcessId { get; set; }

    /// <summary>The Worker process it runs in (<see cref="WorkerConfiguration.Id"/>), when it was started with one.</summary>
    public string? WorkerId { get; set; }

    /// <summary>The runtime's version.</summary>
    public string? Version { get; set; }

    public DateTime Started { get; set; }
    public DateTime LastSeen { get; set; }
}

/// <summary>Where a work item came from: a source record, by model and key.</summary>
public sealed record SourceRef(string Type, string Id);

/// <summary>
/// A state stored for a work item. An item's state after its node is stored as what the node
/// changed (a merge patch over the state it was given), whole where the shape changed or the
/// chain of patches got long, or not at all when nothing changed. A first item also has the
/// state it starts with (<see cref="Input"/>).
/// </summary>
public sealed class StateEntry
{
    public Guid ItemId { get; set; }

    /// <summary>The state the item starts with, rather than the one after its node.</summary>
    public bool Input { get; set; }

    public StateKind Kind { get; set; }
    public string Json { get; set; } = "{}";
}

public enum StateKind { Whole, Patch }
