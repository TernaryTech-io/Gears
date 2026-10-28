using System.Text.Json;
using GearsApp.Models;
using Ternary.Data;

namespace GearsApp.Api;

/// <summary>
/// Database commands the Gears server runs in this app's own process, so they use exactly the
/// app's models, providers and settings:
/// <list type="bullet">
/// <item><c>gears-db create</c>: creates the database and any missing tables.</item>
/// <item><c>gears-db add-migration &lt;name&gt; --migrations-root &lt;dir&gt;</c>: scaffolds a migration per changed category.</item>
/// <item><c>gears-db migrate</c>: applies pending migrations.</item>
/// </list>
/// Each prints one JSON line per category (<c>{"category","operation","succeeded","changed"}</c>)
/// and exits non-zero if any failed.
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
        var failed = false;
        foreach (var config in services.GetServices<DataSourceConfiguration>())
        {
            var category = config.DataSourceType.RecordInterfaceType();
            if (category is null || category.Assembly != ModelLibrary.Assembly || config.BuilderType is null)
                continue;
            var builder = (IDataSourceBuilder)services.GetRequiredService(config.BuilderType);
            var name = ModelLibrary.CategoryName(category);
            bool succeeded, changed = true;
            switch (command)
            {
                case "create":
                    succeeded = builder.CreateDatabase(dropIfExists: false);
                    break;
                case "add-migration" when args.Length > 2 && builder is IEntityFrameworkDataSourceBuilder ef:
                    // false also means "no model changes"; a real failure is logged by the builder.
                    changed = ef.CreateMigration($"{name}_{args[2]}");
                    succeeded = true;
                    break;
                case "migrate" when builder is IEntityFrameworkDataSourceBuilder ef:
                    succeeded = ef.ApplyMigrations();
                    break;
                case "migrate":
                    succeeded = builder.CreateDatabase(dropIfExists: false);
                    break;
                case "add-migration":
                    changed = false;
                    succeeded = true;
                    break;
                default:
                    Console.Error.WriteLine($"Unknown gears-db command '{command}'. Use create, add-migration <name> or migrate.");
                    return 2;
            }
            failed |= !succeeded;
            Console.WriteLine(JsonSerializer.Serialize(new { category = name, operation = command, succeeded, changed }));
        }
        return failed ? 1 : 0;
    }
}
