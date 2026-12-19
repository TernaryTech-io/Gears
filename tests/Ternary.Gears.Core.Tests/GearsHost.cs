using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Ternary.Data;
using Ternary.Gears.Data;
using Ternary.Gears.Licensing;
using Ternary.Gears.Projects;
using Ternary.Gears.Setup;
using Ternary.Gears.Users;

namespace Ternary.Gears.Core.Tests;

/// <summary>A Gears database on a temp SQLite file (or the given settings), with the dev licensing stub.</summary>
public sealed class GearsHost : IDisposable
{
    private readonly string? _file;

    public GearsHost(Edition edition = Edition.Community, DatabaseSettings? database = null)
    {
        if (database is null)
        {
            var folder = Path.Combine(Path.GetTempPath(), "ternary-gears-tests");
            Directory.CreateDirectory(folder);
            _file = Path.Combine(folder, $"{Guid.NewGuid():N}.db");
            database = new DatabaseSettings { Provider = DataSourceProvider.Sqlite }
                .UseConnection($"Data Source={_file}")
                .UseNewDatabase();
        }

        var licensing = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Mode"] = nameof(LicensingMode.Dev),
            ["DevEdition"] = edition.ToString()
        }).Build();
        WorkFolder = Path.Combine(Path.GetTempPath(), "ternary-gears-tests", "work", Guid.NewGuid().ToString("N"));
        var workspaces = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["RepositoriesPath"] = Path.Combine(WorkFolder, "repos"),
            ["EnvironmentsPath"] = Path.Combine(WorkFolder, "environments"),
            ["DeploymentsPath"] = Path.Combine(WorkFolder, "deployments"),
            ["HostsPath"] = Path.Combine(WorkFolder, "hosts"),
            ["WorkersPath"] = Path.Combine(WorkFolder, "workers"),
            ["TemplatesPath"] = Path.Combine(GearsRoot, "src", "Ternary.Gears.Templates", "content"),
            ["PackageFeed"] = PackageFeed
        }).Build();
        Services = new ServiceCollection()
            .AddLogging(b => b.SetMinimumLevel(LogLevel.Warning))
            .AddSingleton<Workspaces.ISecretProtector, ReversingProtector>()
            .AddGearsCore(database, licensing, workspaces)
            .BuildServiceProvider();
        Services.GetRequiredService<GearsDatabaseBuilder>().EnsureCreated();
    }

    public ServiceProvider Services { get; }

    /// <summary>The temp SQLite file, when the host made one.</summary>
    public string? DatabaseFile => _file;

    /// <summary>This test run's repositories and environment databases.</summary>
    public string WorkFolder { get; }

    /// <summary>The package feed: GEARS_PACKAGE_FEED, or artifacts/packages (build/pack-local.ps1).</summary>
    public static string PackageFeed => Environment.GetEnvironmentVariable("GEARS_PACKAGE_FEED") is { Length: > 0 } feed ? feed : Path.Combine(GearsRoot, "artifacts", "packages");

    /// <summary>The Ternary.Gears folder (templates, artifacts/packages), found above the test output.</summary>
    public static string GearsRoot { get; } = FindGearsRoot();

    private static string FindGearsRoot()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
            if (File.Exists(Path.Combine(dir.FullName, "Ternary.Gears.slnx")))
                return dir.FullName;
        throw new InvalidOperationException("Ternary.Gears.slnx wasn't found above the test output.");
    }

    /// <summary>Stands in for Data Protection: reversible and obviously not plain text.</summary>
    private sealed class ReversingProtector : Workspaces.ISecretProtector
    {
        public string Protect(string plain) => "x:" + new string(plain.Reverse().ToArray());
        public string Unprotect(string protectedText) => new(protectedText[2..].Reverse().ToArray());
    }

    public SetupService Setup => Services.GetRequiredService<SetupService>();
    public LicenseService Licenses => Services.GetRequiredService<LicenseService>();
    public UserService Users => Services.GetRequiredService<UserService>();
    public ProjectService Projects => Services.GetRequiredService<ProjectService>();
    public AccessTokenService Tokens => Services.GetRequiredService<AccessTokenService>();
    public DevLicensingClient DevClient => Services.GetRequiredService<DevLicensingClient>();

    /// <summary>The first admin's password in <see cref="ActivateAsync"/>.</summary>
    public const string AdminPassword = "correct horse battery";

    /// <summary>Runs setup through the dev stub's device flow and returns the first admin (dev@ternary.local).</summary>
    public async Task<Records.GearsUser> ActivateAsync()
    {
        var device = await Setup.StartActivationAsync(Setup.SetupCode, "Test instance", "dev@ternary.local", "Dev Admin", AdminPassword);
        var (status, admin) = await Setup.CompleteActivationAsync(Setup.SetupCode, device.DeviceCode);
        Assert.Equal(DeviceTokenStatus.Approved, status);
        return admin!;
    }

    public void Dispose()
    {
        Services.Dispose();
        // Its repositories hold built apps and Workers (over a gigabyte each), so they go with it.
        try { Directory.Delete(WorkFolder, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        if (_file is null)
            return;
        Ternary.Gears.Data.SqlitePools.Release($"Data Source={_file}");
        foreach (var file in Directory.GetFiles(Path.GetDirectoryName(_file)!, Path.GetFileName(_file) + "*"))
            File.Delete(file);
    }
}
