using Ternary.Data;
using Ternary.Gears.Licensing;
using Ternary.Gears.Records;

namespace Ternary.Gears.Core.Tests;

/// <summary>
/// The core flow on each Gears database provider. LiteDB always runs; server providers run when
/// <c>GEARS_TEST_PGSQL</c>, <c>GEARS_TEST_MONGODB</c>, <c>GEARS_TEST_MSSQL</c> or
/// <c>GEARS_TEST_MYSQL</c> holds a connection string with a <c>{db}</c> placeholder, filled with a
/// fresh database name per run (the databases are left behind; use a throwaway server).
/// </summary>
public class ProviderTests
{
    public static TheoryData<DataSourceProvider> Providers =>
    [
        DataSourceProvider.Sqlite, DataSourceProvider.LiteDb, DataSourceProvider.PgSql, DataSourceProvider.MongoDb,
        DataSourceProvider.MsSql, DataSourceProvider.MySql
    ];

    [Theory]
    [MemberData(nameof(Providers))]
    public async Task SetupProjectsMembersAndTokens_WorkOnEveryProvider(DataSourceProvider provider)
    {
        var settings = Settings(provider);
        Assert.SkipWhen(settings is null, $"Set GEARS_TEST_{provider.ToString().ToUpperInvariant()} to run against {provider}.");
        string? liteDbFile = provider == DataSourceProvider.LiteDb ? settings!.ConnectionString!.Split('=')[1] : null;
        try
        {
            using var host = new GearsHost(Edition.Community, settings);
            var admin = await host.ActivateAsync();
            Assert.True(admin.BreakGlass);

            var project = host.Projects.Create(admin, "Online Shop", null);
            var editor = host.Users.Create("editor@example.com", "Editor", "correct horse battery");
            host.Projects.SetMember(admin, project.Id, editor.Id, ProjectRole.Editor);
            // Updating a user with a linked login (an owned collection) must work on every provider.
            // (The editor, since a break-glass admin can't be linked.)
            host.Users.Link(editor.Id, "pocket-id", "subject-1");
            Assert.Equal(editor.Id, host.Users.FindByExternalLogin("pocket-id", "subject-1")!.Id);
            host.Users.Rename(editor.Id, "Renamed Editor");
            host.Users.Update(editor.Id, null, null, null);
            Assert.Equal(editor.Id, host.Users.FindByExternalLogin("pocket-id", "subject-1")!.Id);
            Assert.Equal(GearsError.LicenseLimit, Assert.Throws<GearsException>(() => host.Projects.Create(admin, "Second", null)).Error);
            Assert.Equal(new LicenseUsage(1, 1, 1, 0), host.Licenses.Usage());
            Assert.Single(host.Projects.List(editor));

            var (_, token) = host.Tokens.Create(editor.Id, "laptop");
            Assert.Equal(editor.Id, host.Tokens.Validate(token)!.UserId);
            Assert.NotNull(host.Users.VerifyPassword("editor@example.com", "correct horse battery"));

            host.Projects.Delete(admin, project.Id);
            Assert.Empty(host.Projects.List(admin));
        }
        finally
        {
            if (liteDbFile is not null)
                foreach (var file in Directory.GetFiles(Path.GetDirectoryName(liteDbFile)!, Path.GetFileNameWithoutExtension(liteDbFile) + "*"))
                    File.Delete(file);
        }
    }

    private static DatabaseSettings? Settings(DataSourceProvider provider)
    {
        var database = $"gears_test_{Guid.NewGuid():N}"[..24];
        if (provider == DataSourceProvider.Sqlite)
        {
            var folder = Path.Combine(Path.GetTempPath(), "ternary-gears-tests");
            Directory.CreateDirectory(folder);
            return new DatabaseSettings { Provider = provider }
                .UseConnection($"Data Source={Path.Combine(folder, database + ".db")}")
                .UseNewDatabase();
        }
        if (provider == DataSourceProvider.LiteDb)
        {
            var folder = Path.Combine(Path.GetTempPath(), "ternary-gears-tests");
            Directory.CreateDirectory(folder);
            return new DatabaseSettings { Provider = provider }
                .UseConnection($"Filename={Path.Combine(folder, database + ".litedb")}")
                .UseNewDatabase();
        }
        // A connection string with {db} where the database name goes, e.g.
        // Host=localhost;Username=postgres;Password=...;Database={db}
        var connection = Environment.GetEnvironmentVariable($"GEARS_TEST_{provider.ToString().ToUpperInvariant()}");
        return string.IsNullOrWhiteSpace(connection)
            ? null
            : new DatabaseSettings { Provider = provider }.UseConnection(connection.Replace("{db}", database)).UseNewDatabase();
    }
}
