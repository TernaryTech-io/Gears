using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using Ternary.Data;
using Ternary.Data.Sqlite;
using Ternary.Gears.Files;
using Ternary.Gears.Connectors;
using Ternary.Gears.Pipelines.Data;
using Ternary.Gears.Pipelines.Standard;
using UglyToad.PdfPig.Content;
using UglyToad.PdfPig.Writer;

namespace Ternary.Gears.Pipelines.Tests;

/// <summary>
/// File-Storage-Plan S4 step 2: the Storage nodes. Scan storage finds what's new, changed and
/// gone in a connected storage (with its scan filters) and sends an item per file; Read
/// properties reads a hash, EXIF, PDF and Office properties; Record files keeps them in the
/// catalog. The pipeline runs over a temp folder and a SQLite file store, its storages opened
/// as the Worker opens them (<see cref="DefinedStorages"/>: the storage file and the Vault).
/// </summary>
public sealed class StorageNodeTests : IDisposable
{
    private static readonly NodeTypeRegistry Types = NodeTypeRegistry.FromAssemblies(typeof(ScanStorageNode).Assembly);

    private readonly string _root = Path.Combine(Path.GetTempPath(), $"gears-scan-{Guid.NewGuid():N}");
    private readonly string _database = Path.Combine(Path.GetTempPath(), $"gears-scan-{Guid.NewGuid():N}.db");
    private readonly ServiceProvider _services;
    private readonly DefinedStorages _storages;
    private string _storageFile = """{ "storages": [ { "name": "Share", "kind": "Path", "scan": { "exclude": ["*.bak"] } } ] }""";

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public StorageNodeTests()
    {
        Directory.CreateDirectory(_root);
        var services = new ServiceCollection().AddLogging();
        services.UseSqliteDataSource(typeof(ITestWorkRecord), new DatabaseSettings { Provider = DataSourceProvider.Sqlite, ConnectionString = $"Data Source={_database}" });
        services.AddSingleton<IGearsSecrets>(new Secrets(new Dictionary<string, string>
        {
            [StorageDefinitions.LocationSecret("Share")] = StorageDefinitions.WriteLocation(PathStorageCapability.StorageKind, new JsonObject { ["root"] = _root })
        }));
        _services = services.BuildServiceProvider();
        var config = ITernaryData.GetDynamicConfiguraton(typeof(ITestWorkRecord), DataSourceProvider.Sqlite);
        Assert.True(((IDataSourceBuilder)_services.GetRequiredService(config.FileStorageBuilder!)).UpdateTables().IsSuccess);
        var files = new FileStoreFiles(_services, typeof(ITestWorkRecord), DataSourceProvider.Sqlite);
        _storages = new DefinedStorages(_services, files.OpenStore, ConnectorRegistry.FromAssemblies([typeof(PipelineRuntime).Assembly]), () => _storageFile);
    }

    public void Dispose()
    {
        _services.Dispose();
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        foreach (var suffix in new[] { "", "-wal", "-shm", "-journal" })
            try { File.Delete(_database + suffix); } catch (IOException) { }
        try { Directory.Delete(_root, recursive: true); } catch (IOException) { }
    }

    private sealed class Secrets(Dictionary<string, string> values) : IGearsSecrets
    {
        public string? Reveal(string name) => values.TryGetValue(name, out var value) ? value : throw new GearsException(GearsError.NotFound, $"No secret {name}.");
    }

    #region Content
    private string Put(string path, byte[] content)
    {
        var full = Path.Combine(_root, path.Replace('/', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        File.WriteAllBytes(full, content);
        return full;
    }

    /// <summary>A JPEG with only an EXIF segment: IFD0's Make and Model, and the Exif IFD's DateTimeOriginal.</summary>
    private static byte[] JpegWithExif(string make, string model, string taken)
    {
        var tiff = new List<byte>();
        void U16(int v) { tiff.Add((byte)v); tiff.Add((byte)(v >> 8)); }
        void U32(int v) { U16(v & 0xFFFF); U16(v >>> 16); }
        static byte[] Ascii(string s) => [.. Encoding.ASCII.GetBytes(s), 0];
        byte[] makeBytes = Ascii(make), modelBytes = Ascii(model), takenBytes = Ascii(taken);
        int ifd0 = 8, exif = ifd0 + 2 + 3 * 12 + 4, data = exif + 2 + 12 + 4;
        int makeAt = data, modelAt = makeAt + makeBytes.Length, takenAt = modelAt + modelBytes.Length;
        tiff.AddRange("II"u8.ToArray());
        U16(42); U32(ifd0);
        U16(3);
        U16(0x010F); U16(2); U32(makeBytes.Length); U32(makeAt);
        U16(0x0110); U16(2); U32(modelBytes.Length); U32(modelAt);
        U16(0x8769); U16(4); U32(1); U32(exif);
        U32(0);
        U16(1);
        U16(0x9003); U16(2); U32(takenBytes.Length); U32(takenAt);
        U32(0);
        tiff.AddRange(makeBytes); tiff.AddRange(modelBytes); tiff.AddRange(takenBytes);
        byte[] app1 = [.. "Exif\0\0"u8.ToArray(), .. tiff];
        return [0xFF, 0xD8, 0xFF, 0xE1, (byte)((app1.Length + 2) >> 8), (byte)(app1.Length + 2), .. app1, 0xFF, 0xD9];
    }

    private static byte[] Pdf(string title, string author, int pages)
    {
        var builder = new PdfDocumentBuilder();
        builder.DocumentInformation.Title = title;
        builder.DocumentInformation.Author = author;
        for (var i = 0; i < pages; i++)
            builder.AddPage(PageSize.A4);
        return builder.Build();
    }

    private static byte[] Docx(string title, string creator, int pages)
    {
        using var content = new MemoryStream();
        using (var zip = new ZipArchive(content, ZipArchiveMode.Create, leaveOpen: true))
        {
            void Part(string name, string xml)
            {
                using var writer = new StreamWriter(zip.CreateEntry(name).Open(), new UTF8Encoding(false));
                writer.Write(xml);
            }
            Part("[Content_Types].xml", """<?xml version="1.0" encoding="UTF-8"?><Types xmlns="http://schemas.openxmlformats.org/package/2006/content-types"/>""");
            Part("docProps/core.xml", $"""
                <?xml version="1.0" encoding="UTF-8" standalone="yes"?>
                <cp:coreProperties xmlns:cp="http://schemas.openxmlformats.org/package/2006/metadata/core-properties" xmlns:dc="http://purl.org/dc/elements/1.1/"
                  xmlns:dcterms="http://purl.org/dc/terms/" xmlns:xsi="http://www.w3.org/2001/XMLSchema-instance">
                  <dc:title>{title}</dc:title><dc:creator>{creator}</dc:creator><cp:revision>4</cp:revision>
                  <dcterms:created xsi:type="dcterms:W3CDTF">2026-03-01T09:00:00Z</dcterms:created>
                </cp:coreProperties>
                """);
            Part("docProps/app.xml", $"""<Properties xmlns="http://schemas.openxmlformats.org/officeDocument/2006/extended-properties"><Application>Microsoft Office Word</Application><Pages>{pages}</Pages></Properties>""");
        }
        return content.ToArray();
    }

    private static string Sha256(byte[] content) => Convert.ToHexString(SHA256.HashData(content)).ToLowerInvariant();
    #endregion

    #region Filters and properties
    private static StorageEntry Entry(string path, bool folder = false, bool hidden = false) => new()
    {
        Id = path, Path = path, Name = path[(path.LastIndexOf('/') + 1)..], IsFolder = folder,
        Properties = hidden ? new Dictionary<string, string> { [PathStorageProvider.HiddenProperty] = "true" } : new Dictionary<string, string>()
    };

    [Fact]
    public void Scan_filters_leave_out_hidden_and_temporary_files_by_default_and_take_folders_and_patterns()
    {
        var defaults = StorageScanFilters.Read(null).Filter();
        Assert.True(defaults(Entry("/Reports/q1.pdf")));
        Assert.False(defaults(Entry("/Reports/~$q1.docx")));
        Assert.False(defaults(Entry("/Reports/download.crdownload")));
        Assert.False(defaults(Entry("/Thumbs.db")));
        Assert.False(defaults(Entry("/.git", folder: true)));
        Assert.False(defaults(Entry("/secret.txt", hidden: true)));
        Assert.True(StorageScanFilters.Read(new JsonObject { ["skipHidden"] = false, ["skipTemporary"] = false }).TakesEverything);

        var filters = StorageScanFilters.Read(JsonNode.Parse("""{ "folders": ["/Projects/A"], "include": ["*.PDF"], "exclude": ["drafts"] }""")!.AsObject()).Filter();
        // The folders on the way to one that's scanned are taken in, so the folders in them are; their own files aren't.
        Assert.True(filters(Entry("/Projects", folder: true)));
        Assert.False(filters(Entry("/Projects/readme.pdf")));
        Assert.True(filters(Entry("/Projects/A", folder: true)));
        Assert.True(filters(Entry("/Projects/A/plan.pdf")));
        Assert.False(filters(Entry("/Projects/A/plan.docx")));
        Assert.False(filters(Entry("/Projects/A/drafts", folder: true)));
        Assert.False(filters(Entry("/Projects/B", folder: true)));
        Assert.False(filters(Entry("/Other/plan.pdf")));
        Assert.Throws<GearsException>(() => StorageScanFilters.Read(new JsonObject { ["folders"] = 3 }));
    }

    private static async Task<FilePropertiesRead> ReadAsync(byte[] content, string name, FilePropertyOptions? options = null)
    {
        using var stream = new MemoryStream(content);
        return await FileProperties.ReadAsync(stream, name, content.Length, options ?? new FilePropertyOptions(), Token);
    }

    [Fact]
    public async Task Read_properties_reads_exif_pdf_and_office_properties_and_hashes_every_file()
    {
        var jpeg = JpegWithExif("Gears Optics", "Model 7", "2026:01:15 10:30:00");
        var photo = await ReadAsync(jpeg, "camera.JPG");
        Assert.Empty(photo.Problems);
        Assert.Equal("Gears Optics", photo.Properties["exif.make"]);
        Assert.Equal("Model 7", photo.Properties["exif.model"]);
        Assert.Equal("2026-01-15T10:30:00", photo.Properties["exif.takenAt"]);
        Assert.Equal(new StorageHash(StorageHash.Sha256, Sha256(jpeg)), photo.Hash);

        var report = await ReadAsync(Pdf("Quarterly report", "Finance", 2), "q1.pdf");
        Assert.Empty(report.Problems);
        Assert.Equal("Quarterly report", report.Properties["pdf.title"]);
        Assert.Equal("Finance", report.Properties["pdf.author"]);
        Assert.Equal("2", report.Properties["pdf.pages"]);

        var contract = await ReadAsync(Docx("Contract", "Legal", 3), "contract.docx");
        Assert.Empty(contract.Problems);
        Assert.Equal("Contract", contract.Properties["office.title"]);
        Assert.Equal("Legal", contract.Properties["office.creator"]);
        Assert.Equal("4", contract.Properties["office.revision"]);
        Assert.Equal("2026-03-01T09:00:00Z", contract.Properties["office.createdAt"]);
        Assert.Equal("Microsoft Office Word", contract.Properties["office.application"]);
        Assert.Equal("3", contract.Properties["office.pages"]);

        // A file with nothing to parse gets its hash; a broken one its hash, and why the rest couldn't be read.
        var notes = "just notes"u8.ToArray();
        var text = await ReadAsync(notes, "notes.txt");
        Assert.Empty(text.Properties);
        Assert.Equal(Sha256(notes), text.Hash!.Value);
        var broken = await ReadAsync("not a pdf"u8.ToArray(), "broken.pdf");
        Assert.Empty(broken.Properties);
        Assert.NotNull(broken.Hash);
        Assert.Contains("broken.pdf's PDF properties can't be read", Assert.Single(broken.Problems));
        // Too large to parse, or not asked for: only what's asked.
        Assert.Empty((await ReadAsync(jpeg, "camera.jpg", new FilePropertyOptions { MaxBytes = 10 })).Properties);
        var unhashed = await ReadAsync(jpeg, "camera.jpg", new FilePropertyOptions { Hash = false });
        Assert.Null(unhashed.Hash);
        Assert.Equal("Model 7", unhashed.Properties["exif.model"]);
        Assert.False(FileProperties.WouldRead("notes.txt", 10, new FilePropertyOptions { Hash = false }));
    }
    #endregion

    #region The pipeline
    private static PipelineDefinition Index(string storage = "Share", JsonObject? scan = null)
    {
        var settings = scan ?? [];
        settings["storage"] = storage;
        return new PipelineDefinition
        {
            Name = "index-share",
            Nodes =
            [
                new NodeDefinition { Id = "scan", Type = "ScanStorage", Settings = settings },
                new NodeDefinition { Id = "read", Type = "ReadProperties" },
                new NodeDefinition { Id = "record", Type = "RecordFiles" }
            ],
            Connections =
            [
                new NodeConnection { From = "scan", Output = ScanStorageNode.FilesOutput, To = "read" },
                new NodeConnection { From = "read", Output = "Success", To = "record" }
            ]
        };
    }

    private PipelineRuntime Runtime(PipelineDefinition pipeline, bool dryRun = false)
    {
        var services = new ServiceCollection().AddSingleton<IGearsStorages>(_storages).AddSingleton(new NodeRunOptions { DryRun = dryRun });
        return new PipelineRuntime(new InMemoryWorkStore(), Types, [pipeline], services.BuildServiceProvider());
    }

    /// <summary>Runs the pipeline once to the end; its items.</summary>
    private static async Task<IReadOnlyList<WorkItem>> RunAsync(PipelineRuntime runtime)
    {
        var run = await runtime.StartAsync("index-share", [new WorkSeed(WorkState.Of([]))]);
        var worker = runtime.Worker(new WorkerSettings { BatchSize = 50 });
        while (await worker.RunOnceAsync() > 0) { }
        return await runtime.Store.GetRunItemsAsync(run.Id);
    }

    private async Task<FileCatalog> CatalogAsync() => (await _storages.OpenAsync(Token)).Catalog;

    private async Task<Dictionary<string, CatalogItem>> ListAsync(Key? folder = null)
    {
        var page = await (await CatalogAsync()).ListAsync("Share", folder, token: Token);
        return page.Items.ToDictionary(i => i.Name);
    }

    [Fact]
    public async Task An_index_pipeline_records_what_was_made_outside_with_its_properties_then_what_changed_and_went()
    {
        Put("Photos/camera.jpg", JpegWithExif("Gears Optics", "Model 7", "2026:01:15 10:30:00"));
        var report = Put("Reports/q1.pdf", Pdf("Quarterly report", "Finance", 2));
        Put("Legal/contract.docx", Docx("Contract", "Legal", 3));
        var notes = Put("notes.txt", "just notes"u8.ToArray());
        Put("Legal/~$contract.docx", [1, 2, 3]);
        Put("old.bak", [4, 5]);
        var runtime = Runtime(Index());

        var items = await RunAsync(runtime);

        var scan = items.Single(i => i.NodeId == "scan");
        Assert.Equal("9 seen: 4 new, 0 changed, 0 gone.", scan.Message);
        Assert.Equal(4, items.Count(i => i.NodeId == "record" && i.Status == WorkStatus.Done));
        var top = await ListAsync();
        Assert.Equal(["Legal", "Photos", "Reports", "notes.txt"], top.Keys.Order(StringComparer.Ordinal));
        var photo = (await ListAsync(top["Photos"].Id))["camera.jpg"].File!;
        Assert.Equal("Model 7", photo.Metadata["source.exif.model"]);
        Assert.Equal("pipeline:index-share", photo.UploadedBy);
        var contract = Assert.Single(await ListAsync(top["Legal"].Id)).Value.File!;
        Assert.Equal("Contract", contract.Metadata["source.office.title"]);
        Assert.Equal("Quarterly report", (await ListAsync(top["Reports"].Id))["q1.pdf"].File!.Metadata["source.pdf.title"]);
        Assert.Contains(Sha256("just notes"u8.ToArray()), top["notes.txt"].File!.Hash);
        Assert.Equal(4, (await (await CatalogAsync()).ScanStateAsync("Share", Token))!.Added);

        // People's own metadata stays; a change and a removal are found the next time.
        var catalog = await CatalogAsync();
        await catalog.SetMetadataAsync(top["notes.txt"].Id, new Dictionary<string, string?> { ["Owner"] = "Ops" }, "user-1", Token);
        File.WriteAllBytes(notes, "longer notes now"u8.ToArray());
        File.SetLastWriteTimeUtc(notes, DateTime.UtcNow.AddMinutes(5));
        File.Delete(report);

        items = await RunAsync(runtime);

        Assert.Equal("8 seen: 0 new, 1 changed, 1 gone.", items.Single(i => i.NodeId == "scan").Message);
        var changed = (await catalog.GetFileAsync(top["notes.txt"].Id, Token))!;
        Assert.Equal(16, changed.Size);
        Assert.Equal("Ops", changed.Metadata["Owner"]);
        Assert.Contains(Sha256("longer notes now"u8.ToArray()), changed.Hash);
        var gone = (await ListAsync(top["Reports"].Id))["q1.pdf"].File!;
        Assert.True(gone.Status.HasFlag(StorageStatus.Missing));
        Assert.Contains(items, i => i.NodeId == "record" && i.Message == "/Reports/q1.pdf is Missing.");
        // Read properties lets a gone file through, with nothing to read.
        Assert.Contains(items, i => i.NodeId == "read" && i.Message == "Gone: there's nothing to read.");

        // Nothing more has changed: the scan sends nothing on.
        items = await RunAsync(runtime);
        Assert.Equal("8 seen: 0 new, 0 changed, 0 gone.", Assert.Single(items).Message);
    }

    [Theory]
    [InlineData("PRJ-{Number}_*.pdf", "PRJ-1042_plan.pdf", "1042")]
    [InlineData("PRJ-{Number}_*.pdf", "prj-77_x.PDF", "77")]
    [InlineData("{Code}-??.docx", "ACME-07.docx", "ACME")]
    [InlineData("PRJ-{Number}_*.pdf", "memo.pdf", null)]
    public void Match_files_patterns_take_a_value_from_the_name(string pattern, string name, string? value)
    {
        var (rule, properties) = MatchFilesNode.Compile(pattern);
        var match = rule.Match(name);
        Assert.Equal(value is not null, match.Success);
        if (value is not null)
            Assert.Equal(value, match.Groups[properties[0]].Value);
        Assert.Throws<ArgumentException>(() => MatchFilesNode.Compile("plain-*.pdf"));
        Assert.Throws<ArgumentException>(() => MatchFilesNode.Compile("PRJ-{Number.pdf"));
    }

    [Fact]
    public void A_storages_index_pipeline_checks_clean_and_runs_hourly_or_by_hand()
    {
        var index = IndexPipelines.For("Share");
        Assert.Equal("index-share", index.Name);
        Assert.DoesNotContain(PipelineChecks.Check(index, Types), i => i.Severity == IssueSeverity.Error);
        var schedule = (ScheduleSettings)NodeTypeRegistry.ReadSettings(Types.Find("ScheduleTrigger")!, index.Nodes.Single(n => n.Id == "hourly").Settings);
        Assert.Equal((ScheduleEvery.Hours, 1), (schedule.Every, schedule.Interval));
        Assert.Equal(["scan"], index.Connections.Where(c => c.From is "hourly" or IndexPipelines.ManualNode).Select(c => c.To).Distinct());
        Assert.Equal("Share", index.Nodes.Single(n => n.Type == "ScanStorage").Settings["storage"]!.GetValue<string>());
        // Daily, or only by hand: each checks clean too.
        foreach (var other in new[] { IndexSchedule.Daily, IndexSchedule.Manual })
            Assert.DoesNotContain(PipelineChecks.Check(IndexPipelines.For("Share", new IndexPipelineOptions(other, "06:15")), Types), i => i.Severity == IssueSeverity.Error);
        var daily = (ScheduleSettings)NodeTypeRegistry.ReadSettings(Types.Find("ScheduleTrigger")!,
            IndexPipelines.For("Share", new IndexPipelineOptions(IndexSchedule.Daily, "06:15")).Nodes.Single(n => n.Id == "daily").Settings);
        Assert.Equal(ScheduleEvery.Day, daily.Every);
    }

    [Fact]
    public async Task An_execute_step_records_nothing_and_sends_on_the_first_changes()
    {
        for (var i = 0; i < ScanStorageNode.PreviewItems + 5; i++)
            Put($"Batch/file-{i:00}.txt", [(byte)i]);
        var runtime = Runtime(Index(), dryRun: true);

        var items = await RunAsync(runtime);

        Assert.Equal($"Not recorded: an Execute step records nothing. 26 seen: 25 new, 0 changed, 0 gone; the first {ScanStorageNode.PreviewItems} are sent on.",
            items.Single(i => i.NodeId == "scan").Message);
        Assert.Equal(ScanStorageNode.PreviewItems, items.Count(i => i.NodeId == "record"));
        Assert.StartsWith("Not recorded: an Execute step records nothing. A run records /Batch/file-", items.First(i => i.NodeId == "record").Message);
        Assert.Empty(await ListAsync());
        Assert.Null(await (await CatalogAsync()).ScanStateAsync("Share", Token));
    }

    [Fact]
    public async Task A_storage_that_isnt_there_or_has_no_location_fails_and_says_why_and_one_folder_can_be_scanned()
    {
        var missing = await RunAsync(Runtime(Index("Nowhere")));
        Assert.Equal("There's no storage Nowhere in this environment.", missing.Single(i => i.NodeId == "scan").Message);

        _storageFile = """{ "storages": [ { "name": "Share", "kind": "Path" }, { "name": "Archive", "kind": "Path" } ] }""";
        var unset = await RunAsync(Runtime(Index("Archive")));
        Assert.Equal("Archive has no location here yet: a Builder sets it on the Storages page.", unset.Single(i => i.NodeId == "scan").Message);

        Put("A/one.txt", [1]);
        Put("B/two.txt", [2]);
        await RunAsync(Runtime(Index()));
        Put("A/three.txt", [3]);
        Put("B/four.txt", [4]);
        var one = await RunAsync(Runtime(Index(scan: new JsonObject { ["folder"] = "A" })));
        Assert.Equal("2 seen: 1 new, 0 changed, 0 gone.", one.Single(i => i.NodeId == "scan").Message);
        var top = await ListAsync();
        Assert.Equal(2, (await ListAsync(top["A"].Id)).Count);
        Assert.Single(await ListAsync(top["B"].Id));
    }
    #endregion
}
