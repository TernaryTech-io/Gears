using System.Text;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Gears.Data;
using Gears.Data.Sqlite;
using Gears.Connectors;
using Gears.Connectors.Testing;
using Gears.Pipelines.Data;
using Gears.Pipelines.Standard;
using Gears.Search;

namespace Gears.Pipelines.Tests;

// The search engine's connector, as a test's: a credential shape and a Search capability making the test's in-memory engine.

[CredentialShape("test-search", "Test search engine")]
public sealed class TestSearchCredentials
{
    public string Url { get; set; } = string.Empty;
}

public sealed class TestSearchCapability : SearchCapability<NoSearchSettings, TestSearchCredentials>
{
    public override string Kind => "TestSearch";
    public override string Name => "Test search";

    protected override ISearchEngine Create(NoSearchSettings settings, TestSearchCredentials credentials, IServiceProvider services)
        => services.GetRequiredService<InMemorySearchEngine>();
}

/// <summary>A second kind of engine, with the same credential shape: what an environment moves to (SR6).</summary>
public sealed class OtherSearchCapability : SearchCapability<NoSearchSettings, TestSearchCredentials>
{
    public override string Kind => "OtherSearch";
    public override string Name => "Other search";

    protected override ISearchEngine Create(NoSearchSettings settings, TestSearchCredentials credentials, IServiceProvider services)
        => services.GetRequiredKeyedService<InMemorySearchEngine>("other");
}

// The search queue's tables, as a Worker's GearsVault.cs declares them.

public interface ITestVault : IRecord;

[DbTable(SearchChangeRecord.TableName)]
public class TestSearchChange : SearchChangeRecord, ITestVault;

[DbTable(SearchStateRecord.TableName)]
public class TestSearchState : SearchStateRecord, ITestVault;

public class TestVaultSqliteDb(DatabaseSettings settings, DbContextOptions options, ILogger logger)
    : SqliteDataSource<TestVaultSqliteDb, ITestVault>(settings, options, logger);

public class TestVaultSqliteProvider(ILogger<TestVaultSqliteProvider> logger, SqliteDataSourceFactory factory)
    : SqliteProvider<TestVaultSqliteDb, ITestVault>(logger, factory);

/// <summary>
/// Search-Plan SR3: the search pipeline, against an in-memory engine. Take search changes takes the
/// queue's record changes and the catalog's new file events (or everything, for a rebuild); Read
/// records for search and Read files for search read each fresh; Index for search writes them; and
/// Finish rebuild switches the aliases once a rebuild is written. The records are a SQLite Project
/// Database's, the files its catalog's.
/// </summary>
public sealed class SearchNodeTests : IAsyncLifetime
{
    private static readonly NodeTypeRegistry Types = NodeTypeRegistry.FromAssemblies(typeof(TakeSearchChangesNode).Assembly);

    private readonly string _file = Path.Combine(Path.GetTempPath(), $"gears_search_{Guid.NewGuid():N}.db");
    private readonly InMemorySearchEngine _engine = new();
    private readonly InMemorySearchEngine _other = new();
    private readonly InMemorySearchQueue _queue = new();
    // From now: the catalog's events are stamped by the real clock, which Take search changes compares with this one.
    private readonly TestClock _clock = new(DateTime.UtcNow);
    private ServiceProvider _services = null!;
    private GearsModels _models = null!;
    private FileStoreFiles _files = null!;
    private FileCatalog _catalog = null!;

    private const string Records = "gears-shop-development-records", Files = "gears-shop-development-files";

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private sealed class Credentials : IConnectorCredentials
    {
        public T Get<T>(string name) where T : class => (T)Get(name, typeof(T));
        public object Get(string name, Type type) => name == "search" ? new TestSearchCredentials { Url = "http://search" } : throw new GearsException(GearsError.NotFound, $"No credential {name}.");
    }

    public ValueTask InitializeAsync()
    {
        var settings = new DatabaseSettings { Provider = DataSourceProvider.Sqlite, ConnectionString = $"Data Source={_file}" };
        var services = new ServiceCollection().AddLogging();
        services.UseSqliteDataSource(typeof(ITestShop), settings);
        services.UseSqliteDataSource(typeof(ITestWorkRecord), settings);
        services.UseSqliteDataSource(typeof(ITestVault), settings);
        _services = services.BuildServiceProvider();
        foreach (var category in new[] { typeof(ITestShop), typeof(ITestVault) })
        {
            var config = ITernaryData.GetDynamicConfiguraton(category, DataSourceProvider.Sqlite);
            var built = ((IDataSourceBuilder)_services.GetRequiredService(config.BuilderType!)).UpdateTables();
            Assert.True(built.IsSuccess, built.Message);
        }
        var files = ITernaryData.GetDynamicConfiguraton(typeof(ITestWorkRecord), DataSourceProvider.Sqlite);
        Assert.True(((IDataSourceBuilder)_services.GetRequiredService(files.FileStorageBuilder!)).UpdateTables().IsSuccess);
        _files = new FileStoreFiles(_services, typeof(ITestWorkRecord), DataSourceProvider.Sqlite);
        _catalog = new FileCatalog(_files.OpenStore);
        _models = new GearsModels(_services, [typeof(ITestShop)], []);
        return ValueTask.CompletedTask;
    }

    public async ValueTask DisposeAsync()
    {
        await _services.DisposeAsync();
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        foreach (var suffix in new[] { "", "-wal", "-shm", "-journal" })
            try { File.Delete(_file + suffix); } catch (IOException) { }
    }

    /// <summary>The search pipeline, taking changes or everything.</summary>
    private static PipelineDefinition Pipeline(SearchTakeMode mode, JsonObject? fileSettings = null, string engine = "TestSearch") => new()
    {
        Name = mode == SearchTakeMode.Rebuild ? "search-rebuild" : "search",
        Nodes =
        [
            new NodeDefinition { Id = "take", Type = "TakeSearchChanges", Settings = new JsonObject { ["mode"] = mode.ToString() } },
            new NodeDefinition { Id = "records", Type = "ReadRecordsForSearch" },
            new NodeDefinition { Id = "files", Type = "ReadFilesForSearch", Settings = fileSettings ?? [] },
            new NodeDefinition { Id = "index", Type = "IndexForSearch", Settings = new JsonObject { ["engine"] = engine, ["credential"] = "search" } },
            new NodeDefinition { Id = "finish", Type = "FinishSearchRebuild" }
        ],
        Connections =
        [
            new NodeConnection { From = "take", Output = SearchItems.RecordsOutput, To = "records" },
            new NodeConnection { From = "take", Output = SearchItems.FilesOutput, To = "files" },
            new NodeConnection { From = "records", To = "index" },
            new NodeConnection { From = "files", To = "index" },
            new NodeConnection { From = "index", To = "finish" }
        ]
    };

    private (PipelineRuntime Runtime, WorkerHandle Worker) Runtime(SearchTakeMode mode, GearsDefinitions? definitions = null, JsonObject? fileSettings = null,
        string engine = "TestSearch")
    {
        var pipeline = Pipeline(mode, fileSettings, engine);
        Assert.DoesNotContain(PipelineChecks.Check(pipeline, Types), i => i.Severity == IssueSeverity.Error);
        var services = new ServiceCollection()
            .AddSingleton(definitions ?? new GearsDefinitions())
            .AddSingleton(_models)
            .AddSingleton(_files)
            .AddSingleton<ISearchQueue>(_queue)
            .AddSingleton(_engine)
            .AddKeyedSingleton("other", _other)
            .AddSingleton<TimeProvider>(_clock)
            .AddSingleton<IConnectorCredentials>(new Credentials())
            .AddSingleton(ConnectorRegistry.FromAssemblies([typeof(SearchNodeTests).Assembly]))
            .AddSingleton<IConfiguration>(new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Gears:Project"] = "shop", ["Gears:Environment"] = "development"
            }).Build())
            .BuildServiceProvider();
        var runtime = new PipelineRuntime(new InMemoryWorkStore(), Types, [pipeline], services);
        return (runtime, new WorkerHandle(runtime.Worker(new WorkerSettings { BatchSize = 50 })));
    }

    private sealed record WorkerHandle(PipelineWorker Worker)
    {
        public async Task<int> DrainAsync(Action? between = null)
        {
            var ran = 0;
            for (int n; (n = await Worker.RunOnceAsync()) > 0; ran += n)
                between?.Invoke();
            return ran;
        }
    }

    private async Task<IReadOnlyList<WorkItem>> RunAsync(SearchTakeMode mode, GearsDefinitions? definitions = null, Action? between = null, JsonObject? fileSettings = null,
        string engine = "TestSearch")
    {
        var (runtime, worker) = Runtime(mode, definitions, fileSettings, engine);
        var run = await runtime.StartAsync(Pipeline(mode).Name, [new WorkSeed(WorkState.Of(new JsonObject()))], cancellation: Token);
        await worker.DrainAsync(between);
        return await runtime.Store.GetRunItemsAsync(run.Id);
    }

    private TestCustomer Customer(string name, string? account = null)
        => (TestCustomer)_models.Insert(_models.Get("TestCustomer"), [new TestCustomer { Name = name, AccountNumber = account }])[0];

    private async Task<FileRecord> UploadAsync(string name, params string[] tags)
        => await _catalog.UploadAsync(new FileUpload { FileName = name, Content = new MemoryStream(Encoding.UTF8.GetBytes(name)), Tags = new StorageTags(tags) }, Token);

    private void Changed(string model, string id, string change = SearchChangeKinds.Changed)
        => _queue.Add([new SearchChangeEntry(null, SearchChangeKinds.Record, model, id, change, _clock.GetUtcNow().UtcDateTime)]);

    private IReadOnlyDictionary<string, JsonObject> Indexed(string alias) => _engine.Documents(alias);

    [Fact]
    public async Task Unclassified_in_the_file_types_is_the_files_without_one()
    {
        var memo = await UploadAsync("memo.txt");
        Assert.Null(memo.FileType);

        // Unclassified (as the File types picker offers it) takes a file with no type.
        Assert.DoesNotContain(await RunAsync(SearchTakeMode.Rebuild, fileSettings: new JsonObject { ["fileTypes"] = new JsonArray("Unclassified") }),
            i => i.Status == WorkStatus.Failed);
        Assert.Equal([memo.Id.ToString()], Indexed(Files).Keys);

        // Another type alone leaves it out.
        await RunAsync(SearchTakeMode.Rebuild, fileSettings: new JsonObject { ["fileTypes"] = new JsonArray("Invoice") });
        Assert.Empty(Indexed(Files));
    }

    [Fact]
    public async Task A_rebuild_indexes_everything_then_changes_follow_the_queue_and_the_catalogs_events()
    {
        var ada = Customer("Ada Lovelace", "A-1");
        var grace = Customer("Grace Hopper", "G-7");
        var lease = await UploadAsync("lease.pdf", "contract");
        await _catalog.LinkAsync(lease.Id, "TestCustomer", ada.Id.ToString(), token: Token);

        // The rebuild: every record and file, into new indexes the aliases are switched to.
        var items = await RunAsync(SearchTakeMode.Rebuild);
        Assert.DoesNotContain(items, i => i.Status == WorkStatus.Failed);
        var records = Indexed(Records);
        Assert.Equal([$"TestCustomer:{ada.Id}", $"TestCustomer:{grace.Id}"], records.Keys.Order(StringComparer.Ordinal).Where(k => k.StartsWith("TestCustomer:")));
        var adaDocument = records[$"TestCustomer:{ada.Id}"];
        Assert.Equal(("record", "TestCustomer", "Ada Lovelace"), ((string?)adaDocument["kind"], (string?)adaDocument["model"], (string?)adaDocument["title"]));
        Assert.Equal("A-1", (string?)adaDocument["values"]!["TestCustomer"]!["AccountNumber"]);
        Assert.Contains("Ada Lovelace", (string?)adaDocument["text"]);
        var leaseDocument = Assert.Single(Indexed(Files)).Value;
        Assert.Equal(["contract"], leaseDocument["tags"]!.AsArray().Select(t => (string?)t));
        Assert.Equal("Ada Lovelace", (string?)leaseDocument["links"]![0]!["title"]);
        var mapping = _engine.Mapping(Records)!;
        Assert.Equal(SearchFieldKind.Text, mapping.Fields["values.TestCustomer.Name"]);
        Assert.Equal(SearchFieldKind.Decimal, mapping.Fields["values.TestCustomer.Balance"]);
        var built = _queue.State(SearchIndexKinds.Records)!;
        Assert.Null(built.Rebuilding);
        Assert.Equal(2, built.Documents);

        // Changes: a record changed and one deleted (the queue's), a file tagged and one uploaded (the catalog's events).
        _clock.Advance(TimeSpan.FromMinutes(1));
        ada.Name = "Ada King";
        _models.Update(_models.Get("TestCustomer"), [ada]);
        Changed("TestCustomer", ada.Id.ToString());
        Changed("TestCustomer", grace.Id.ToString(), SearchChangeKinds.Deleted);
        await Task.Delay(10, Token);
        await _catalog.SetTagsAsync(lease.Id, ["contract", "signed"], token: Token);
        var memo = await UploadAsync("memo.txt");
        _clock.Advance(TimeSpan.FromMinutes(1));
        items = await RunAsync(SearchTakeMode.Changes);
        Assert.DoesNotContain(items, i => i.Status == WorkStatus.Failed);
        Assert.Empty(_queue.All);
        records = Indexed(Records);
        Assert.Equal("Ada King", (string?)records[$"TestCustomer:{ada.Id}"]["title"]);
        // The file linked to her has her new name.
        Assert.Equal("Ada King", (string?)Indexed(Files)[lease.Id.ToString()]["links"]![0]!["title"]);
        Assert.False(records.ContainsKey($"TestCustomer:{grace.Id}"));
        var files = Indexed(Files);
        Assert.Equal(["contract", "signed"], files[lease.Id.ToString()]["tags"]!.AsArray().Select(t => (string?)t));
        Assert.True(files.ContainsKey(memo.Id.ToString()));

        // A deleted file is taken out; nothing new, nothing sent.
        await _catalog.DeleteAsync(memo.Id, token: Token);
        _clock.Advance(TimeSpan.FromMinutes(1));
        await RunAsync(SearchTakeMode.Changes);
        Assert.False(Indexed(Files).ContainsKey(memo.Id.ToString()));
        var bulks = _engine.Bulks;
        _clock.Advance(TimeSpan.FromMinutes(5));
        items = await RunAsync(SearchTakeMode.Changes);
        Assert.Equal(bulks, _engine.Bulks);
        Assert.Equal("Nothing changed.", Assert.Single(items).Message);
    }

    [Fact]
    public async Task A_write_that_named_no_records_reads_its_whole_model_again()
    {
        var ada = Customer("Ada");
        var grace = Customer("Grace");
        _queue.Add([new SearchChangeEntry(null, SearchChangeKinds.Record, "TestCustomer", null, SearchChangeKinds.Model, _clock.GetUtcNow().UtcDateTime)]);
        await RunAsync(SearchTakeMode.Changes);
        Assert.Equal([$"TestCustomer:{ada.Id}", $"TestCustomer:{grace.Id}"], Indexed(Records).Keys.Order(StringComparer.Ordinal));
    }

    [Fact]
    public async Task While_the_engine_is_down_nothing_is_lost()
    {
        var ada = Customer("Ada");
        await RunAsync(SearchTakeMode.Rebuild);
        ada.Name = "Ada King";
        _models.Update(_models.Get("TestCustomer"), [ada]);
        Changed("TestCustomer", ada.Id.ToString());

        // Down: the item fails, and its change is queued again, to wait.
        _engine.Down = true;
        var items = await RunAsync(SearchTakeMode.Changes);
        var failed = Assert.Single(items, i => i.Status == WorkStatus.Failed);
        Assert.Contains("tried again", failed.Message);
        var queued = Assert.Single(_queue.All);
        Assert.Equal((1, ada.Id.ToString()), (queued.Attempts, queued.RecordId));
        Assert.Contains("can't be reached", _queue.State(SearchIndexKinds.Records)!.LastError);
        // Not taken again before its wait is over.
        _engine.Down = false;
        await RunAsync(SearchTakeMode.Changes);
        Assert.Single(_queue.All);
        Assert.Equal("Ada", (string?)Indexed(Records)[$"TestCustomer:{ada.Id}"]["title"]);

        // Back: after the wait it's written, and the queue's empty.
        _clock.Advance(TimeSpan.FromMinutes(2));
        await RunAsync(SearchTakeMode.Changes);
        Assert.Empty(_queue.All);
        Assert.Equal("Ada King", (string?)Indexed(Records)[$"TestCustomer:{ada.Id}"]["title"]);
        Assert.Null(_queue.State(SearchIndexKinds.Records)!.LastError);
    }

    [Fact]
    public async Task Moving_to_another_engine_searches_it_only_once_a_rebuild_there_is_done()
    {
        Customer("Ada");
        Customer("Grace");
        await RunAsync(SearchTakeMode.Rebuild);
        var built = _queue.State(SearchIndexKinds.Records)!;
        Assert.Equal((SearchIndexNames.EngineOf("TestSearch", "search"), 2L), (built.Engine, built.Documents));
        Assert.NotNull(built.Index);

        // Index for search's Engine changed: the changes go to the other engine, but its index isn't the search's yet.
        _clock.Advance(TimeSpan.FromMinutes(1));
        var linus = Customer("Linus");
        Changed("TestCustomer", linus.Id.ToString());
        var items = await RunAsync(SearchTakeMode.Changes, engine: "OtherSearch");
        Assert.DoesNotContain(items, i => i.Status == WorkStatus.Failed);
        Assert.Single(_other.Documents(Records));
        var moved = _queue.State(SearchIndexKinds.Records)!;
        Assert.Equal((SearchIndexNames.EngineOf("OtherSearch", "search"), null), (moved.Engine, moved.Index));
        // A change run after it changes nothing about that.
        Changed("TestCustomer", linus.Id.ToString());
        _clock.Advance(TimeSpan.FromMinutes(1));
        await RunAsync(SearchTakeMode.Changes, engine: "OtherSearch");
        Assert.Null(_queue.State(SearchIndexKinds.Records)!.Index);
        // The first engine keeps what it had.
        Assert.Equal(2, _engine.Documents(Records).Count);

        // The rebuild there: everything, and it's the search's.
        await RunAsync(SearchTakeMode.Rebuild, engine: "OtherSearch");
        Assert.Equal(3, _other.Documents(Records).Count);
        var rebuilt = _queue.State(SearchIndexKinds.Records)!;
        Assert.Equal((SearchIndexNames.EngineOf("OtherSearch", "search"), 3L), (rebuilt.Engine, rebuilt.Documents));
        Assert.Equal((await _other.AliasTargetsAsync(Records, Token)).Single(), rebuilt.Index);
    }

    [Fact]
    public async Task A_rebuild_switches_over_with_no_window_of_empty_results()
    {
        Customer("Ada");
        Customer("Grace");
        await RunAsync(SearchTakeMode.Rebuild);
        var first = (await _engine.AliasTargetsAsync(Records, Token)).Single();

        // While the second rebuild runs, the alias keeps the first index and its documents, step by step.
        var seen = new List<int>();
        Customer("Linus");
        await RunAsync(SearchTakeMode.Rebuild, between: () => seen.Add(Indexed(Records).Count));
        Assert.All(seen.SkipLast(1), count => Assert.True(count >= 2));
        var second = (await _engine.AliasTargetsAsync(Records, Token)).Single();
        Assert.NotEqual(first, second);
        Assert.Equal(3, Indexed(Records).Count);
        // The old index is gone.
        Assert.DoesNotContain(first, await _engine.IndexesAsync(Records, Token));
    }

    [Fact]
    public async Task Search_settings_leave_a_model_out_and_title_its_records()
    {
        var ada = Customer("Ada", "A-1");
        var search = new SearchSettingsFile();
        search.Models["TestCustomer"] = new SearchModelSettings { Title = "AccountNumber", Fields = ["AccountNumber"] };
        await RunAsync(SearchTakeMode.Rebuild, new GearsDefinitions { Search = search });
        var document = Indexed(Records)[$"TestCustomer:{ada.Id}"];
        Assert.Equal(("A-1", "A-1"), ((string?)document["title"], (string?)document["text"]));

        // Left out: a change takes it out of the index.
        search.Models["TestCustomer"] = new SearchModelSettings { Searchable = false };
        Changed("TestCustomer", ada.Id.ToString());
        await RunAsync(SearchTakeMode.Changes, new GearsDefinitions { Search = search });
        Assert.False(Indexed(Records).ContainsKey($"TestCustomer:{ada.Id}"));
    }

    [Fact]
    public void Index_names_are_the_engines_lower_case_and_each_run_builds_its_own()
    {
        Assert.Equal("gears-my_shop-development-records", SearchIndexNames.Alias("Gears", "My Shop", "Development", SearchIndexKinds.Records));
        var run = Guid.Parse("0123456789abcdef0123456789abcdef");
        Assert.Equal("gears-shop-development-files-0123456789ab", SearchIndexNames.Physical(Files, run));
    }

    [Fact]
    public void The_queue_on_a_database_leases_takes_retries_and_keeps_state()
    {
        var queue = new ProviderSearchQueue<ITestVault, TestSearchChange, TestSearchState>(_services.GetRequiredService<TestVaultSqliteProvider>());
        var now = new DateTime(2026, 12, 23, 9, 0, 0, DateTimeKind.Utc);
        queue.Add([
            new SearchChangeEntry(null, SearchChangeKinds.Record, "Invoice", "a", SearchChangeKinds.Changed, now),
            new SearchChangeEntry(null, SearchChangeKinds.Record, "Invoice", "b", SearchChangeKinds.Deleted, now.AddSeconds(1)),
            new SearchChangeEntry(null, SearchChangeKinds.File, "", "f", SearchChangeKinds.Changed, now.AddSeconds(2)) { NotBefore = now.AddMinutes(5) }
        ]);
        Assert.True(queue.HasPending(now));

        // Two takers never take the same changes while they're leased; one waiting isn't taken.
        var first = queue.Take(1, TimeSpan.FromMinutes(1), "worker-1", now);
        var second = queue.Take(10, TimeSpan.FromMinutes(1), "worker-2", now);
        Assert.Equal(["a"], first.Select(c => c.RecordId));
        Assert.Equal(["b"], second.Select(c => c.RecordId));
        Assert.False(queue.HasPending(now));
        // A lease that's over is taken again; a retry waits, with its attempt and why.
        queue.Retry(second[0].Id!, "The engine refused it.", now.AddMinutes(10));
        var again = queue.Take(10, TimeSpan.FromMinutes(1), "worker-1", now.AddMinutes(6));
        Assert.Equal(["a", "f"], again.Select(c => c.RecordId));
        queue.Done([.. again.Select(c => c.Id!)]);
        var retried = Assert.Single(queue.Take(10, TimeSpan.FromMinutes(1), "worker-1", now.AddMinutes(11)));
        Assert.Equal(("b", 1, "The engine refused it."), (retried.RecordId, retried.Attempts, retried.LastError));

        queue.Save(new SearchStateEntry(SearchIndexKinds.Files) { Cursor = now, Index = "files-1" });
        queue.Save(queue.State(SearchIndexKinds.Files)! with { Rebuilding = "files-2" });
        var state = queue.State(SearchIndexKinds.Files)!;
        Assert.Equal((now, "files-1", "files-2"), (state.Cursor, state.Index, state.Rebuilding));
        Assert.Null(queue.State(SearchIndexKinds.Records));
    }
}
