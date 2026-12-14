using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Ternary.Data;

namespace Ternary.Gears.Pipelines;

/// <summary>
/// The work queue in the environment's database, through the app's Ternary.Data provider for the
/// work records' interface (see <see cref="WorkItemRecord"/>).
/// </summary>
/// <remarks>
/// <para>
/// A claim is a conditional update: the oldest queued items are read, then set Running for this
/// owner only where they're still Queued. The database applies that per row, so when two workers
/// pick the same items each row goes to one of them, and the other reads back only what it got.
/// It needs no locking hints, so it's the same on every relational provider; a loser just claims
/// fewer. (<c>SKIP LOCKED</c> and <c>READPAST</c> would spare the losers that, and can come later
/// if the measurements ask for it.)
/// </para>
/// <para>
/// A completion updates each item only while this owner still holds it, and adds what it made in
/// the same transaction. Relational providers only (SQLite, PostgreSQL, SQL Server, MySQL): the
/// document providers come later.
/// </para>
/// </remarks>
public sealed class DatabaseWorkStore<TRun, TItem, TState, TLineage, TCount, THost, TProfile, TWorker>(IDataSourceProvider provider) : IWorkStore
    where TRun : WorkRunRecord, new()
    where TItem : WorkItemRecord, new()
    where TState : WorkStateRecord, new()
    where TLineage : WorkLineageRecord, new()
    where TCount : WorkCountRecord, new()
    where THost : WorkHostRecord, new()
    where TProfile : WorkProfileRecord, new()
    where TWorker : WorkWorkerRecord, new()
{
    // Large id lists go in slices, so no provider meets its parameter limit.
    private const int Slice = 500;
    private static readonly WorkStatus[] Active = [WorkStatus.Queued, WorkStatus.Running, WorkStatus.Delayed];

    public async Task CreateRunAsync(WorkRun run, CancellationToken cancellation = default)
    {
        await using var db = Open();
        db.Add(ToRecord(run));
        await db.SaveChangesAsync(cancellation);
    }

    public async Task<WorkRun?> GetRunAsync(Guid runId, CancellationToken cancellation = default)
    {
        await using var db = Open();
        var record = await db.Set<TRun>().AsNoTracking().FirstOrDefaultAsync(r => r.RunId == runId, cancellation);
        return record is null ? null : FromRecord(record);
    }

    public async Task<bool> SetRunStatusAsync(Guid runId, RunStatus from, RunStatus to, CancellationToken cancellation = default)
    {
        await using var db = Open();
        return await db.Set<TRun>().Where(r => r.RunId == runId && r.Status == from)
            .ExecuteUpdateAsync(s => s.SetProperty(r => r.Status, to), cancellation) > 0;
    }

    public async Task<WorkRun?> GetOpenRunAsync(string pipeline, string startedBy, CancellationToken cancellation = default)
    {
        await using var db = Open();
        var record = await db.Set<TRun>().AsNoTracking()
            .Where(r => r.Status == RunStatus.Running && r.Pipeline == pipeline && r.StartedBy == startedBy)
            .OrderByDescending(r => r.Started).FirstOrDefaultAsync(cancellation);
        return record is null ? null : FromRecord(record);
    }

    public async Task<bool> TryLockRunAsync(Guid runId, string owner, DateTime now, DateTime until, CancellationToken cancellation = default)
    {
        await using var db = Open();
        DateTime? lockUntil = until;
        return await db.Set<TRun>()
            .Where(r => r.RunId == runId && (r.LockOwner == null || r.LockOwner == owner || r.LockUntil < now))
            .ExecuteUpdateAsync(s => s.SetProperty(r => r.LockOwner, owner).SetProperty(r => r.LockUntil, lockUntil), cancellation) > 0;
    }

    public async Task UnlockRunAsync(Guid runId, string owner, CancellationToken cancellation = default)
    {
        await using var db = Open();
        await db.Set<TRun>().Where(r => r.RunId == runId && r.LockOwner == owner)
            .ExecuteUpdateAsync(s => s.SetProperty(r => r.LockOwner, (string?)null).SetProperty(r => r.LockUntil, (DateTime?)null), cancellation);
    }

    public async Task EnqueueAsync(IReadOnlyCollection<WorkItem> items, IReadOnlyCollection<StateEntry> states, CancellationToken cancellation = default)
    {
        await using var db = Open();
        await using var transaction = await db.Database.BeginTransactionAsync(cancellation);
        foreach (var chunk in items.Chunk(Slice))
        {
            db.AddRange(chunk.Select(ToRecord));
            await db.SaveChangesAsync(cancellation);
            db.ChangeTracker.Clear();
        }
        foreach (var chunk in states.Chunk(Slice))
        {
            db.AddRange(chunk.Select(ToRecord));
            await db.SaveChangesAsync(cancellation);
            db.ChangeTracker.Clear();
        }
        await transaction.CommitAsync(cancellation);
    }

    public async Task<IReadOnlyList<WorkItem>> ClaimAsync(WorkClaim claim, CancellationToken cancellation = default)
    {
        await using var db = Open();
        var keys = claim.NodeKeys.ToList();
        var now = claim.Now;
        var query = SkippingLocked(db).AsNoTracking()
            .Where(i => i.Status == WorkStatus.Queued && keys.Contains(i.NodeKey) && (i.NotBefore == null || i.NotBefore <= now));
        if (claim.RunId is { } runId)
            query = query.Where(i => i.RunId == runId);
        var candidates = await query.OrderBy(i => i.Created).ThenBy(i => i.ItemId).Select(i => i.ItemId).Take(claim.Max).ToListAsync(cancellation);
        if (candidates.Count == 0)
            return [];

        var owner = claim.Owner;
        DateTime? until = claim.LeaseUntil;
        var claimed = new List<WorkItem>();
        foreach (var slice in candidates.Chunk(Slice))
        {
            var ids = slice.ToList();
            await db.Set<TItem>()
                .Where(i => ids.Contains(i.ItemId) && i.Status == WorkStatus.Queued)
                .ExecuteUpdateAsync(s => s
                    .SetProperty(i => i.Status, WorkStatus.Running)
                    .SetProperty(i => i.LeaseOwner, owner)
                    .SetProperty(i => i.LeaseUntil, until), cancellation);
            claimed.AddRange((await db.Set<TItem>().AsNoTracking()
                .Where(i => ids.Contains(i.ItemId) && i.Status == WorkStatus.Running && i.LeaseOwner == owner)
                .ToListAsync(cancellation)).Select(FromRecord));
        }
        return [.. claimed.OrderBy(i => i.Created).ThenBy(i => i.Id)];
    }

    public async Task<int> RenewAsync(string owner, IReadOnlyCollection<Guid> itemIds, DateTime leaseUntil, CancellationToken cancellation = default)
    {
        await using var db = Open();
        DateTime? until = leaseUntil;
        var count = 0;
        foreach (var slice in itemIds.Chunk(Slice))
        {
            var ids = slice.ToList();
            count += await db.Set<TItem>()
                .Where(i => ids.Contains(i.ItemId) && i.Status == WorkStatus.Running && i.LeaseOwner == owner)
                .ExecuteUpdateAsync(s => s.SetProperty(i => i.LeaseUntil, until), cancellation);
        }
        return count;
    }

    public async Task<int> ReleaseExpiredAsync(DateTime now, CancellationToken cancellation = default)
    {
        await using var db = Open();
        return await db.Set<TItem>()
            .Where(i => i.Status == WorkStatus.Running && i.LeaseUntil < now)
            .ExecuteUpdateAsync(s => s
                .SetProperty(i => i.Status, WorkStatus.Queued)
                .SetProperty(i => i.LeaseOwner, (string?)null)
                .SetProperty(i => i.LeaseUntil, (DateTime?)null), cancellation);
    }

    public async Task<int> ReleaseDelayedAsync(IReadOnlySet<string> nodeKeys, CancellationToken cancellation = default)
    {
        await using var db = Open();
        var keys = nodeKeys.ToList();
        return await db.Set<TItem>()
            .Where(i => i.Status == WorkStatus.Delayed && keys.Contains(i.NodeKey))
            .ExecuteUpdateAsync(s => s.SetProperty(i => i.Status, WorkStatus.Queued), cancellation);
    }

    public async Task<IReadOnlySet<Guid>> CompleteAsync(string owner, IReadOnlyCollection<WorkCompletion> completions, CancellationToken cancellation = default)
    {
        if (completions.Count == 0)
            return new HashSet<Guid>();
        try
        {
            return await CompleteAsync(owner, completions, batched: true, cancellation);
        }
        catch (DbUpdateConcurrencyException)
        {
            // A row changed hands between reading and saving it (its lease ran out and another
            // worker claimed it): save again, one conditional update per item.
            return await CompleteAsync(owner, completions, batched: false, cancellation);
        }
    }

    private async Task<IReadOnlySet<Guid>> CompleteAsync(string owner, IReadOnlyCollection<WorkCompletion> completions, bool batched, CancellationToken cancellation)
    {
        var saved = new HashSet<Guid>();
        await using var db = Open();
        await using var transaction = await db.Database.BeginTransactionAsync(cancellation);
        var counts = new Dictionary<(Guid Run, string Node, string Field, FieldStatus Status), int>();

        // Items that finished alike (a set's, mostly) are updated together, 500 at a time, only
        // where this owner still holds them.
        var singles = new List<WorkCompletion>();
        foreach (var group in completions.GroupBy(c => Outcome(c.Item)))
        {
            var outcome = group.First().Item;
            if (group.Count() < 20)
            {
                singles.AddRange(group);
                continue;
            }
            foreach (var slice in group.Select(c => c.Item.Id).Chunk(Slice))
            {
                var ids = slice.ToList();
                var held = await db.Set<TItem>().AsNoTracking()
                    .Where(i => ids.Contains(i.ItemId) && i.Status == WorkStatus.Running && i.LeaseOwner == owner)
                    .Select(i => i.ItemId).ToListAsync(cancellation);
                if (held.Count == 0)
                    continue;
                if (await UpdateAsync(db, owner, held, outcome, cancellation) != held.Count)
                    throw new DbUpdateConcurrencyException("Work items changed hands while they were being saved.");
                saved.UnionWith(held);
            }
        }

        // The rest each finished their own way. Batched: the rows this owner holds are read and
        // saved together, their row versions guarding against a change in between. Otherwise,
        // one conditional update each.
        if (batched)
        {
            var bySlice = singles.ToDictionary(c => c.Item.Id);
            foreach (var slice in singles.Select(c => c.Item.Id).Chunk(Slice))
            {
                var ids = slice.ToList();
                var rows = await db.Set<TItem>()
                    .Where(i => ids.Contains(i.ItemId) && i.Status == WorkStatus.Running && i.LeaseOwner == owner)
                    .ToListAsync(cancellation);
                foreach (var row in rows)
                {
                    Apply(row, bySlice[row.ItemId].Item);
                    saved.Add(row.ItemId);
                }
                await db.SaveChangesAsync(cancellation);
                db.ChangeTracker.Clear();
            }
        }
        else
        {
            foreach (var completion in singles)
                if (await UpdateAsync(db, owner, [completion.Item.Id], completion.Item, cancellation) == 1)
                    saved.Add(completion.Item.Id);
        }

        var added = 0;
        foreach (var completion in completions.Where(c => saved.Contains(c.Item.Id)))
        {
            db.AddRange(completion.NewItems.Select(ToRecord));
            db.AddRange(completion.States.Select(ToRecord));
            db.AddRange(completion.Lineage.Select(ToRecord));
            added += completion.NewItems.Count + completion.States.Count + completion.Lineage.Count;
            if (added >= 2000)
            {
                // Large sets of new rows go in chunks, so the change tracker stays small.
                await db.SaveChangesAsync(cancellation);
                db.ChangeTracker.Clear();
                added = 0;
            }
            foreach (var count in completion.Counts)
            {
                var key = (count.RunId, count.NodeId, count.Field, count.Status);
                counts[key] = counts.GetValueOrDefault(key) + count.Count;
            }
        }

        await AddCountsAsync(db, owner, counts, cancellation);
        await AddProfileAsync(db, owner, completions.Where(c => saved.Contains(c.Item.Id)).SelectMany(c => c.Profile), cancellation);
        await db.SaveChangesAsync(cancellation);
        await transaction.CommitAsync(cancellation);
        return saved;
    }

    // This owner's own profile rows for the runs and nodes in the batch, read once and changed in
    // memory: no other writer uses them. Counts are added; an extreme's row keeps the furthest key.
    private static async Task AddProfileAsync(DbContext db, string owner, IEnumerable<ProfileTally> tallies, CancellationToken cancellation)
    {
        var merged = ValueProfiler.Merge(tallies);
        if (merged.Count == 0)
            return;
        foreach (var group in merged.GroupBy(t => (t.RunId, t.NodeId)))
        {
            var (runId, nodeId) = group.Key;
            var rows = await db.Set<TProfile>().Where(r => r.RunId == runId && r.NodeId == nodeId && r.Owner == owner).ToListAsync(cancellation);
            foreach (var t in group)
            {
                var extreme = ValueProfiler.IsExtreme(t.Kind);
                var row = rows.FirstOrDefault(r => r.Property == t.Property && r.Kind == t.Kind && (extreme || r.Key == t.Key));
                if (row is null)
                {
                    row = new TProfile { RunId = runId, NodeId = nodeId, Property = Cut(t.Property, 200), Kind = t.Kind, Key = Cut(t.Key, ValueProfiler.KeyLength), Owner = owner, Count = t.Count };
                    rows.Add(row);
                    db.Add(row);
                    continue;
                }
                row.Count += t.Count;
                if (extreme && ValueProfiler.Beyond(t.Kind, t.Key, row.Key))
                    row.Key = Cut(t.Key, ValueProfiler.KeyLength);
            }
        }
    }

    private static string Cut(string text, int length) => text.Length > length ? text[..length] : text;

    public async Task<IReadOnlyList<ProfileTally>> GetProfileAsync(Guid runId, string? nodeId, CancellationToken cancellation = default)
    {
        await using var db = Open();
        var query = db.Set<TProfile>().AsNoTracking().Where(r => r.RunId == runId);
        if (nodeId is not null)
            query = query.Where(r => r.NodeId == nodeId);
        return ValueProfiler.Merge((await query.ToListAsync(cancellation)).Select(r => new ProfileTally(r.RunId, r.NodeId, r.Property, r.Kind, r.Key, r.Count)));
    }

    // This owner's own count rows: no other writer uses them, so add to them or make them.
    private static async Task AddCountsAsync(DbContext db, string owner, Dictionary<(Guid, string, string, FieldStatus), int> counts, CancellationToken cancellation)
    {
        foreach (var ((runId, nodeId, field, status), count) in counts)
        {
            var existing = await db.Set<TCount>()
                .Where(c => c.RunId == runId && c.NodeId == nodeId && c.Field == field && c.Status == status && c.Owner == owner)
                .ExecuteUpdateAsync(s => s.SetProperty(c => c.Count, c => c.Count + count), cancellation);
            if (existing == 0)
                db.Add(new TCount { RunId = runId, NodeId = nodeId, Field = field, Status = status, Owner = owner, Count = count });
        }
    }

    private static void Apply(TItem row, WorkItem outcome)
    {
        row.Status = outcome.Status;
        row.Attempt = outcome.Attempt;
        row.NotBefore = outcome.NotBefore;
        row.LeaseOwner = null;
        row.LeaseUntil = null;
        row.Depth = outcome.Depth;
        row.Output = outcome.Output;
        row.Message = outcome.Message;
        row.Started = outcome.Started;
        row.Finished = outcome.Finished;
    }

    // What an item's saved outcome is, for grouping those that are the same.
    private static (WorkStatus, int, DateTime?, int, string?, string?, DateTime?, DateTime?) Outcome(WorkItem i)
        => (i.Status, i.Attempt, i.NotBefore, i.Depth, i.Output, i.Message, i.Started, i.Finished);

    private static Task<int> UpdateAsync(DbContext db, string owner, List<Guid> ids, WorkItem outcome, CancellationToken cancellation)
        => db.Set<TItem>()
            .Where(i => ids.Contains(i.ItemId) && i.Status == WorkStatus.Running && i.LeaseOwner == owner)
            .ExecuteUpdateAsync(s => s
                .SetProperty(i => i.Status, outcome.Status)
                .SetProperty(i => i.Attempt, outcome.Attempt)
                .SetProperty(i => i.NotBefore, outcome.NotBefore)
                .SetProperty(i => i.LeaseOwner, (string?)null)
                .SetProperty(i => i.LeaseUntil, (DateTime?)null)
                .SetProperty(i => i.Depth, outcome.Depth)
                .SetProperty(i => i.Output, outcome.Output)
                .SetProperty(i => i.Message, outcome.Message)
                .SetProperty(i => i.Started, outcome.Started)
                .SetProperty(i => i.Finished, outcome.Finished), cancellation);

    public async Task<int> CancelAsync(Guid runId, string? nodeId = null, Guid? itemId = null, CancellationToken cancellation = default)
    {
        await using var db = Open();
        var query = db.Set<TItem>().Where(i => i.RunId == runId && (i.Status == WorkStatus.Queued || i.Status == WorkStatus.Delayed));
        if (nodeId is not null) query = query.Where(i => i.NodeId == nodeId);
        if (itemId is { } id) query = query.Where(i => i.ItemId == id);
        return await query.ExecuteUpdateAsync(s => s.SetProperty(i => i.Status, WorkStatus.Cancelled), cancellation);
    }

    public async Task<IReadOnlyList<Guid>> GetWaitingRunsAsync(string nodeKey, CancellationToken cancellation = default)
    {
        await using var db = Open();
        return await SkippingLocked(db).AsNoTracking().Where(i => i.Status == WorkStatus.Queued && i.NodeKey == nodeKey)
            .Select(i => i.RunId).Distinct().ToListAsync(cancellation);
    }

    public async Task<int> CountActiveAsync(Guid runId, IReadOnlySet<string> nodeKeys, CancellationToken cancellation = default)
    {
        await using var db = Open();
        var active = Active.ToList();
        var query = db.Set<TItem>().AsNoTracking().Where(i => i.RunId == runId && active.Contains(i.Status));
        if (nodeKeys.Count > 0)
        {
            var keys = nodeKeys.ToList();
            query = query.Where(i => keys.Contains(i.NodeKey));
        }
        return await query.CountAsync(cancellation);
    }

    public async Task<WorkItem?> GetItemAsync(Guid itemId, CancellationToken cancellation = default)
    {
        await using var db = Open();
        var record = await db.Set<TItem>().AsNoTracking().FirstOrDefaultAsync(i => i.ItemId == itemId, cancellation);
        return record is null ? null : FromRecord(record);
    }

    public async Task<IReadOnlyList<StateEntry>> GetStatesAsync(Guid itemId, CancellationToken cancellation = default)
    {
        await using var db = Open();
        return [.. (await db.Set<TState>().AsNoTracking().Where(s => s.ItemId == itemId).ToListAsync(cancellation)).Select(FromRecord)];
    }

    public async Task<IReadOnlyList<WorkItem>> GetItemsAsync(IReadOnlyCollection<Guid> itemIds, CancellationToken cancellation = default)
    {
        await using var db = Open();
        var items = new List<WorkItem>();
        foreach (var slice in itemIds.Distinct().Chunk(Slice))
        {
            var ids = slice.ToList();
            items.AddRange((await db.Set<TItem>().AsNoTracking().Where(i => ids.Contains(i.ItemId)).ToListAsync(cancellation)).Select(FromRecord));
        }
        return items;
    }

    public async Task<IReadOnlyList<StateEntry>> GetStatesAsync(IReadOnlyCollection<Guid> itemIds, CancellationToken cancellation = default)
    {
        await using var db = Open();
        var states = new List<StateEntry>();
        foreach (var slice in itemIds.Distinct().Chunk(Slice))
        {
            var ids = slice.ToList();
            states.AddRange((await db.Set<TState>().AsNoTracking().Where(s => ids.Contains(s.ItemId)).ToListAsync(cancellation)).Select(FromRecord));
        }
        return states;
    }

    public async Task<IReadOnlyList<WorkItem>> GetRunItemsAsync(Guid runId, CancellationToken cancellation = default)
    {
        await using var db = Open();
        return [.. (await db.Set<TItem>().AsNoTracking().Where(i => i.RunId == runId)
            .OrderBy(i => i.Created).ThenBy(i => i.ItemId).ToListAsync(cancellation)).Select(FromRecord)];
    }

    public async Task<IReadOnlyList<NodeCount>> GetNodeCountsAsync(Guid runId, CancellationToken cancellation = default)
    {
        await using var db = Open();
        var rows = await db.Set<TItem>().AsNoTracking().Where(i => i.RunId == runId)
            .GroupBy(i => new { i.NodeId, i.Status })
            .Select(g => new { g.Key.NodeId, g.Key.Status, Count = g.Count() })
            .ToListAsync(cancellation);
        return [.. rows.Select(r => new NodeCount(r.NodeId, r.Status, r.Count))];
    }

    public async Task<IReadOnlyList<OutputCount>> GetOutputCountsAsync(Guid runId, CancellationToken cancellation = default)
    {
        await using var db = Open();
        var rows = await db.Set<TItem>().AsNoTracking()
            .Where(i => i.RunId == runId && i.Output != null && i.Status != WorkStatus.Replaced && i.Status != WorkStatus.RolledBack)
            .GroupBy(i => new { i.NodeId, i.Output })
            .Select(g => new { g.Key.NodeId, g.Key.Output, Count = g.Count() })
            .ToListAsync(cancellation);
        return [.. rows.Select(r => new OutputCount(r.NodeId, r.Output!, r.Count))];
    }

    public async Task<IReadOnlyList<WorkItem>> TakeHeldAsync(IReadOnlyCollection<Guid> itemIds, string owner, DateTime until, CancellationToken cancellation = default)
    {
        List<WorkItem> taken = [];
        await using var db = Open();
        DateTime? lease = until;
        foreach (var slice in itemIds.Distinct().Chunk(Slice))
        {
            var ids = slice.ToList();
            await db.Set<TItem>().Where(i => ids.Contains(i.ItemId) && i.Status == WorkStatus.Review)
                .ExecuteUpdateAsync(s => s
                    .SetProperty(i => i.Status, WorkStatus.Running)
                    .SetProperty(i => i.LeaseOwner, owner)
                    .SetProperty(i => i.LeaseUntil, lease), cancellation);
            taken.AddRange((await db.Set<TItem>().AsNoTracking()
                .Where(i => ids.Contains(i.ItemId) && i.Status == WorkStatus.Running && i.LeaseOwner == owner)
                .ToListAsync(cancellation)).Select(FromRecord));
        }
        return taken;
    }

    public async Task<IReadOnlyList<HeldCount>> GetHeldCountsAsync(string? pipeline, CancellationToken cancellation = default)
    {
        await using var db = Open();
        var query = db.Set<TItem>().AsNoTracking().Where(i => i.Status == WorkStatus.Review);
        if (pipeline is not null)
            query = query.Where(i => i.Pipeline == pipeline);
        var rows = await query.GroupBy(i => new { i.RunId, i.Pipeline, i.NodeId })
            .Select(g => new { g.Key.RunId, g.Key.Pipeline, g.Key.NodeId, Count = g.Count() }).ToListAsync(cancellation);
        return [.. rows.Select(r => new HeldCount(r.RunId, r.Pipeline, r.NodeId, r.Count))];
    }

    public async Task<IReadOnlyList<WorkRun>> ListRunsAsync(string? pipeline, int take, CancellationToken cancellation = default)
    {
        await using var db = Open();
        var query = db.Set<TRun>().AsNoTracking();
        if (pipeline is not null)
            query = query.Where(r => r.Pipeline == pipeline);
        return [.. (await query.OrderByDescending(r => r.Started).Take(take).ToListAsync(cancellation)).Select(FromRecord)];
    }

    public async Task<(IReadOnlyList<WorkItem> Items, int Total)> GetNodeItemsAsync(Guid runId, string nodeId, WorkStatus? status, int skip, int take,
        CancellationToken cancellation = default)
    {
        await using var db = Open();
        var query = db.Set<TItem>().AsNoTracking().Where(i => i.RunId == runId && i.NodeId == nodeId);
        if (status is { } wanted)
            query = query.Where(i => i.Status == wanted);
        var total = await query.CountAsync(cancellation);
        var items = await query.OrderBy(i => i.Created).ThenBy(i => i.ItemId).Skip(skip).Take(take).ToListAsync(cancellation);
        return ([.. items.Select(FromRecord)], total);
    }

    public async Task<IReadOnlyList<FieldCount>> GetFieldCountsAsync(Guid runId, CancellationToken cancellation = default)
    {
        await using var db = Open();
        var rows = await db.Set<TCount>().AsNoTracking().Where(c => c.RunId == runId)
            .GroupBy(c => new { c.NodeId, c.Field, c.Status })
            .Select(g => new { g.Key.NodeId, g.Key.Field, g.Key.Status, Count = g.Sum(c => c.Count) })
            .ToListAsync(cancellation);
        return [.. rows.Select(r => new FieldCount(r.NodeId, r.Field, r.Status, r.Count))];
    }

    public async Task<IReadOnlyList<LineageEntry>> GetLineageAsync(string sourceType, string sourceId, CancellationToken cancellation = default)
    {
        await using var db = Open();
        return [.. (await db.Set<TLineage>().AsNoTracking().Where(l => l.SourceType == sourceType && l.SourceId == sourceId)
            .ToListAsync(cancellation)).Select(FromRecord)];
    }

    public async Task<IReadOnlyList<LineageEntry>> GetRunLineageAsync(Guid runId, CancellationToken cancellation = default)
    {
        await using var db = Open();
        return [.. (await db.Set<TLineage>().AsNoTracking().Where(l => l.RunId == runId).ToListAsync(cancellation)).Select(FromRecord)];
    }

    public async Task<IReadOnlyList<WorkItem>> GetItemsAtAsync(Guid runId, string nodeId, CancellationToken cancellation = default)
    {
        await using var db = Open();
        return [.. (await db.Set<TItem>().AsNoTracking().Where(i => i.RunId == runId && i.NodeId == nodeId)
            .OrderBy(i => i.Created).ThenBy(i => i.ItemId).ToListAsync(cancellation)).Select(FromRecord)];
    }

    public async Task<IReadOnlyList<WorkItem>> GetChildrenAsync(IReadOnlyCollection<Guid> parentIds, CancellationToken cancellation = default)
    {
        List<WorkItem> children = [];
        await using var db = Open();
        foreach (var slice in parentIds.Distinct().Chunk(Slice))
        {
            var ids = slice.Select(id => (Guid?)id).ToList();
            children.AddRange((await db.Set<TItem>().AsNoTracking().Where(i => ids.Contains(i.ParentId)).ToListAsync(cancellation)).Select(FromRecord));
        }
        return children;
    }

    public async Task<int> SetStatusAsync(IReadOnlyCollection<Guid> itemIds, WorkStatus status, string? message, DateTime now, string owner,
        IReadOnlyCollection<FieldTally> counts, CancellationToken cancellation = default)
    {
        await using var db = Open();
        await using var transaction = await db.Database.BeginTransactionAsync(cancellation);
        var changed = 0;
        DateTime? finished = now;
        foreach (var slice in itemIds.Distinct().Chunk(Slice))
        {
            var ids = slice.ToList();
            changed += await db.Set<TItem>().Where(i => ids.Contains(i.ItemId))
                .ExecuteUpdateAsync(s => s
                    .SetProperty(i => i.Status, status)
                    .SetProperty(i => i.Message, message)
                    .SetProperty(i => i.LeaseOwner, (string?)null)
                    .SetProperty(i => i.LeaseUntil, (DateTime?)null)
                    .SetProperty(i => i.Finished, i => i.Finished ?? finished), cancellation);
        }
        var totals = new Dictionary<(Guid, string, string, FieldStatus), int>();
        foreach (var count in counts)
        {
            var key = (count.RunId, count.NodeId, count.Field, count.Status);
            totals[key] = totals.GetValueOrDefault(key) + count.Count;
        }
        await AddCountsAsync(db, owner, totals, cancellation);
        await db.SaveChangesAsync(cancellation);
        await transaction.CommitAsync(cancellation);
        return changed;
    }

    public async Task<IReadOnlyList<LineageEntry>> GetItemLineageAsync(IReadOnlyCollection<Guid> itemIds, CancellationToken cancellation = default)
    {
        List<LineageEntry> lineage = [];
        await using var db = Open();
        foreach (var slice in itemIds.Distinct().Chunk(Slice))
        {
            var ids = slice.ToList();
            lineage.AddRange((await db.Set<TLineage>().AsNoTracking().Where(l => ids.Contains(l.ItemId)).ToListAsync(cancellation)).Select(FromRecord));
        }
        return lineage;
    }

    public async Task<IReadOnlyList<LineageEntry>> GetImportsIntoAsync(string targetType, IReadOnlyCollection<string> targetIds, CancellationToken cancellation = default)
    {
        List<LineageEntry> lineage = [];
        await using var db = Open();
        foreach (var slice in targetIds.Distinct().Chunk(Slice))
        {
            var ids = slice.Select(id => (string?)id).ToList();
            lineage.AddRange((await db.Set<TLineage>().AsNoTracking()
                .Where(l => l.Kind == LineageKind.Import && l.TargetType == targetType && ids.Contains(l.TargetId)).ToListAsync(cancellation)).Select(FromRecord));
        }
        return lineage;
    }

    public async Task<int> RemoveLineageAsync(IReadOnlyCollection<Guid> itemIds, CancellationToken cancellation = default)
    {
        await using var db = Open();
        var removed = 0;
        foreach (var slice in itemIds.Distinct().Chunk(Slice))
        {
            var ids = slice.ToList();
            removed += await db.Set<TLineage>().Where(l => ids.Contains(l.ItemId)).ExecuteDeleteAsync(cancellation);
        }
        return removed;
    }

    public async Task<IReadOnlyList<Guid>> DeleteStatesAsync(string pipeline, DateTime startedBefore, DateTime now, CancellationToken cancellation = default)
    {
        await using var db = Open();
        // Runs that are over: not running, and nothing in them still to do or held for a person.
        var open = new[] { WorkStatus.Queued, WorkStatus.Running, WorkStatus.Delayed, WorkStatus.Review }.ToList();
        var runs = await db.Set<TRun>().AsNoTracking()
            .Where(r => r.Pipeline == pipeline && r.Started < startedBefore && r.Status != RunStatus.Running && r.StatesDeleted == null)
            .Where(r => !db.Set<TItem>().Any(i => i.RunId == r.RunId && open.Contains(i.Status)))
            .Select(r => r.RunId).ToListAsync(cancellation);
        DateTime? deleted = now;
        foreach (var runId in runs)
        {
            await db.Set<TState>().Where(s => db.Set<TItem>().Any(i => i.ItemId == s.ItemId && i.RunId == runId)).ExecuteDeleteAsync(cancellation);
            await db.Set<TRun>().Where(r => r.RunId == runId).ExecuteUpdateAsync(s => s.SetProperty(r => r.StatesDeleted, deleted), cancellation);
        }
        return runs;
    }

    public async Task HeartbeatAsync(WorkerHost host, CancellationToken cancellation = default)
    {
        await using var db = Open();
        var owner = host.Owner;
        var seen = host.LastSeen;
        if (await db.Set<THost>().Where(h => h.Owner == owner).ExecuteUpdateAsync(s => s.SetProperty(h => h.LastSeen, seen), cancellation) > 0)
            return;
        db.Add(new THost
        {
            Owner = host.Owner, Worker = host.Worker, WorkerId = host.WorkerId, Machine = host.Machine, ProcessId = host.ProcessId,
            RuntimeVersion = host.Version, Started = host.Started, LastSeen = host.LastSeen
        });
        await db.SaveChangesAsync(cancellation);
    }

    public async Task<IReadOnlyList<WorkerHost>> GetHostsAsync(CancellationToken cancellation = default)
    {
        await using var db = Open();
        return [.. (await db.Set<THost>().AsNoTracking().ToListAsync(cancellation)).Select(h => new WorkerHost
        {
            Owner = h.Owner, Worker = h.Worker, WorkerId = h.WorkerId, Machine = h.Machine, ProcessId = h.ProcessId, Version = h.RuntimeVersion,
            Started = Utc(h.Started), LastSeen = Utc(h.LastSeen)
        })];
    }

    public async Task<IReadOnlyList<WorkerConfiguration>> GetWorkersAsync(CancellationToken cancellation = default)
    {
        await using var db = Open();
        return [.. (await db.Set<TWorker>().AsNoTracking().ToListAsync(cancellation)).OrderBy(w => w.WorkerId, StringComparer.Ordinal)
            .Select(w => WorkerConfiguration.FromColumns(w.WorkerId, w.RunBy, w.Enabled, w.Pools, w.Settings))];
    }

    public async Task SaveWorkerAsync(WorkerConfiguration worker, DateTime now, CancellationToken cancellation = default)
    {
        await using var db = Open();
        var id = worker.Id;
        var record = await db.Set<TWorker>().FirstOrDefaultAsync(w => w.WorkerId == id, cancellation);
        if (record is null)
            db.Add(record = new TWorker { WorkerId = id });
        record.RunBy = worker.RunBy.ToString();
        record.Enabled = worker.Enabled;
        record.Pools = worker.PoolsJson();
        record.Settings = worker.SettingsJson();
        record.Updated = now;
        await db.SaveChangesAsync(cancellation);
    }

    public async Task<bool> DeleteWorkerAsync(string id, CancellationToken cancellation = default)
    {
        await using var db = Open();
        return await db.Set<TWorker>().Where(w => w.WorkerId == id).ExecuteDeleteAsync(cancellation) > 0;
    }

    /// <summary>
    /// The work items, without those another transaction is writing. On SQL Server, where a
    /// reader otherwise waits for a writer's locks (a large completion's new items), that's
    /// <c>READPAST</c>; PostgreSQL, MySQL and SQLite readers don't wait, so it's the table. Only
    /// for finding work: a count that must see everything (a barrier's) waits instead.
    /// </summary>
    private static IQueryable<TItem> SkippingLocked(DbContext db)
    {
        if (db.Database.ProviderName?.Contains("SqlServer", StringComparison.Ordinal) != true)
            return db.Set<TItem>();
        var entity = db.Model.FindEntityType(typeof(TItem))!;
        var table = entity.GetSchema() is { } schema ? $"[{schema}].[{entity.GetTableName()}]" : $"[{entity.GetTableName()}]";
#pragma warning disable EF1002 // The table name comes from the model, not from input.
        return RelationalQueryableExtensions.FromSqlRaw(db.Set<TItem>(), $"SELECT * FROM {table} WITH (READPAST)");
#pragma warning restore EF1002
    }

    private DbContext Open()
    {
        var source = provider.OpenDataSource();
        if (source is DbContext db && db.Database.IsRelational())
            return db;
        (source as IDisposable)?.Dispose();
        throw new NotSupportedException("Pipelines need a relational database for now (SQLite, PostgreSQL, SQL Server or MySQL); MongoDB and LiteDB come later.");
    }

    private static TRun ToRecord(WorkRun r) => new()
    {
        RunId = r.Id, Pipeline = r.Pipeline, Commit = r.Commit, StartedBy = r.StartedBy, Started = r.Started, Status = r.Status,
        StatesDeleted = r.StatesDeleted
    };

    private static WorkRun FromRecord(TRun r) => new()
    {
        Id = r.RunId, Pipeline = r.Pipeline, Commit = r.Commit, StartedBy = r.StartedBy, Started = Utc(r.Started), Status = r.Status,
        StatesDeleted = Utc(r.StatesDeleted)
    };

    private static TItem ToRecord(WorkItem i) => new()
    {
        ItemId = i.Id, RunId = i.RunId, Pipeline = i.Pipeline, NodeId = i.NodeId, NodeKey = i.NodeKey, Status = i.Status,
        Attempt = i.Attempt, NotBefore = i.NotBefore, LeaseOwner = i.LeaseOwner, LeaseUntil = i.LeaseUntil, ParentId = i.ParentId,
        Depth = i.Depth, SourceType = i.SourceType, SourceId = i.SourceId, Output = i.Output, Message = i.Message,
        Created = i.Created, Started = i.Started, Finished = i.Finished
    };

    private static WorkItem FromRecord(TItem i) => new()
    {
        Id = i.ItemId, RunId = i.RunId, Pipeline = i.Pipeline, NodeId = i.NodeId, Status = i.Status, Attempt = i.Attempt,
        NotBefore = Utc(i.NotBefore), LeaseOwner = i.LeaseOwner, LeaseUntil = Utc(i.LeaseUntil), ParentId = i.ParentId, Depth = i.Depth,
        SourceType = i.SourceType, SourceId = i.SourceId, Output = i.Output, Message = i.Message,
        Created = Utc(i.Created), Started = Utc(i.Started), Finished = Utc(i.Finished)
    };

    private static TState ToRecord(StateEntry s) => new() { ItemId = s.ItemId, Input = s.Input, Kind = s.Kind, Json = s.Json };

    private static StateEntry FromRecord(TState s) => new() { ItemId = s.ItemId, Input = s.Input, Kind = s.Kind, Json = s.Json };

    private static TLineage ToRecord(LineageEntry l) => new()
    {
        RunId = l.RunId, Pipeline = l.Pipeline, NodeId = l.NodeId, Kind = l.Kind, ItemId = l.ItemId, TargetItemId = l.TargetItemId,
        SourceType = l.SourceType, SourceId = l.SourceId, TargetType = l.TargetType, TargetId = l.TargetId, Created = l.Created,
        TargetCreated = l.TargetCreated, Before = l.Before
    };

    private static LineageEntry FromRecord(TLineage l) => new()
    {
        RunId = l.RunId, Pipeline = l.Pipeline, NodeId = l.NodeId, Kind = l.Kind, ItemId = l.ItemId, TargetItemId = l.TargetItemId,
        SourceType = l.SourceType, SourceId = l.SourceId, TargetType = l.TargetType, TargetId = l.TargetId, Created = Utc(l.Created),
        TargetCreated = l.TargetCreated, Before = l.Before
    };

    // Times are stored as UTC; providers that don't keep the kind (SQL Server, SQLite) give it back.
    private static DateTime Utc(DateTime value) => value.Kind == DateTimeKind.Utc ? value : DateTime.SpecifyKind(value, DateTimeKind.Utc);
    private static DateTime? Utc(DateTime? value) => value is { } v ? Utc(v) : null;
}

/// <summary>Registers a pipeline store on the app's provider.</summary>
public static class WorkStoreRegistration
{
    /// <summary>
    /// Registers <see cref="IWorkStore"/> on the work records' interface (whose data source is
    /// already registered, by <c>UsePgSqlDataSource</c> or another), and
    /// <see cref="WorkTables"/> to make their tables.
    /// </summary>
    public static IServiceCollection AddPipelineStore<TRun, TItem, TState, TLineage, TCount, THost, TProfile, TWorker>(this IServiceCollection services,
        Type recordInterface, DataSourceProvider provider)
        where TRun : WorkRunRecord, new()
        where TItem : WorkItemRecord, new()
        where TState : WorkStateRecord, new()
        where TLineage : WorkLineageRecord, new()
        where TCount : WorkCountRecord, new()
        where THost : WorkHostRecord, new()
        where TProfile : WorkProfileRecord, new()
        where TWorker : WorkWorkerRecord, new()
    {
        var config = ITernaryData.GetDynamicConfiguraton(recordInterface, provider);
        services.AddSingleton<IWorkStore>(sp => new DatabaseWorkStore<TRun, TItem, TState, TLineage, TCount, THost, TProfile, TWorker>(
            (IDataSourceProvider)sp.GetRequiredService(config.ServiceType)));
        if (config.BuilderType is { } builderType)
            services.AddTransient(sp => new WorkTables((IDataSourceBuilder)sp.GetRequiredService(builderType),
                (IDataSourceProvider)sp.GetRequiredService(config.ServiceType)));
        return services;
    }
}

/// <summary>Makes the work tables in the environment's database when they're missing.</summary>
public sealed class WorkTables(IDataSourceBuilder builder, IDataSourceProvider provider)
{
    /// <summary>
    /// Adds any missing table; existing ones (and the project's own) are left as they are. On
    /// SQL Server it also turns off lock escalation on the work tables: a large save (a
    /// barrier's set) would otherwise lock a whole table, and every worker would wait on it. On
    /// SQLite it puts the database in WAL mode (kept in the file): otherwise a large write (an
    /// extract's rows, a batch's saves) locks readers out until it ends, and the Gears server's
    /// reads of a run, and other workers, give up after 30 seconds.
    /// </summary>
    /// <exception cref="InvalidOperationException">The builder couldn't.</exception>
    public void EnsureCreated()
    {
        var result = builder.UpdateTables();
        if (!result.IsSuccess)
            throw new InvalidOperationException($"The pipeline tables couldn't be made: {result.Message}", result.Exception);
        using var source = provider.OpenDataSource() as IDisposable;
        if (source is DbContext sqlite && sqlite.Database.ProviderName?.Contains("Sqlite", StringComparison.Ordinal) == true)
            sqlite.Database.ExecuteSqlRaw("PRAGMA journal_mode=WAL;");
        if (source is DbContext db && db.Database.ProviderName?.Contains("SqlServer", StringComparison.Ordinal) == true)
            foreach (var entity in db.Model.GetEntityTypes())
            {
                var table = entity.GetSchema() is { } schema ? $"[{schema}].[{entity.GetTableName()}]" : $"[{entity.GetTableName()}]";
#pragma warning disable EF1002 // The table name comes from the model, not from input.
                db.Database.ExecuteSqlRaw($"ALTER TABLE {table} SET (LOCK_ESCALATION = DISABLE)");
#pragma warning restore EF1002
            }
    }
}
