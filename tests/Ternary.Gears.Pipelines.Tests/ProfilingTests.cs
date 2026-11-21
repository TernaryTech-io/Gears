using System.ComponentModel.DataAnnotations;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using Ternary.Gears.Pipelines;
using Ternary.Gears.Pipelines.Data;
using Ternary.Gears.Pipelines.Standard;

namespace Ternary.Gears.Pipelines.Tests;

/// <summary>A target shape for Analyze: a short number, a required whole total, a due date.</summary>
public class ProfileOrder
{
    [MaxLength(5)]
    public string? Number { get; set; }

    [Required]
    public int Total { get; set; }

    public DateTime? Due { get; set; }
}

/// <summary>Adds an item's name and pages to the profile, as Analyze would: for the store tests.</summary>
[NodeType("Profile pages", Key = "test-profile")]
public sealed class TestProfile : Node<NoSettings>
{
    public override Task<NodeResult> RunAsync(NodeContext context)
    {
        context.AddToProfile("name", ProfileKind.Seen);
        context.AddToProfile("name", ProfileKind.Value, context.State.Get<string>("name") ?? "");
        var pages = context.State.Get<int>("pages").ToString(System.Globalization.CultureInfo.InvariantCulture);
        context.AddToProfile("pages", ProfileKind.Min, pages);
        context.AddToProfile("pages", ProfileKind.Max, pages);
        return Task.FromResult(Success());
    }
}

/// <summary>
/// A5 step 4 (decisions 38, 39): Analyze profiles the values that pass, per property, and counts
/// those that won't fit its target; the run's profile adds up what each item counted.
/// </summary>
public sealed class ProfilingTests
{
    private static ProfileTally Get(IReadOnlyList<ProfileTally> profile, string property, ProfileKind kind, string key = "")
        => profile.Single(p => p.Property == property && p.Kind == kind && (ValueProfiler.IsExtreme(kind) || p.Key == key));

    private static int Count(IReadOnlyList<ProfileTally> profile, string property, ProfileKind kind, string key = "")
        => profile.Where(p => p.Property == property && p.Kind == kind && p.Key == key).Sum(p => p.Count);

    [Theory]
    [InlineData("2026-01-31", "9999-99-99")]
    [InlineData("N-0042", "A-9999")]
    [InlineData("Smith, Jo", "Aa, Aa")]
    [InlineData("acct#12", "a#99")]
    public void A_format_marks_digits_and_letters(string text, string format) => Assert.Equal(format, ValueProfiler.Format(text));

    [Fact]
    public void A_misfit_says_why_a_value_wont_fit()
    {
        var number = new ProfileTargetProperty("Number", typeof(string), false, 5);
        var total = new ProfileTargetProperty("Total", typeof(int), true, null);
        var due = new ProfileTargetProperty("Due", typeof(DateTime?), false, null);
        Assert.Null(ValueProfiler.Misfit(JsonValue.Create("N-1"), number));
        Assert.Equal("Longer than 5", ValueProfiler.Misfit(JsonValue.Create("N-00001"), number));
        Assert.Null(ValueProfiler.Misfit(JsonValue.Create(5), total));
        Assert.Null(ValueProfiler.Misfit(JsonValue.Create("42"), total));
        Assert.Equal("Not a whole number", ValueProfiler.Misfit(JsonValue.Create("abc"), total));
        Assert.Equal("Not a whole number", ValueProfiler.Misfit(JsonValue.Create(3_000_000_000L), total));
        Assert.Null(ValueProfiler.Misfit(JsonValue.Create("2026-01-31"), due));
        Assert.Equal("Not a date", ValueProfiler.Misfit(JsonValue.Create("31/01/2026"), due));
    }

    [Fact]
    public void Past_the_limit_values_are_counted_as_others()
    {
        var limits = new ProfileLimits();
        var measures = Enumerable.Range(0, ProfileLimits.MaxValues + 5)
            .SelectMany(i => ValueProfiler.Profile(new JsonObject { ["id"] = $"id{i}" }, null, limits)).ToList();
        Assert.Equal(ProfileLimits.MaxValues, measures.Count(m => m.Kind == ProfileKind.Value));
        Assert.Equal(5, measures.Count(m => m.Kind == ProfileKind.Other && m.Key == ""));
    }

    [Fact]
    public async Task Analyze_profiles_a_runs_items_against_its_target()
    {
        var pipeline = new PipelineDefinition
        {
            Name = "orders",
            Nodes = [new NodeDefinition { Id = "analyze", Type = "Analyze", Settings = new JsonObject { ["target"] = "ProfileOrder" } }]
        };
        var services = new ServiceCollection();
        services.AddSingleton(sp => new GearsModels(sp, [], [typeof(ProfileOrder)]));
        var runtime = new PipelineRuntime(new InMemoryWorkStore(), NodeTypeRegistry.FromAssemblies(typeof(AnalyzeNode).Assembly), [pipeline],
            services.BuildServiceProvider());
        WorkSeed Seed(JsonObject values) => new(WorkState.Of(values));
        var run = await runtime.StartAsync("orders",
        [
            Seed(new JsonObject { ["number"] = "N-1", ["total"] = "5", ["due"] = "2026-01-31" }),
            Seed(new JsonObject { ["number"] = "N-0002x", ["total"] = "abc", ["due"] = "31/01/2026" }),
            Seed(new JsonObject { ["number"] = "", ["total"] = null }),
            Seed(new JsonObject { ["number"] = "N-3", ["total"] = 7, ["extra"] = "x" })
        ]);
        var worker = runtime.Worker(new WorkerSettings());
        while (await worker.RunOnceAsync() > 0) { }
        Assert.All(await runtime.Store.GetRunItemsAsync(run.Id), i => Assert.Equal(WorkStatus.Done, i.Status));

        var profile = await runtime.Store.GetProfileAsync(run.Id, "analyze");
        // Number: by the target's name, one empty, one too long, two of one format.
        Assert.Equal((4, 1, 1), (Count(profile, "Number", ProfileKind.Seen), Count(profile, "Number", ProfileKind.Empty),
            Count(profile, "Number", ProfileKind.Misfit, "Longer than 5")));
        Assert.Equal(2, Count(profile, "Number", ProfileKind.Format, "A-9"));
        Assert.Equal(("0", "7"), (Get(profile, "Number", ProfileKind.MinLength).Key, Get(profile, "Number", ProfileKind.MaxLength).Key));
        // Total: one isn't a number, one is missing though required; the range covers text and numbers.
        Assert.Equal((1, 1, 1), (Count(profile, "Total", ProfileKind.Misfit, "Not a whole number"), Count(profile, "Total", ProfileKind.Misfit, "Missing, but required"),
            Count(profile, "Total", ProfileKind.Null)));
        Assert.Equal(("5", "7"), (Get(profile, "Total", ProfileKind.Min).Key, Get(profile, "Total", ProfileKind.Max).Key));
        // Due: missing from two (counted as null), two formats, one that isn't a date.
        Assert.Equal((4, 2, 1), (Count(profile, "Due", ProfileKind.Seen), Count(profile, "Due", ProfileKind.Null), Count(profile, "Due", ProfileKind.Misfit, "Not a date")));
        Assert.Equal("2026-01-31", Get(profile, "Due", ProfileKind.Min).Key);
        // A value the target doesn't have.
        Assert.Equal(1, Count(profile, "extra", ProfileKind.Misfit, "Not in ProfileOrder"));
    }
}
