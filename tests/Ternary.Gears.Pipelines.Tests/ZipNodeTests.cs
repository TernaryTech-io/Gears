using System.IO.Compression;
using System.Text;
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
/// File-Storage-Plan S8 step 3: Gather, Zip and Unzip. Gather waits for a run's items and sends
/// one on with their values; Zip makes an archive of a folder or of what was gathered; Unzip
/// puts an archive's files in a folder, and refuses one that would leave it or is too big.
/// </summary>
public sealed class ZipNodeTests : IDisposable
{
    private static readonly NodeTypeRegistry Types = NodeTypeRegistry.FromAssemblies(typeof(GatherNode).Assembly);

    private readonly string _root = Path.Combine(Path.GetTempPath(), $"gears-zip-{Guid.NewGuid():N}");
    private readonly string _database = Path.Combine(Path.GetTempPath(), $"gears-zip-{Guid.NewGuid():N}.db");
    private readonly ServiceProvider _services;
    private readonly DefinedStorages _storages;

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public ZipNodeTests()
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

    private async Task<FileRecord> UploadAsync(string name, byte[] content, string? storage = null, Key? folder = null)
        => await (await CatalogAsync()).UploadAsync(new FileUpload { FileName = name, Content = new MemoryStream(content), Storage = storage, FolderId = folder, By = "user-1" }, Token);

    /// <summary>A pipeline of nodes in a line, each from the one before by the output given.</summary>
    private static PipelineDefinition Line(params (string Id, string Type, JsonObject Settings, string Output)[] nodes)
    {
        var pipeline = new PipelineDefinition { Name = "zips" };
        for (var i = 0; i < nodes.Length; i++)
        {
            pipeline.Nodes.Add(new NodeDefinition { Id = nodes[i].Id, Type = nodes[i].Type, Settings = nodes[i].Settings });
            if (i > 0)
                pipeline.Connections.Add(new NodeConnection { From = nodes[i - 1].Id, Output = nodes[i - 1].Output, To = nodes[i].Id });
        }
        return pipeline;
    }

    private async Task<IReadOnlyList<WorkItem>> RunAsync(PipelineDefinition pipeline, JsonObject? values = null)
    {
        var services = new ServiceCollection().AddSingleton<IGearsStorages>(_storages).AddSingleton(new NodeRunOptions());
        var runtime = new PipelineRuntime(new InMemoryWorkStore(), Types, [pipeline], services.BuildServiceProvider());
        var run = await runtime.StartAsync(pipeline.Name, [new WorkSeed(WorkState.Of(values ?? []))]);
        var worker = runtime.Worker(new WorkerSettings { BatchSize = 50 });
        while (await worker.RunOnceAsync() > 0) { }
        return await runtime.Store.GetRunItemsAsync(run.Id);
    }

    private static Dictionary<string, string> Entries(string path)
    {
        using var zip = ZipFile.OpenRead(path);
        return zip.Entries.ToDictionary(e => e.FullName, e => new StreamReader(e.Open()).ReadToEnd());
    }

    private static byte[] Archive(params (string Name, string Text)[] entries)
    {
        using var content = new MemoryStream();
        using (var zip = new ZipArchive(content, ZipArchiveMode.Create, leaveOpen: true))
            foreach (var (name, text) in entries)
                using (var writer = new StreamWriter(zip.CreateEntry(name).Open(), new UTF8Encoding(false)))
                    writer.Write(text);
        return content.ToArray();
    }

    [Fact]
    public async Task Gather_waits_for_the_runs_files_and_zip_archives_what_it_gathered()
    {
        await UploadAsync("a.txt", "alpha"u8.ToArray());
        await UploadAsync("b.txt", "beta"u8.ToArray());
        var reports = await (await CatalogAsync()).CreateFolderAsync(null, null, "Reports", null, Token);
        await UploadAsync("a.txt", "another alpha"u8.ToArray(), folder: reports.Id);

        var items = await RunAsync(Line(
            ("list", "ListFiles", new JsonObject { ["storage"] = StorageDefinitions.AppFiles }, ListFilesNode.FilesOutput),
            ("gather", "Gather", [], "Success"),
            ("zip", "Zip", new JsonObject { ["from"] = "Items", ["targetStorage"] = "Share", ["targetFolder"] = "/Bundles", ["name"] = "bundle" }, "Success")));

        // Three items reached Gather; one went on to Zip.
        Assert.Equal(3, items.Count(i => i.NodeId == "gather" && i.Message == "Gathered with 2 others."));
        var zip = Assert.Single(items, i => i.NodeId == "zip");
        Assert.Equal((WorkStatus.Done, "3 files zipped into Share/Bundles/bundle.zip"), (zip.Status, zip.Message![..zip.Message.IndexOf(" (", StringComparison.Ordinal)]));
        // The same name twice is made unique in the archive.
        var entries = Entries(Path.Combine(_root, "Bundles", "bundle.zip"));
        Assert.Equal(["a (2).txt", "a.txt", "b.txt"], entries.Keys.Order(StringComparer.Ordinal));
        Assert.Equal(["alpha", "another alpha"], new[] { entries["a.txt"], entries["a (2).txt"] }.Order());
    }

    [Fact]
    public async Task Zip_archives_a_folder_with_its_subfolders_and_unzip_puts_it_back()
    {
        var catalog = await CatalogAsync();
        var site = await catalog.CreateFolderAsync("Share", null, "Site", null, Token);
        var img = await catalog.CreateFolderAsync("Share", site.Id, "img", null, Token);
        await UploadAsync("index.html", "<html/>"u8.ToArray(), "Share", site.Id);
        await UploadAsync("logo.svg", "<svg/>"u8.ToArray(), "Share", img.Id);

        var zipped = await RunAsync(Line(("zip", "Zip", new JsonObject { ["storage"] = "Share", ["folder"] = "/Site", ["name"] = "bundle.zip" }, "Success")));
        Assert.Equal(WorkStatus.Done, Assert.Single(zipped).Status);
        Assert.Equal(new Dictionary<string, string> { ["index.html"] = "<html/>", ["img/logo.svg"] = "<svg/>" }, Entries(Path.Combine(_root, "bundle.zip")));

        // Unzipped into App files, beside nothing: a folder named after it, its folders made.
        var archive = (await catalog.ListAsync("Share", null, token: Token)).Items.Single(i => i.File?.FileName == "bundle.zip").File!;
        var unzipped = await RunAsync(Line(("unzip", "Unzip", new JsonObject { ["storage"] = StorageDefinitions.AppFiles }, UnzipNode.FilesOutput)),
            new JsonObject { ["file"] = new JsonObject { ["id"] = archive.Id.ToString() } });
        Assert.Equal("2 files unzipped from bundle.zip into App files/bundle.", unzipped.Single(i => i.NodeId == "unzip").Message);
        var top = (await catalog.ListAsync(null, null, token: Token)).Items.Single(i => i.Folder?.Name == "bundle").Folder!;
        var inside = (await catalog.ListAsync(null, top.Id, token: Token)).Items;
        Assert.Equal(["img", "index.html"], inside.Select(i => i.Name).Order(StringComparer.Ordinal));
        // Unzipped beside it on the share.
        Assert.Equal(WorkStatus.Done, (await RunAsync(Line(("unzip", "Unzip", [], UnzipNode.FilesOutput)),
            new JsonObject { ["file"] = new JsonObject { ["id"] = archive.Id.ToString() } })).Single(i => i.NodeId == "unzip").Status);
        Assert.Equal("<svg/>", await File.ReadAllTextAsync(Path.Combine(_root, "bundle", "img", "logo.svg"), Token));
    }

    [Fact]
    public async Task Unzip_refuses_an_archive_that_would_leave_its_folder_or_is_too_big()
    {
        async Task<WorkItem> UnzipAsync(byte[] content, JsonObject? settings = null)
        {
            var file = await UploadAsync($"z-{Guid.NewGuid():N}.zip", content);
            return (await RunAsync(Line(("unzip", "Unzip", settings ?? [], UnzipNode.FilesOutput)),
                new JsonObject { ["file"] = new JsonObject { ["id"] = file.Id.ToString() } })).Single(i => i.NodeId == "unzip");
        }

        var escape = await UnzipAsync(Archive(("ok.txt", "fine"), ("../evil.txt", "out")));
        Assert.Equal(WorkStatus.Failed, escape.Status);
        Assert.Contains("would leave its folder (../evil.txt), so nothing was unzipped", escape.Message);
        Assert.False(File.Exists(Path.Combine(_root, "..", "evil.txt")));
        Assert.Contains("more than Most files (2)", (await UnzipAsync(Archive(("1", "a"), ("2", "b"), ("3", "c")), new JsonObject { ["maxEntries"] = 2 })).Message);
        var big = new string('x', 2 * 1024 * 1024);
        Assert.Contains("more than Largest (1 MB) unzipped", (await UnzipAsync(Archive(("big.txt", big)), new JsonObject { ["maxMb"] = 1 })).Message);
        Assert.Contains("isn't a ZIP archive", (await UnzipAsync("not a zip"u8.ToArray())).Message);
    }

    [Fact]
    public async Task Gather_fails_a_run_with_more_than_most_items_and_zip_needs_something_to_zip()
    {
        await UploadAsync("one.txt", [1]);
        await UploadAsync("two.txt", [2]);
        var items = await RunAsync(Line(
            ("list", "ListFiles", [], ListFilesNode.FilesOutput),
            ("gather", "Gather", new JsonObject { ["limit"] = 1 }, "Success")));
        Assert.All(items.Where(i => i.NodeId == "gather"), i => Assert.Equal("2 items reached it, more than Most items (1).", i.Message));
        var zip = await RunAsync(Line(("zip", "Zip", new JsonObject { ["from"] = "Items", ["name"] = "x" }, "Success")));
        Assert.Equal("The item has no list in items: put a Gather before Zip, or zip a folder.", Assert.Single(zip).Message);
    }
}
