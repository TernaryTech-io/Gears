using System.Collections.Concurrent;
using System.ComponentModel.DataAnnotations;
using Ternary.Gears.Pipelines;

namespace Ternary.Gears.Pipelines.Tests;

public sealed class Loan
{
    public string? Name { get; set; }
    public string? Account { get; set; }
    public int Pages { get; set; }
}

public sealed class CaseSettings
{
    [Display(Name = "Field", Description = "The value to change.")]
    [Required]
    public string Field { get; set; } = "name";

    public bool Upper { get; set; } = true;
}

/// <summary>Upper- or lower-cases one value: a node working on the JSON.</summary>
[NodeType("Change case", Category = "Transform & Map", Description = "Changes one value's case.")]
public sealed class ChangeCase : Node<CaseSettings>
{
    public override Task<NodeResult> RunAsync(NodeContext context)
    {
        var value = context.State.Get<string>(Settings.Field);
        if (value is null) return Task.FromResult(Skip("There's no value to change."));
        context.State.Set(Settings.Field, Settings.Upper ? value.ToUpperInvariant() : value.ToLowerInvariant());
        return Task.FromResult(Success());
    }
}

/// <summary>Checks the account: a typed node that records field results.</summary>
[NodeType("Check account", Key = "check-account")]
[Outputs("Missing")]
public sealed class CheckAccount : RecordNode<Loan, NoSettings>
{
    public override Task<NodeResult> RunAsync(Loan loan, NodeContext context)
    {
        if (string.IsNullOrEmpty(loan.Account))
        {
            context.State.SetField("Account", FieldResult.NeedsReview("The loan has no account number.", "Account"));
            return Task.FromResult(Output("Missing"));
        }
        context.State.SetField("Account", FieldResult.Ok("Account"));
        loan.Account = loan.Account.Trim();
        return Task.FromResult(Success());
    }
}

/// <summary>One item per page: a node that emits.</summary>
[NodeType("Split pages")]
[Outputs("Page")]
public sealed class SplitPages : RecordNode<Loan, NoSettings>
{
    public override Task<NodeResult> RunAsync(Loan loan, NodeContext context)
    {
        for (var page = 1; page <= loan.Pages; page++)
        {
            var state = WorkState.Of(new System.Text.Json.Nodes.JsonObject { ["page"] = page, ["of"] = loan.Name }, "Page");
            context.Emit(state, "Page", new SourceRef("Loan", $"{loan.Name}#{page}"));
        }
        return Task.FromResult(Success());
    }
}

/// <summary>Records each item it sees; it can be told to throw, or to ask for review.</summary>
[NodeType("Record")]
public sealed class RecordItems(Seen seen) : Node<NoSettings>
{
    public override Task<NodeResult> RunAsync(NodeContext context)
    {
        var count = seen.Add(context.ItemId);
        var name = context.State.Get<string>("name");
        if (name == "throw" && context.Attempt <= seen.ThrowTimes) throw new InvalidOperationException($"Failed on try {context.Attempt}.");
        if (name == "review") return Task.FromResult(Review("Needs a look."));
        if (name == "fail") return Task.FromResult(Failure("Not like this."));
        return Task.FromResult(Success($"seen {count}"));
    }
}

/// <summary>Takes a moment: for workers racing for the same items.</summary>
[NodeType("Slow")]
public sealed class Slow(Seen seen) : Node<NoSettings>
{
    public override async Task<NodeResult> RunAsync(NodeContext context)
    {
        seen.Add(context.ItemId);
        await Task.Delay(2, context.Cancellation);
        return Success();
    }
}

/// <summary>Changes the shape: its state is stored whole.</summary>
[NodeType("Reshape", ChangesShape = true)]
public sealed class Reshape : Node<NoSettings>
{
    public override Task<NodeResult> RunAsync(NodeContext context)
    {
        context.State.Shape = "Document";
        context.State.Set("title", context.State.Get<string>("name"));
        return Task.FromResult(Success());
    }
}

/// <summary>Adds 1 to "count": for long chains.</summary>
[NodeType("Increment")]
public sealed class Increment : Node<NoSettings>
{
    public override Task<NodeResult> RunAsync(NodeContext context)
    {
        context.State.Set("count", context.State.Get<int>("count") + 1);
        return Task.FromResult(Success());
    }
}

/// <summary>What the nodes saw, from DI.</summary>
public sealed class Seen
{
    private readonly ConcurrentDictionary<Guid, int> _items = new();

    public int ThrowTimes { get; set; } = 2;

    /// <summary>The size of each set a set node was given.</summary>
    public ConcurrentBag<int> Sets { get; } = [];

    public int Add(Guid item) => _items.AddOrUpdate(item, 1, (_, n) => n + 1);

    public int Count => _items.Count;

    public IReadOnlyDictionary<Guid, int> Items => _items;
}

/// <summary>A clock the test moves.</summary>
public sealed class TestClock(DateTime start) : TimeProvider
{
    private DateTime _now = start;

    public override DateTimeOffset GetUtcNow() => new(_now, TimeSpan.Zero);

    public void Advance(TimeSpan by) => _now += by;
}

/// <summary>Combines a run's loans by account, once everything before it is done: a barrier.</summary>
[NodeType("Combine by account", Gather = NodeGather.Run, ChangesShape = true)]
[Outputs("Set")]
public sealed class CombineByAccount(Seen seen) : SetNode<NoSettings>
{
    public override Task RunAsync(SetContext context)
    {
        seen.Sets.Add(context.Items.Count);
        foreach (var group in context.Items.GroupBy(i => i.State.Get<string>("account") ?? ""))
        {
            var names = new System.Text.Json.Nodes.JsonArray([.. group.Select(i => (System.Text.Json.Nodes.JsonNode?)i.State.Get<string>("name"))]);
            var state = WorkState.Of(new System.Text.Json.Nodes.JsonObject { ["account"] = group.Key, ["names"] = names }, "LoanSet");
            context.Emit(state, [.. group], "Set", new SourceRef("LoanSet", group.Key));
            foreach (var item in group)
                item.Result = NodeResult.Success("Combined");
        }
        return Task.CompletedTask;
    }
}

/// <summary>Writes each claimed batch at once, recording where each went.</summary>
[NodeType("Bulk import")]
public sealed class BulkImport(Seen seen) : SetNode<NoSettings>
{
    public override Task RunAsync(SetContext context)
    {
        seen.Sets.Add(context.Items.Count);
        foreach (var item in context.Items)
            item.RecordImport(new SourceRef("Target", $"t-{item.State.Get<string>("name")}"));
        return Task.CompletedTask;
    }
}

/// <summary>Maps a loan to a document, which the item carries on as.</summary>
[NodeType("Map to document", ChangesShape = true)]
public sealed class MapToDocument : RecordNode<Loan, NoSettings>
{
    public override Task<NodeResult> RunAsync(Loan loan, NodeContext context)
    {
        context.State.Shape = "Document";
        context.HandOff(new SourceRef("Document", $"doc-{loan.Name}"));
        return Task.FromResult(Success());
    }
}

/// <summary>Waits once (for quiet, or for a minute when "timed" is set), then carries on.</summary>
[NodeType("Wait once")]
public sealed class WaitOnce(Seen seen) : Node<WaitSettings>
{
    public override Task<NodeResult> RunAsync(NodeContext context)
        => Task.FromResult(seen.Add(context.ItemId) == 1
            ? Wait(Settings.Timed ? TimeSpan.FromMinutes(1) : null, "Not yet.")
            : Success());
}

public sealed class WaitSettings
{
    public bool Timed { get; set; }
}
