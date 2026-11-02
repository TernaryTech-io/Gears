using System.Text.Json;
using GearsApp.Models;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Ternary.Data;

namespace GearsApp.Api;

/// <summary>
/// Database commands the Gears server runs in this app's own process, so they use exactly the
/// app's models, providers and settings:
/// <list type="bullet">
/// <item><c>gears-db create</c>: creates the database and any missing tables.</item>
/// <item><c>gears-db add-migration &lt;name&gt; --migrations-root &lt;dir&gt;</c>: scaffolds a migration per changed category.</item>
/// <item><c>gears-db migrate</c>: applies pending migrations.</item>
/// <item><c>gears-db script</c>: the SQL <c>migrate</c> would run: the pending migrations and their script.</item>
/// <item><c>gears-db delete</c>: drops the database, if it exists.</item>
/// <item><c>gears-db recreate</c>: <c>delete</c>, then <c>migrate</c>: an empty database with the current schema.</item>
/// </list>
/// Each prints one JSON line per category (<c>{"category","operation","succeeded","changed","message"}</c>,
/// plus <c>"pending"</c> and <c>"script"</c> for <c>script</c>) and exits non-zero if any failed.
/// </summary>
internal static class GearsDb
{
    public static bool IsCommand(string[] args) => args.Length > 0 && args[0] == "gears-db";

    /// <summary>The <c>--migrations-root</c> argument: where <c>Migrations/{Category}</c> folders go.</summary>
    public static string? MigrationsRoot(string[] args)
    {
        var index = Array.IndexOf(args, "--migrations-root");
        return index >= 0 && index + 1 < args.Length ? args[index + 1] : null;
    }

    public static int Run(IServiceProvider services, string[] args)
    {
        var command = args.Length > 1 ? args[1] : "";
        // Every category's database is dropped before any is created again: they may share one.
        if (command == "recreate")
        {
            var deleted = Run(services, ["gears-db", "delete", .. args[2..]]);
            return deleted != 0 ? deleted : Run(services, ["gears-db", "migrate", .. args[2..]]);
        }
        var failed = false;
        foreach (var config in services.GetServices<DataSourceConfiguration>())
        {
            var category = config.DataSourceType.RecordInterfaceType();
            if (category is null || category.Assembly != ModelLibrary.Assembly || config.BuilderType is null)
                continue;
            var builder = (IDataSourceBuilder)services.GetRequiredService(config.BuilderType);
            var name = ModelLibrary.CategoryName(category);
            BuildResult result;
            string[]? pending = null;
            string? script = null;
            switch (command)
            {
                case "create":
                    result = builder.CreateDatabase(dropIfExists: false);
                    break;
                case "add-migration" when args.Length > 2 && builder is IEntityFrameworkDataSourceBuilder ef:
                    result = ef.CreateMigration($"{name}_{args[2]}");
                    break;
                case "migrate" when builder is IEntityFrameworkDataSourceBuilder ef:
                    result = ef.ApplyMigrations();
                    break;
                case "migrate":
                    result = builder.CreateDatabase(dropIfExists: false);
                    break;
                case "script" when builder is IEntityFrameworkDataSourceBuilder:
                    (pending, script) = Script(builder);
                    result = pending.Length > 0
                        ? BuildResult.Success($"{pending.Length} pending migrations.")
                        : BuildResult.NoChanges("No pending migrations.");
                    break;
                case "script":
                    // Document databases have no migrations: `migrate` creates what's missing.
                    pending = [];
                    result = BuildResult.NoChanges("Document databases have no migrations; migrate creates what's missing.");
                    break;
                case "add-migration":
                    result = BuildResult.NoChanges("Document databases have no migrations.");
                    break;
                case "delete":
                    result = builder.DeleteDatabase();
                    break;
                default:
                    Console.Error.WriteLine($"Unknown gears-db command '{command}'. Use create, add-migration <name>, migrate, script, delete or recreate.");
                    return 2;
            }
            var succeeded = result.IsSuccess;
            var changed = result.Status != BuildResultStatus.NoChanges;
            var message = result.Message;
            failed |= !succeeded;
            Console.WriteLine(command == "script"
                ? JsonSerializer.Serialize(new { category = name, operation = command, succeeded, changed, message, pending, script })
                : JsonSerializer.Serialize(new { category = name, operation = command, succeeded, changed, message }));
        }
        return failed ? 1 : 0;
    }

    /// <summary>The migrations the database hasn't applied, and the SQL that applies them.</summary>
    private static (string[] Pending, string? Script) Script(IDataSourceBuilder builder)
    {
        using var source = builder.OpenDataSource();
        var context = (DbContext)source;
        IReadOnlyList<string> applied;
        try
        {
            applied = context.Database.GetAppliedMigrations().ToList();
        }
        catch (Exception)
        {
            // The database doesn't exist yet: everything is pending.
            applied = [];
        }
        var pending = context.Database.GetMigrations().Except(applied).ToArray();
        if (pending.Length == 0)
            return ([], null);
        var migrator = context.GetService<IMigrator>();
        return (pending, migrator.GenerateScript(applied.Count == 0 ? Migration.InitialDatabase : applied[^1], pending[^1]));
    }
}
