using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using Ternary.Gears.Pipelines;

namespace Ternary.Gears.Pipelines.Tests;

// Phase A1's exit test: the shape of the Migrator's BMO conversion, rebuilt as code node types,
// on generated data (never the client's). TSV files of commercial loans, retail loans and retail
// deposits are extracted, combined into sets by SourceId (a document's rows), mapped to a
// document with keywords (required by document type), and written as tagged DIP files. Two
// workers run it while a third host claims items and dies.
//
// GEARS_PIPELINE_ROWS sets the size (the default is small, for every test run); the exit test is
// 100,000 on PostgreSQL and SQL Server:
//   GEARS_PIPELINE_ROWS=100000 dotnet test --filter "FullyQualifiedName~BmoScale"

public sealed class SqliteBmoScaleTests(SqliteWorkStoreHost host) : BmoScaleTests<SqliteWorkStoreHost>(host);

public sealed class PgSqlBmoScaleTests(PgSqlWorkStoreHost host) : BmoScaleTests<PgSqlWorkStoreHost>(host);

public sealed class MsSqlBmoScaleTests(MsSqlWorkStoreHost host) : BmoScaleTests<MsSqlWorkStoreHost>(host);

[Trait("Category", "Scale")]
public abstract class BmoScaleTests<THost>(THost host) : IClassFixture<THost> where THost : WorkStoreHost
{
    private static readonly NodeTypeRegistry Types = NodeTypeRegistry.FromAssemblies(typeof(TsvExtract).Assembly);

    [Fact]
    public async Task The_BMO_pipeline_runs_with_two_workers_and_a_host_that_dies()
    {
        Assert.SkipWhen(host.Unavailable is not null, host.Unavailable ?? "");
        var rows = int.TryParse(Environment.GetEnvironmentVariable("GEARS_PIPELINE_ROWS"), out var n) ? n : 3000;
        var folder = Directory.CreateTempSubdirectory("gears-bmo-");
        try
        {
            var data = BmoData.Generate(rows, folder.FullName, seed: 17);
            var pipeline = new PipelineDefinition
            {
                Name = $"bmo{Guid.NewGuid():N}"[..20],
                Stages = PipelineStage.Defaults(),
                Nodes =
                [
                    new() { Id = "extract", Type = "TsvExtract", Stage = "extract" },
                    new() { Id = "combine", Type = "CombineBySourceId", Stage = "organize" },
                    // Its own worker, started once the dying host has taken some of its items.
                    new() { Id = "map", Type = "MapToDip", Stage = "transform", Worker = "mapper" },
                    new() { Id = "write", Type = "WriteDip", Stage = "import", Settings = new JsonObject { ["folder"] = folder.FullName } }
                ],
                Connections =
                [
                    new() { From = "extract", Output = "Row", To = "combine" },
                    new() { From = "combine", Output = "Set", To = "map" },
                    new() { From = "map", To = "write" }
                ]
            };
            var trace = new System.Collections.Concurrent.ConcurrentQueue<string>();
            var traceClock = Stopwatch.StartNew();
            var tally = new BmoTally();
            var services = new ServiceCollection().AddSingleton(tally).BuildServiceProvider();
            var logs = Microsoft.Extensions.Logging.LoggerFactory.Create(b => Microsoft.Extensions.Logging.LoggingBuilderExtensions.AddProvider(b, new TraceLogs(t => trace.Enqueue($"{traceClock.ElapsedMilliseconds,7} {t}"))));
            var runtime = new PipelineRuntime(host.Store, Types, [pipeline], services, logs);
            var settings = new WorkerSettings { BatchSize = 1000, Concurrency = 8, PollInterval = TimeSpan.FromMilliseconds(100) };

            var clock = Stopwatch.StartNew();
            var run = await runtime.StartAsync(pipeline.Name, data.Files.Select(f => new WorkSeed(
                WorkState.Of(new JsonObject { ["path"] = f }, "TsvFile"), new SourceRef("TsvFile", Path.GetFileName(f)))), "scale test");

            using var stop = new CancellationTokenSource();
            // Two hosts, each running the default worker (Extract, Combine, Write) now.
            var running = Enumerable.Range(0, 2).Select(_ => Task.Run(() => runtime.Worker(settings).RunAsync(stop.Token))).ToList();

            // A host claims some items at Map, then dies: it never saves them or renews them. Map's
            // own workers start after it, so it always gets some.
            var mapKey = WorkItem.NodeKeyOf(pipeline.Name, "map");
            IReadOnlyList<WorkItem> lost = [];
            var limit = TimeSpan.FromMinutes(Math.Max(5, rows / 2000.0));
            while (lost.Count == 0)
            {
                Assert.True(clock.Elapsed < limit, $"No items reached Map within {limit}.");
                var now = DateTime.UtcNow;
                // Like a worker, it asks again when a claim fails (SQL Server may pick it as a deadlock victim).
                try { lost = await host.Store.ClaimAsync(new WorkClaim("killed-host", new HashSet<string> { mapKey }, 200, now, now.AddSeconds(3))); }
                catch (Exception ex) { trace.Enqueue($"{traceClock.ElapsedMilliseconds,7} killed host's claim failed: {ex.Message.Split(Environment.NewLine)[0]}"); }
                if (lost.Count == 0) await Task.Delay(50);
            }
            var mapper = new WorkerSettings { Name = "mapper", BatchSize = settings.BatchSize, Concurrency = settings.Concurrency, PollInterval = settings.PollInterval };
            running.AddRange(Enumerable.Range(0, 2).Select(_ => Task.Run(() => runtime.Worker(mapper).RunAsync(stop.Token))));
            var stages = new Dictionary<string, TimeSpan> { ["extracted and combined"] = clock.Elapsed };

            WorkRun? state = null;
            while (clock.Elapsed < TimeSpan.FromMinutes(Math.Max(10, rows / 500.0)))
            {
                state = await host.Store.GetRunAsync(run.Id);
                if (state?.Status == RunStatus.Completed) break;
                await Task.Delay(250);
            }
            stages["finished"] = clock.Elapsed;
            await stop.CancelAsync();
            await Task.WhenAll(running);

            var output = TestContext.Current.TestOutputHelper;
            output?.WriteLine($"{typeof(THost).Name}: {rows:N0} rows, {data.Documents:N0} documents, {data.Review:N0} for review");
            foreach (var t in trace) output?.WriteLine(t);
            foreach (var (stage, at) in stages)
                output?.WriteLine($"  {stage}: {at.TotalSeconds:N1} s");
            output?.WriteLine($"  {rows / stages["finished"].TotalSeconds:N0} rows a second end to end");

            Assert.Equal(RunStatus.Completed, state?.Status);
            Assert.NotEmpty(lost);

            var nodes = await host.Store.GetNodeCountsAsync(run.Id);
            int Count(string node, WorkStatus status) => nodes.Where(c => c.NodeId == node && c.Status == status).Sum(c => c.Count);
            Assert.Equal(data.Files.Count, Count("extract", WorkStatus.Done));
            Assert.Equal(rows, Count("combine", WorkStatus.Done));
            Assert.Equal(data.Documents - data.Review, Count("map", WorkStatus.Done));
            Assert.Equal(data.Review, Count("map", WorkStatus.Review));
            Assert.Equal(data.Documents - data.Review, Count("write", WorkStatus.Done));
            Assert.DoesNotContain(nodes, c => c.Status is WorkStatus.Running or WorkStatus.Queued or WorkStatus.Failed);

            // Every document was mapped once, and written once, though two workers ran and a host died holding some.
            Assert.Equal(data.Documents, tally.Mapped.Count);
            Assert.All(tally.Mapped.Values, c => Assert.Equal(1, c));
            Assert.All(tally.Written.Values, c => Assert.Equal(1, c));
            foreach (var item in await host.Store.GetItemsAsync([.. lost.Select(l => l.Id)]))
                Assert.Contains(item.Status, new[] { WorkStatus.Done, WorkStatus.Review });

            var fields = await host.Store.GetFieldCountsAsync(run.Id);
            Assert.Equal(data.MissingAccount, fields.Where(f => f is { NodeId: "map", Field: "Account", Status: FieldStatus.NeedsReview }).Sum(f => f.Count));
            Assert.Equal(data.BadDate, fields.Where(f => f is { NodeId: "map", Field: "DocDate", Status: FieldStatus.NeedsReview }).Sum(f => f.Count));

            var lineage = await host.Store.GetRunLineageAsync(run.Id);
            Assert.Equal(rows, lineage.Count(l => l.Kind == LineageKind.Combine));
            Assert.Equal(data.Documents, lineage.Count(l => l.Kind == LineageKind.HandOff));
            Assert.Equal(data.Documents - data.Review, lineage.Count(l => l.Kind == LineageKind.Import));

            var written = folder.GetFiles("*.dip").Sum(f => File.ReadLines(f.FullName).Count(l => l == "BEGIN:"));
            Assert.Equal(data.Documents - data.Review, written);
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }
}

/// <summary>Counts what the nodes did, to show nothing ran twice.</summary>
public sealed class BmoTally
{
    public ConcurrentDictionary<string, int> Mapped { get; } = new();
    public ConcurrentDictionary<string, int> Written { get; } = new();
}

/// <summary>A row of a BMO intake file, in one of three source models.</summary>
public sealed class BmoRow
{
    public string Type { get; set; } = "";
    public string SourceId { get; set; } = "";
    public string DocName { get; set; } = "";
    public string? Account { get; set; }
    public string? LoanNum { get; set; }
    public string? DocDate { get; set; }
}

/// <summary>A document's rows combined: the first is the primary, the rest are kept as data only.</summary>
public sealed class BmoSet
{
    public string SourceId { get; set; } = "";
    public BmoRow Primary { get; set; } = new();
    public int Rows { get; set; }
}

/// <summary>Generated intake files, and what the pipeline should make of them.</summary>
public sealed record BmoData(IReadOnlyList<string> Files, int Documents, int Review, int MissingAccount, int BadDate)
{
    // The crosswalk from a source document name to the target document type, and the keywords each type requires.
    public static readonly Dictionary<string, (string DocType, string[] Required)> Crosswalk = new()
    {
        ["Promissory Note"] = ("COM Loan Note", ["Account", "LoanNum"]),
        ["Guaranty"] = ("COM Guaranty", ["Account"]),
        ["Installment Contract"] = ("RTL Loan Contract", ["Account", "LoanNum"]),
        ["Signature Card"] = ("RTL Signature Card", ["Account"])
    };

    private static readonly Dictionary<string, string[]> Names = new()
    {
        ["COMLOAN"] = ["Promissory Note", "Guaranty"],
        ["RTLLOAN"] = ["Installment Contract"],
        ["RTLDEP"] = ["Signature Card"]
    };

    public static BmoData Generate(int rows, string folder, int seed)
    {
        var random = new Random(seed);
        var lines = new List<string>();
        int documents = 0, review = 0, missingAccount = 0, badDate = 0;
        var types = Names.Keys.ToArray();
        while (lines.Count < rows)
        {
            var type = types[documents % types.Length];
            var guid = new Guid(random.GetItems<byte>([.. Enumerable.Range(0, 256).Select(b => (byte)b)], 16)).ToString();
            var name = random.NextDouble() < 0.01 ? "Unknown Form" : random.GetItems(Names[type], 1)[0];
            var account = random.NextDouble() < 0.03 ? null : random.Next(10_000_000, 99_999_999).ToString(CultureInfo.InvariantCulture);
            var loan = type != "RTLDEP" && random.NextDouble() >= 0.02 ? random.Next(100_000, 999_999).ToString(CultureInfo.InvariantCulture) : null;
            var date = random.NextDouble() < 0.02 ? "31-feb-21" : new DateTime(2015, 1, 1).AddDays(random.Next(0, 3000)).ToString("dd-MMM-yy", CultureInfo.InvariantCulture).ToLowerInvariant();
            documents++;

            // The primary row decides: its rules are the ones checked (the duplicates are data only).
            var known = Crosswalk.TryGetValue(name, out var target);
            var accountMissing = account is null;
            var loanMissing = known && target.Required.Contains("LoanNum") && loan is null;
            var dateBad = date == "31-feb-21";
            if (accountMissing) missingAccount++;
            if (dateBad) badDate++;
            if (!known || accountMissing || loanMissing || dateBad) review++;

            lines.Add(string.Join('\t', type, guid, name, account, loan, date));
            // About one document in five has a second row: the same document, scanned twice.
            if (random.NextDouble() < 0.2 && lines.Count < rows)
                lines.Add(string.Join('\t', type, guid, name, random.Next(10_000_000, 99_999_999), loan, date));
        }

        var files = new List<string>();
        foreach (var (chunk, index) in lines.Chunk(10_000).Select((c, i) => (c, i)))
        {
            var path = Path.Combine(folder, $"DigitalLibrary_{index:D3}.tsv");
            File.WriteAllLines(path, ["TYPE\tFILENETGUID\tDOCNAME\tACCOUNT\tLOANNUM\tDOCDATE", .. chunk]);
            files.Add(path);
        }
        return new BmoData(files, documents, review, missingAccount, badDate);
    }
}

/// <summary>Extract: one item per row of a TSV file, in its source model's shape.</summary>
[NodeType("Extract TSV", Category = "Extract & Analyze")]
[Outputs("Row")]
public sealed class TsvExtract : Node<NoSettings>
{
    public override async Task<NodeResult> RunAsync(NodeContext context)
    {
        var path = context.State.Get<string>("path")!;
        var line = 0;
        foreach (var text in (await File.ReadAllLinesAsync(path, context.Cancellation)).Skip(1))
        {
            line++;
            var cells = text.Split('\t');
            var row = new BmoRow
            {
                Type = cells[0], SourceId = cells[1], DocName = cells[2],
                Account = Blank(cells[3]), LoanNum = Blank(cells[4]), DocDate = Blank(cells[5])
            };
            var shape = row.Type switch { "COMLOAN" => "CommercialLoan", "RTLLOAN" => "RetailLoan", _ => "RetailDeposit" };
            var state = WorkState.Of(row);
            state.Shape = shape;
            context.Emit(state, "Row", new SourceRef(shape, $"{Path.GetFileName(path)}#{line}"));
        }
        return Success($"{line} rows");
    }

    private static string? Blank(string value) => value.Length == 0 ? null : value;
}

/// <summary>Organize: a document's rows into one set, once every file is extracted (a barrier).</summary>
[NodeType("Combine by SourceId", Category = "Organize", Gather = NodeGather.Run, ChangesShape = true)]
[Outputs("Set")]
public sealed class CombineBySourceId : SetNode<NoSettings>
{
    public override Task RunAsync(SetContext context)
    {
        foreach (var document in context.Items.GroupBy(i => i.State.Read<BmoRow>().SourceId))
        {
            // The primary is the earliest row, by file and line: never the order the items came in.
            var rows = document.OrderBy(i => i.Source!.Id.Split('#')[0], StringComparer.Ordinal)
                .ThenBy(i => int.Parse(i.Source!.Id.Split('#')[1], CultureInfo.InvariantCulture)).ToList();
            var set = new BmoSet { SourceId = document.Key, Primary = rows[0].State.Read<BmoRow>(), Rows = rows.Count };
            context.Emit(WorkState.Of(set), rows, "Set", new SourceRef("BmoSet", document.Key));
        }
        return Task.CompletedTask;
    }
}

/// <summary>Transform &amp; Map: a set to a document with keywords, each required one checked for its document type.</summary>
[NodeType("Map to DIP document", Category = "Transform & Map", ChangesShape = true)]
public sealed class MapToDip(BmoTally tally) : Node<NoSettings>
{
    public override Task<NodeResult> RunAsync(NodeContext context)
    {
        var set = context.State.Read<BmoSet>();
        tally.Mapped.AddOrUpdate(set.SourceId, 1, (_, c) => c + 1);
        var row = set.Primary;
        var state = context.State;
        var keywords = new JsonObject { ["Source ID"] = set.SourceId };

        var known = BmoData.Crosswalk.TryGetValue(row.DocName, out var target);
        state.SetField("DocType", known ? FieldResult.Ok("DocName") : FieldResult.NeedsReview($"No document type for {row.DocName}.", "DocName"));
        state.SetField("Account", row.Account is { } account ? FieldResult.Ok("Account") : FieldResult.NeedsReview("Account is required.", "Account"));
        if (row.Account is not null) keywords["Account #"] = row.Account;
        if (known && target.Required.Contains("LoanNum"))
            state.SetField("LoanNum", row.LoanNum is null ? FieldResult.NeedsReview("Loan Num is required for this document type.", "LoanNum") : FieldResult.Ok("LoanNum"));
        else
            state.SetField("LoanNum", FieldResult.Ignored("Not on this document type.", "LoanNum"));
        if (row.LoanNum is not null) keywords["Loan Num"] = row.LoanNum;
        if (DateTime.TryParseExact(row.DocDate, "dd-MMM-yy", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date))
            state.SetField("DocDate", FieldResult.Ok("DocDate"));
        else
            state.SetField("DocDate", FieldResult.NeedsReview($"{row.DocDate} isn't a date.", "DocDate"));

        var document = new JsonObject
        {
            ["docType"] = known ? target.DocType : null,
            ["docDate"] = date == default ? null : date.ToString("MM/dd/yyyy", CultureInfo.InvariantCulture),
            ["keywords"] = keywords
        };
        state.Values.Clear();
        foreach (var (key, value) in document)
            state.Values[key] = value?.DeepClone();
        state.Shape = "DipDocument";
        context.HandOff(new SourceRef("DipDocument", set.SourceId));
        return Task.FromResult(state.NeedsReview ? Review("A required keyword needs review.") : Success());
    }
}

public sealed class DipSettings
{
    public string Folder { get; set; } = "";
}

/// <summary>Import: each batch of documents as one tagged DIP file.</summary>
[NodeType("Write DIP file", Category = "Import to Target")]
public sealed class WriteDip(BmoTally tally) : SetNode<DipSettings>
{
    public override async Task RunAsync(SetContext context)
    {
        var path = Path.Combine(Settings.Folder, $"{context.RunId:N}-{Guid.NewGuid():N}.dip");
        var text = new StringBuilder(">>>>Self Configuring Tagged DIP<<<<\n");
        foreach (var (item, index) in context.Items.Select((i, n) => (i, n)))
        {
            var source = item.Source!.Id;
            tally.Written.AddOrUpdate(source, 1, (_, c) => c + 1);
            text.Append("BEGIN:\n");
            text.Append($">>DocTypeName: {item.State.Get<string>("docType")}\n");
            text.Append($">>DocDate: {item.State.Get<string>("docDate")}\n");
            foreach (var (keyword, value) in item.State.Values["keywords"]!.AsObject())
                text.Append($"{keyword}: {value}\n");
            item.RecordImport(new SourceRef("DipFile", $"{Path.GetFileName(path)}#{index}"));
        }
        text.Append("END:\n");
        await File.WriteAllTextAsync(path, text.ToString().Replace("\n", Environment.NewLine), context.Cancellation);
    }
}

/// <summary>Workers' warnings and errors, into the test's output: a scale run's retries and deadlocks.</summary>
public sealed class TraceLogs(Action<string> write) : Microsoft.Extensions.Logging.ILoggerProvider
{
    public Microsoft.Extensions.Logging.ILogger CreateLogger(string categoryName) => new Logger(write);
    public void Dispose() { }

    private sealed class Logger(Action<string> write) : Microsoft.Extensions.Logging.ILogger
    {
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(Microsoft.Extensions.Logging.LogLevel level) => level >= Microsoft.Extensions.Logging.LogLevel.Warning;
        public void Log<TState>(Microsoft.Extensions.Logging.LogLevel level, Microsoft.Extensions.Logging.EventId id, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            if (IsEnabled(level))
                write($"{level}: {formatter(state, exception)} {exception?.GetType().Name}: {exception?.Message?.Split('\n')[0]} {exception?.InnerException?.Message?.Split('\n')[0]}");
        }
    }
}
