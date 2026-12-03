using System.Text.Json.Nodes;
using Ternary.Gears.Files;
using Ternary.Gears.Integrations;
using Ternary.Gears.Integrations.Testing;
using Ternary.Gears.Pipelines;

namespace Ternary.Gears.Core.Tests;

/// <summary>
/// The project's storages (File-Storage-Plan S3 step 1): <c>.gears/storage.json</c>, each
/// environment's location as a Vault value of its kind's settings, and a storage's Test and
/// Create through the registry and the Worker's commands, on Gears' own Path kind.
/// </summary>
public sealed class StorageDefinitionsTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "gears-storages-" + Guid.NewGuid().ToString("N"));

    private static StorageKindInfo PathKind => IntegrationCatalog.BuiltInStorages.Single(k => k.Kind == "Path");

    // A kind that signs in, as an integration's would.
    private static StorageKindInfo SignedKind => new("Bucket", "A bucket", null, "bucketKey",
        [new NodeSettingField("bucket", "text", "Bucket", null, true), new NodeSettingField("tier", "choice", "Tier", null, false, Options: ["hot", "cold"])], "buckets");

    public void Dispose()
    {
        if (Directory.Exists(_root))
            Directory.Delete(_root, recursive: true);
    }

    [Fact]
    public void A_storage_is_checked_for_its_name_kind_credential_and_settings()
    {
        static List<string> Problems(StorageDefinition s, StorageKindInfo? kind) => [.. StorageDefinitions.Problems(s, kind)];

        Assert.Empty(Problems(new StorageDefinition { Name = "Archive", Kind = "Path", Managed = true, MaxUploadMb = 500 }, PathKind));
        Assert.Empty(Problems(new StorageDefinition { Name = "Cold_Store-2", Kind = "Bucket", Credential = "Archive.S3", ReadOnly = true }, SignedKind));

        Assert.Contains("A storage's name", Assert.Single(Problems(new StorageDefinition { Name = "2nd store", Kind = "Path" }, PathKind)));
        Assert.Contains("A storage's name", Assert.Single(Problems(new StorageDefinition { Name = new string('a', 51), Kind = "Path" }, PathKind)));
        Assert.Contains("Gears has no storage kind Drive", Assert.Single(Problems(new StorageDefinition { Name = "Docs", Kind = "Drive" }, null)));
        Assert.Contains("Pick the storage's kind", Assert.Single(Problems(new StorageDefinition { Name = "Docs" }, null)));
        Assert.Contains("pick a credential", Assert.Single(Problems(new StorageDefinition { Name = "Docs", Kind = "Bucket" }, SignedKind)));
        Assert.Contains("can't be read-only", Assert.Single(Problems(new StorageDefinition { Name = "Docs", Kind = "Path", Managed = true, ReadOnly = true }, PathKind)));
        Assert.Contains("at least 1 MB", Assert.Single(Problems(new StorageDefinition { Name = "Docs", Kind = "Path", MaxUploadMb = 0 }, PathKind)));
    }

    [Fact]
    public void The_file_keeps_the_storages_with_their_scan_and_rules_and_goes_when_empty()
    {
        var file = new StorageFile
        {
            Storages =
            [
                new StorageDefinition { Name = "Archive", Kind = "Path", Managed = true },
                new StorageDefinition
                {
                    Name = "Invoices", Kind = "S3", Credential = "Invoices.S3", ReadOnly = true, MaxUploadMb = 2048,
                    Scan = new JsonObject { ["schedule"] = "hourly" }, Rules = [new JsonObject { ["folder"] = "/2026", ["fileType"] = "Invoice" }]
                }
            ]
        };
        StorageDefinitions.Write(_root, file);
        var text = File.ReadAllText(Path.Combine(_root, StorageDefinitions.Path));
        Assert.Contains("\"credential\": \"Invoices.S3\"", text);
        Assert.DoesNotContain("\"description\"", text);

        var read = StorageDefinitions.Read(_root);
        Assert.Equal(["Archive", "Invoices"], read.Storages.Select(s => s.Name));
        var invoices = StorageDefinitions.Find(read, "invoices")!;
        Assert.True(invoices.ReadOnly);
        Assert.Equal(2048, invoices.MaxUploadMb);
        Assert.Equal("hourly", invoices.Scan!["schedule"]!.GetValue<string>());
        Assert.Equal("Invoice", invoices.Rules![0]!["fileType"]!.GetValue<string>());

        StorageDefinitions.Write(_root, new StorageFile());
        Assert.False(File.Exists(Path.Combine(_root, StorageDefinitions.Path)));
        Assert.Empty(StorageDefinitions.Read(_root).Storages);
        Assert.Throws<GearsException>(() => StorageDefinitions.Parse("{ not json"));
    }

    [Fact]
    public void A_save_is_described_line_by_line_for_its_commit()
    {
        var before = new StorageDefinition { Name = "Archive", Kind = "Path" };
        Assert.Equal(["add the managed S3 storage Cold"], StorageDefinitions.Describe(null, new StorageDefinition { Name = "Cold", Kind = "S3", Managed = true }));
        Assert.Empty(StorageDefinitions.Describe(before, new StorageDefinition { Name = "Archive", Kind = "Path" }));
        Assert.Equal(["Archive is read-only", "Archive takes uploads up to 10 MB"],
            StorageDefinitions.Describe(before, new StorageDefinition { Name = "Archive", Kind = "Path", ReadOnly = true, MaxUploadMb = 10 }));
    }

    [Fact]
    public void A_location_is_its_kinds_settings_checked_and_marked_with_the_kind()
    {
        var stored = StorageDefinitions.CheckLocation(PathKind, new JsonObject { ["root"] = "  D:\\Archive  " });
        Assert.Equal("D:\\Archive", stored["root"]!.GetValue<string>());
        Assert.False(stored["createRoot"]!.GetValue<bool>());

        var value = StorageDefinitions.WriteLocation("Path", stored);
        Assert.StartsWith("{\"$storage\":\"Path\"", value);
        var (kind, settings) = StorageDefinitions.ReadLocation(value)!.Value;
        Assert.Equal("Path", kind);
        Assert.Equal("D:\\Archive", settings["root"]!.GetValue<string>());
        Assert.Null(settings[StorageDefinitions.KindProperty]);
        Assert.Null(StorageDefinitions.ReadLocation("plain password"));
        Assert.Null(StorageDefinitions.ReadLocation("{\"$shape\":\"s3\"}"));
        Assert.Null(StorageDefinitions.KindIn(null));

        Assert.Contains("have no bucket", Assert.Throws<GearsException>(() => StorageDefinitions.CheckLocation(PathKind, new JsonObject { ["root"] = "D:\\x", ["bucket"] = "b" })).Message);
        Assert.Contains("need Folder", Assert.Throws<GearsException>(() => StorageDefinitions.CheckLocation(PathKind, new JsonObject { ["root"] = " " })).Message);
        Assert.Contains("is yes or no", Assert.Throws<GearsException>(() => StorageDefinitions.CheckLocation(PathKind, new JsonObject { ["root"] = "D:\\x", ["createRoot"] = "yes" })).Message);
        Assert.Contains("one of hot, cold", Assert.Throws<GearsException>(() => StorageDefinitions.CheckLocation(SignedKind, new JsonObject { ["bucket"] = "b", ["tier"] = "warm" })).Message);
        Assert.Equal("cold", StorageDefinitions.CheckLocation(SignedKind, new JsonObject { ["bucket"] = "b", ["tier"] = "cold" })["tier"]!.GetValue<string>());
    }

    [Fact]
    public async Task A_folder_is_tested_by_listing_it_and_made_when_its_managed()
    {
        var registry = IntegrationRegistry.BuiltIn;
        using var services = IntegrationTestKit.Services(new MemorySecrets());
        var folder = Path.Combine(_root, "managed");
        var settings = new JsonObject { ["root"] = folder };

        var missing = await registry.TestStorageAsync("Path", settings, null, services, TestContext.Current.CancellationToken);
        Assert.False(missing.Succeeded);
        Assert.Contains(folder, missing.Message);

        Assert.True(PathKind.Creatable);
        Assert.True(await registry.CreateLocationAsync("Path", settings, null, services, TestContext.Current.CancellationToken));
        Assert.True(Directory.Exists(folder));
        Assert.False(await registry.CreateLocationAsync("Path", settings, null, services, TestContext.Current.CancellationToken));
        Assert.Equal("It's reachable, and empty.", (await registry.TestStorageAsync("Path", settings, null, services, TestContext.Current.CancellationToken)).Message);

        File.WriteAllText(Path.Combine(folder, "a.txt"), "a");
        Directory.CreateDirectory(Path.Combine(folder, "b"));
        var tested = await registry.TestStorageAsync("Path", settings, null, services, TestContext.Current.CancellationToken);
        Assert.True(tested.Succeeded, tested.Message);
        Assert.Equal("It's reachable: 2 items at the top.", tested.Message);

        var relative = await Assert.ThrowsAsync<GearsException>(() => registry.CreateLocationAsync("Path", new JsonObject { ["root"] = "relative\\folder" }, null, services));
        Assert.Contains("isn't a full path", relative.Message);
        Assert.False((await registry.TestStorageAsync("Nope", settings, null, services)).Succeeded);
        Assert.Contains("needs Folder", (await registry.TestStorageAsync("Path", [], null, services)).Message);
    }

    [Fact]
    public async Task The_workers_commands_test_a_storage_and_make_one()
    {
        var registry = IntegrationRegistry.BuiltIn;
        using var services = IntegrationTestKit.Services(new MemorySecrets());
        var folder = Path.Combine(_root, "by-worker");
        var json = new JsonObject { ["root"] = folder }.ToJsonString();
        Assert.True(IntegrationCommands.Handles(IntegrationCommands.TestStorage));
        Assert.True(IntegrationCommands.Handles(IntegrationCommands.CreateStorage));

        var made = await IntegrationCommands.RunAsync(IntegrationCommands.CreateStorage, ["gears-work", "create-storage", "Path", "--settings", json], registry, services);
        Assert.True(made["created"]!.GetValue<bool>());
        var tested = await IntegrationCommands.RunAsync(IntegrationCommands.TestStorage, ["gears-work", "test-storage", "Path", "--settings", json], registry, services);
        Assert.True(tested["succeeded"]!.GetValue<bool>());
        Assert.Contains("Name the storage kind", (await IntegrationCommands.RunAsync(IntegrationCommands.TestStorage, ["gears-work", "test-storage"], registry, services))["error"]!.GetValue<string>());
        Assert.Contains("no storage kind", (await IntegrationCommands.RunAsync(IntegrationCommands.CreateStorage, ["gears-work", "create-storage", "Nope", "--settings", json], registry, services))["error"]!.GetValue<string>());
    }
}
