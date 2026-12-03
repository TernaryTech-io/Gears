using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using Ternary.Data;
using Ternary.Data.SqlLite;
using Ternary.Gears.Files;
using Ternary.Gears.Integrations;
using Ternary.Gears.Pipelines.Data;
using Ternary.Gears.Pipelines.Standard;

namespace Ternary.Gears.Pipelines.Tests;

/// <summary>
/// File-Storage-Plan S8 step 2: List files, and the Copy, Move, Rename, Delete and Verify file
/// nodes. Pipelines list App files (a SQLite file store) and a Path storage (a temp folder, opened
/// as the Worker opens it), then copy, move, rename, check and delete what they found.
/// </summary>
public sealed class MoveNodeTests : IDisposable
{
    private static readonly NodeTypeRegistry Types = NodeTypeRegistry.FromAssemblies(typeof(ListFilesNode).Assembly);

    private readonly string _root = Path.Combine(Path.GetTempPath(), $"gears-move-{Guid.NewGuid():N}");
    private readonly string _database = Path.Combine(Path.GetTempPath(), $"gears-move-{Guid.NewGuid():N}.db");
    private readonly ServiceProvider _services;
    private readonly DefinedStorages _storages;

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public MoveNodeTests()
    {
        Directory.CreateDirectory(_root);
        var services = new ServiceCollection().AddLogging();
        services.UseSqlLiteDataSource(typeof(ITestWorkRecord), new DatabaseSettings { Provider = DataSourceProvider.SqlLite, ConnectionString = $"Data Source={_database}" });
        services.AddSingleton<IGearsSecrets>(new Secrets(new Dictionary<string, string>
        {
            [StorageDefinitions.LocationSecret("Share")] = StorageDefinitions.WriteLocation(PathStorageCapability.StorageKind, new JsonObject { ["root"] = _root })
        }));
        _services = services.BuildServiceProvider();
        var config = ITernaryData.GetDynamicConfiguraton(typeof(ITestWorkRecord), DataSourceProvider.SqlLite);
        Assert.True(((IDataSourceBuilder)_services.GetRequiredService(config.FileStorageBuilder!)).UpdateTables().IsSuccess);
        var files = new FileStoreFiles(_services, typeof(ITestWorkRecord), DataSourceProvider.SqlLite);
        _storages = new DefinedStorages(_services, files.OpenStore, IntegrationRegistry.FromAssemblies([typeof(PipelineRuntime).Assembly]),
            () => """{ "storages": [ { "name": "Share", "kind": "Path" } ] }""");
    }

    public void Dispose()
    {
        _services.Dispose();
        Microsoft.Data.Sqlite.SqliteConnection.ClearPool(new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={_database}"));
        foreach (var suffix in new[] { "", "-wal", "-shm", "-journal" })
            try { File.Delete(_database + suffix); } catch (IOException) { }
        try { Directory.Delete(_root, recursive: true); } catch (IOException) { }
    }

    private sealed class Secrets(Dictionary<string, string> values) : IGearsSecrets
    {
        public string? Reveal(string name) => values.TryGetValue(name, out var value) ? value : throw new GearsException(GearsError.NotFound, $"No secret {name}.");
    }

    private async Task<FileCatalog> CatalogAsync() => (await _storages.OpenAsync(Token)).Catalog;

    private async Task<FileRecord> UploadAsync(string name, string text, string? storage = null, Key? folder = null)
        => await (await CatalogAsync()).UploadAsync(new FileUpload
        {
            FileName = name, Content = new MemoryStream(System.Text.Encoding.UTF8.GetBytes(text)), Storage = storage, FolderId = folder, By = "user-1"
        }, Token);

    /// <summary>A pipeline of List files (its settings), then the node given, from each file.</summary>
    private static PipelineDefinition Pipeline(JsonObject list, string? type = null, JsonObject? settings = null)
    {
        var pipeline = new PipelineDefinition
        {
            Name = "files",
            Nodes = [new NodeDefinition { Id = "list", Type = "ListFiles", Settings = list }]
        };
        if (type is not null)
        {
            pipeline.Nodes.Add(new NodeDefinition { Id = "then", Type = type, Settings = settings ?? [] });
            pipeline.Connections.Add(new NodeConnection { From = "list", Output = ListFilesNode.FilesOutput, To = "then" });
        }
        return pipeline;
    }

    private async Task<IReadOnlyList<WorkItem>> RunAsync(PipelineDefinition pipeline, bool dryRun = false)
    {
        var services = new ServiceCollection().AddSingleton<IGearsStorages>(_storages).AddSingleton(new NodeRunOptions { DryRun = dryRun });
        var runtime = new PipelineRuntime(new InMemoryWorkStore(), Types, [pipeline], services.BuildServiceProvider());
        var run = await runtime.StartAsync(pipeline.Name, [new WorkSeed(WorkState.Of([]))]);
        var worker = runtime.Worker(new WorkerSettings { BatchSize = 50 });
        while (await worker.RunOnceAsync() > 0) { }
        return await runtime.Store.GetRunItemsAsync(run.Id);
    }

    private static string Listed(IReadOnlyList<WorkItem> items) => items.Single(i => i.NodeId == "list").Message!;

    [Fact]
    public async Task List_files_finds_files_by_folder_name_type_status_tags_and_age()
    {
        var catalog = await CatalogAsync();
        var invoices = await catalog.CreateFolderAsync(null, null, "Invoices", null, Token);
        var march = await catalog.CreateFolderAsync(null, invoices.Id, "2026", null, Token);
        var invoice = await UploadAsync("march.pdf", "invoice", folder: march.Id);
        await catalog.SetFileTypeAsync(invoice.Id, "Invoice", null, Token);
        await catalog.SetTagsAsync(invoice.Id, ["paid", "q1"], null, Token);
        var memo = await UploadAsync("memo.txt", "memo");
        await catalog.LinkAsync(memo.Id, "Project", "1", null, null, Token);
        await UploadAsync("notes.txt", "notes", folder: invoices.Id);
        await UploadAsync("shared.pdf", "shared", "Share");

        Assert.Equal("4 files found.", Listed(await RunAsync(Pipeline([]))));
        Assert.Equal("3 files found.", Listed(await RunAsync(Pipeline(new JsonObject { ["storage"] = StorageDefinitions.AppFiles }))));
        Assert.Equal("2 files found.", Listed(await RunAsync(Pipeline(new JsonObject { ["storage"] = StorageDefinitions.AppFiles, ["folder"] = "/Invoices" }))));
        Assert.Equal("1 file found.", Listed(await RunAsync(Pipeline(new JsonObject { ["storage"] = StorageDefinitions.AppFiles, ["folder"] = "Invoices", ["subfolders"] = false }))));
        Assert.Equal("2 files found.", Listed(await RunAsync(Pipeline(new JsonObject { ["name"] = "*.PDF" }))));
        Assert.Equal("1 file found.", Listed(await RunAsync(Pipeline(new JsonObject { ["fileType"] = "Invoice" }))));
        Assert.Equal("3 files found.", Listed(await RunAsync(Pipeline(new JsonObject { ["fileType"] = "Unclassified" }))));
        Assert.Equal("1 file found.", Listed(await RunAsync(Pipeline(new JsonObject { ["status"] = "Attached" }))));
        Assert.Equal("3 files found.", Listed(await RunAsync(Pipeline(new JsonObject { ["status"] = "Unlinked" }))));
        Assert.Equal("1 file found.", Listed(await RunAsync(Pipeline(new JsonObject { ["tags"] = new JsonArray("Q1", "paid") }))));
        Assert.Equal("0 files found.", Listed(await RunAsync(Pipeline(new JsonObject { ["unchangedDays"] = 30 }))));
        // Times come back from SQLite without their kind: they're UTC, not local (else "untouched for 0 days" found none).
        Assert.Equal("4 files found.", Listed(await RunAsync(Pipeline(new JsonObject { ["unchangedDays"] = 0 }))));
        Assert.Equal("4 files found.", Listed(await RunAsync(Pipeline(new JsonObject { ["changedDays"] = 1 }))));
        Assert.Equal("2 files sent on; there are more (Most files is 2).", Listed(await RunAsync(Pipeline(new JsonObject { ["limit"] = 2 }))));
        // A folder that isn't there fails, and says so.
        var missing = Listed(await RunAsync(Pipeline(new JsonObject { ["storage"] = "Share", ["folder"] = "/Nowhere" })));
        Assert.Equal("There's no folder Nowhere in Share.", missing);
        // Each file's item goes on to the next node.
        var items = await RunAsync(Pipeline(new JsonObject { ["storage"] = StorageDefinitions.AppFiles }, "VerifyFile"));
        Assert.Equal(3, items.Count(i => i.NodeId == "then" && i.Status == WorkStatus.Done));
    }

    [Fact]
    public async Task Move_copy_rename_verify_and_delete_work_on_what_list_files_found()
    {
        var catalog = await CatalogAsync();
        var contract = await UploadAsync("contract.pdf", "signed contract");
        await catalog.SetFileTypeAsync(contract.Id, "Contract", null, Token);
        await catalog.LinkAsync(contract.Id, "Client", "9", null, null, Token);
        var memo = await UploadAsync("memo.txt", "a memo");

        // App files to the share, into a folder by each file's type (made as it's needed).
        var moved = await RunAsync(Pipeline(new JsonObject { ["storage"] = StorageDefinitions.AppFiles }, "MoveFile",
            new JsonObject { ["storage"] = "Share", ["folder"] = "/Archive/{{ file.fileType ?? 'Other' }}" }));
        Assert.Equal(2, moved.Count(i => i.NodeId == "then" && i.Status == WorkStatus.Done));
        Assert.Equal("signed contract", await File.ReadAllTextAsync(Path.Combine(_root, "Archive", "Contract", "contract.pdf"), Token));
        Assert.Equal("a memo", await File.ReadAllTextAsync(Path.Combine(_root, "Archive", "Other", "memo.txt"), Token));
        var after = (await catalog.GetFileAsync(contract.Id, Token))!;
        Assert.Equal(("Share", "Contract"), (after.Storage, after.FileType));
        Assert.Single(await catalog.LinksOfFileAsync(contract.Id, Token));

        // Back to App files as copies; the originals stay on the share.
        var copied = await RunAsync(Pipeline(new JsonObject { ["storage"] = "Share", ["folder"] = "/Archive" }, "CopyFile",
            new JsonObject { ["storage"] = StorageDefinitions.AppFiles, ["folder"] = "Backup", ["name"] = "copy-of-{{ file.name }}" }));
        Assert.Contains(copied, i => i.NodeId == "then" && i.Message == "contract.pdf copied to App files/Backup as copy-of-contract.pdf.");
        var backup = await RunAsync(Pipeline(new JsonObject { ["storage"] = StorageDefinitions.AppFiles, ["folder"] = "/Backup" }, "VerifyFile"));
        Assert.Equal(2, backup.Count(i => i.NodeId == "then" && i.Status == WorkStatus.Done));
        Assert.Contains(backup, i => i.Message == "copy-of-contract.pdf is as it was (15 bytes).");
        var copy = (await catalog.ListAsync(null, null, token: Token)).Items.Single(i => i.Folder?.Name == "Backup").Folder!;
        var contractCopy = (await catalog.ListAsync(null, copy.Id, token: Token)).Items.Single(i => i.File?.FileName == "copy-of-contract.pdf").File!;
        Assert.Equal("Contract", contractCopy.FileType);
        Assert.Empty(await catalog.LinksOfFileAsync(contractCopy.Id, Token));
        Assert.True(File.Exists(Path.Combine(_root, "Archive", "Other", "memo.txt")));

        // Renamed on the share, by a value of the item; then deleted, and purged.
        await RunAsync(Pipeline(new JsonObject { ["storage"] = "Share", ["name"] = "memo.txt" }, "RenameFile", new JsonObject { ["name"] = "{{ file.uploadedBy }}-memo.txt" }));
        Assert.True(File.Exists(Path.Combine(_root, "Archive", "Other", "user-1-memo.txt")));
        Assert.Equal("user-1-memo.txt", (await catalog.GetFileAsync(memo.Id, Token))!.FileName);
        await RunAsync(Pipeline(new JsonObject { ["storage"] = StorageDefinitions.AppFiles, ["folder"] = "/Backup" }, "DeleteFile"));
        Assert.Equal("0 files found.", Listed(await RunAsync(Pipeline(new JsonObject { ["storage"] = StorageDefinitions.AppFiles, ["folder"] = "/Backup" }))));
        await RunAsync(Pipeline(new JsonObject { ["storage"] = "Share", ["name"] = "user-1-memo.txt" }, "DeleteFile", new JsonObject { ["purge"] = true }));
        Assert.False(File.Exists(Path.Combine(_root, "Archive", "Other", "user-1-memo.txt")));
        Assert.Null(await catalog.GetFileAsync(memo.Id, Token));
    }

    [Fact]
    public async Task Copy_file_fails_replaces_or_keeps_both_when_the_name_is_taken()
    {
        await UploadAsync("plan.txt", "version 1", "Share");
        var source = await UploadAsync("plan.txt", "version 2");
        var list = new JsonObject { ["storage"] = StorageDefinitions.AppFiles };
        async Task<WorkItem> CopyAsync(string? existing)
            => (await RunAsync(Pipeline(list, "CopyFile", existing is null ? new JsonObject { ["storage"] = "Share" } : new JsonObject { ["storage"] = "Share", ["existing"] = existing })))
                .Single(i => i.NodeId == "then");

        Assert.Equal(WorkStatus.Failed, (await CopyAsync(null)).Status);
        Assert.Equal("version 1", await File.ReadAllTextAsync(Path.Combine(_root, "plan.txt"), Token));
        Assert.Equal("plan.txt copied to Share as plan (2).txt.", (await CopyAsync("KeepBoth")).Message);
        Assert.Equal("version 2", await File.ReadAllTextAsync(Path.Combine(_root, "plan (2).txt"), Token));
        Assert.Equal(WorkStatus.Done, (await CopyAsync("Replace")).Status);
        Assert.Equal("version 2", await File.ReadAllTextAsync(Path.Combine(_root, "plan.txt"), Token));
        var names = (await (await CatalogAsync()).ListAsync("Share", null, token: Token)).Items.Select(i => i.Name).Order().ToList();
        Assert.Equal(["plan (2).txt", "plan.txt"], names);
        Assert.NotNull(await (await CatalogAsync()).GetFileAsync(source.Id, Token));
    }

    [Fact]
    public async Task Content_changed_outside_fails_verify_and_isnt_moved_and_an_execute_step_changes_nothing()
    {
        var report = await UploadAsync("report.txt", "the report", "Share");
        await File.WriteAllTextAsync(Path.Combine(_root, "report.txt"), "tampered!!", Token);

        var verify = await RunAsync(Pipeline(new JsonObject { ["storage"] = "Share" }, "VerifyFile"));
        var failed = verify.Single(i => i.NodeId == "then");
        Assert.Equal(WorkStatus.Failed, failed.Status);
        Assert.StartsWith("report.txt isn't as it was: its SHA-256 is ", failed.Message);
        var move = await RunAsync(Pipeline(new JsonObject { ["storage"] = "Share" }, "MoveFile", new JsonObject { ["storage"] = StorageDefinitions.AppFiles }));
        Assert.Contains("changed on its way to the Database", move.Single(i => i.NodeId == "then").Message);
        Assert.Equal("Share", (await (await CatalogAsync()).GetFileAsync(report.Id, Token))!.Storage);

        await File.WriteAllTextAsync(Path.Combine(_root, "report.txt"), "the report", Token);
        var dry = await RunAsync(Pipeline(new JsonObject { ["storage"] = "Share" }, "MoveFile", new JsonObject { ["storage"] = StorageDefinitions.AppFiles, ["folder"] = "/In" }), dryRun: true);
        Assert.Equal("Not done: an Execute step changes nothing. A run moves report.txt to App files/In.", dry.Single(i => i.NodeId == "then").Message);
        Assert.Equal("Share", (await (await CatalogAsync()).GetFileAsync(report.Id, Token))!.Storage);
        Assert.Equal("0 files found.", Listed(await RunAsync(Pipeline(new JsonObject { ["storage"] = StorageDefinitions.AppFiles }))));
    }
}
