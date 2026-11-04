using System.Globalization;
using System.Reflection;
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
/// <item><c>gears-db datasets &lt;file&gt;</c>: writes datasets' values (the file's <c>DatasetSync</c>s): renames, then removals (retired while records use them), then the values in order with their display values; retired values nothing uses any more are deleted.</item>
/// <item><c>gears-db files &lt;file&gt;</c>: writes external data sources' files (the file's entries) into the Project Database's file store, each replacing its data source's earlier file.</item>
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
        if (command == "datasets")
            return Datasets(services, args.Length > 2 ? args[2] : "");
        if (command == "files")
            return Files(services, args.Length > 2 ? args[2] : "");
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

    /// <summary>The metadata key naming the data source a stored file belongs to.</summary>
    public const string DataSourceMetadata = "gears.dataSource";

    /// <summary>An external data source's file to write, as the Gears server sends it: where Gears keeps it.</summary>
    private sealed record FileEntry(string Source, string FileName, string Path);

    /// <summary>
    /// Writes each data source's file into the Project Database's file store (its tables are made
    /// when missing), replacing the data source's earlier file; one JSON line per file.
    /// </summary>
    private static int Files(IServiceProvider services, string file)
    {
        var entries = JsonSerializer.Deserialize<List<FileEntry>>(File.ReadAllText(file), new JsonSerializerOptions(JsonSerializerDefaults.Web)) ?? [];
        // The Project Database's data source: the one the model library's own record interface uses.
        var config = services.GetServices<DataSourceConfiguration>()
            .Where(c => c.FileStorageType is not null && c.DataSourceType.RecordInterfaceType() is { } i && i.Assembly == ModelLibrary.Assembly)
            .Cast<DataSourceConfiguration?>().FirstOrDefault();
        var failed = false;
        string? problem = config is null ? "The Project Database has no file store." : null;
        if (config is { FileStorageBuilder: { } builderType })
        {
            try
            {
                var created = ((IDataSourceBuilder)services.GetRequiredService(builderType)).CreateTables();
                if (!created.IsSuccess)
                    problem = created.Message;
            }
            catch (NotSupportedException)
            {
                // Document databases keep files without tables to create.
            }
        }
        foreach (var entry in entries)
        {
            bool succeeded = true, changed = false;
            string message;
            try
            {
                if (problem is not null)
                    throw new InvalidOperationException(problem);
                var provider = (IDataSourceProvider)services.GetRequiredService(config!.Value.ServiceType);
                var replaced = 0;
                using (var store = provider.OpenFileStore())
                {
                    var stored = ((IDataSource<IFileStorage, Key>)store).Query<FileRecord>(q => q.ToList())
                        .Where(f => f.Metadata.TryGetValue(DataSourceMetadata, out var source) && source == entry.Source).ToList();
                    foreach (var old in stored)
                    {
                        store.DeleteFile(old.Id);
                        replaced++;
                    }
                }
                using var content = File.OpenRead(entry.Path);
                var record = FileRecord.FromStream(content, entry.FileName).AddMetadata(DataSourceMetadata, entry.Source);
                var uploaded = provider.Upload(record);
                changed = true;
                message = $"Wrote {entry.FileName} ({uploaded.Size:N0} bytes){(replaced > 0 ? ", replacing the earlier file" : "")}.";
            }
            catch (Exception e)
            {
                succeeded = false;
                message = e.GetBaseException().Message;
            }
            failed |= !succeeded;
            Console.WriteLine(JsonSerializer.Serialize(new { category = entry.Source, operation = "files", succeeded, changed, message }));
        }
        return failed ? 1 : 0;
    }

    /// <summary>A dataset's values to write, as the Gears server sends them.</summary>
    private sealed record DatasetSync(string Name, List<DatasetEntry> Values, List<DatasetRename> Renames, List<string> Removed);
    private sealed record DatasetEntry(string Value, string Display);
    private sealed record DatasetRename(string From, string To);

    /// <summary>Writes each dataset's values; one JSON line per dataset.</summary>
    private static int Datasets(IServiceProvider services, string file)
    {
        var syncs = JsonSerializer.Deserialize<List<DatasetSync>>(File.ReadAllText(file), new JsonSerializerOptions(JsonSerializerDefaults.Web)) ?? [];
        var failed = false;
        foreach (var sync in syncs)
        {
            bool succeeded = true, changed = false;
            string message;
            try
            {
                (changed, message) = SyncDataset(services, sync).GetAwaiter().GetResult();
            }
            catch (Exception e)
            {
                succeeded = false;
                message = e.GetBaseException().Message;
            }
            failed |= !succeeded;
            Console.WriteLine(JsonSerializer.Serialize(new { category = sync.Name, operation = "datasets", succeeded, changed, message }));
        }
        return failed ? 1 : 0;
    }

    private static async Task<(bool Changed, string Message)> SyncDataset(IServiceProvider services, DatasetSync sync)
    {
        var type = ModelLibrary.Assembly.GetTypes().FirstOrDefault(t => t.Name == sync.Name && typeof(IRecord).IsAssignableFrom(t))
            ?? throw new InvalidOperationException($"There's no dataset {sync.Name} in the model library.");
        var config = services.GetServices<DataSourceConfiguration>().Where(c => c.DataSourceType.RecordInterfaceType() is { } i && i.IsAssignableFrom(type))
            .Cast<DataSourceConfiguration?>().FirstOrDefault()
            ?? throw new InvalidOperationException($"No data source serves {sync.Name}.");
        var provider = (IDataSourceProvider)services.GetRequiredService(config.ServiceType);
        var typed = provider.GetType().GetInterfaces().First(i => i.IsGenericType && i.GetGenericTypeDefinition() == typeof(IDataSourceProvider<,>));
        var list = typeof(GearsDb).GetMethod(nameof(ListAll), BindingFlags.NonPublic | BindingFlags.Static)!
            .MakeGenericMethod(typed.GetGenericArguments()[0], typed.GetGenericArguments()[1], type);
        var records = await (Task<List<IRecord>>)list.Invoke(null, [provider])!;

        var valueProperty = type.GetProperty("Value")!;
        var orderProperty = type.GetProperty("Order")!;
        // Datasets saved before display values and retiring have neither.
        var displayProperty = type.GetProperty("DisplayValue");
        var retiredProperty = type.GetProperty("Retired");
        var valueType = Nullable.GetUnderlyingType(valueProperty.PropertyType) ?? valueProperty.PropertyType;
        object Convert(string text) => valueType == typeof(string) ? text : System.Convert.ChangeType(text, valueType, CultureInfo.InvariantCulture);
        bool Matches(IRecord record, object value) => valueType == typeof(string)
            ? string.Equals(valueProperty.GetValue(record) as string, (string)value, StringComparison.OrdinalIgnoreCase)
            : Equals(valueProperty.GetValue(record), value);
        IRecord? Find(string text) { var value = Convert(text); return records.FirstOrDefault(r => Matches(r, value)); }
        bool Retired(IRecord record) => retiredProperty?.GetValue(record) is true;

        int added = 0, renamed = 0, removed = 0, updated = 0, cleaned = 0;
        List<string> retired = [];
        foreach (var rename in sync.Renames)
        {
            if (Find(rename.From) is not { } record || Find(rename.To) is not null)
                continue;
            valueProperty.SetValue(record, Convert(rename.To));
            await provider.UpdateAsync(record);
            renamed++;
        }
        // A value records still use can't be deleted: it's retired until they're changed.
        foreach (var text in sync.Removed)
        {
            if (Find(text) is not { } record)
                continue;
            if (await TryDelete(provider, record))
            {
                records.Remove(record);
                removed++;
            }
            else if (retiredProperty is not null && !Retired(record))
            {
                retiredProperty.SetValue(record, true);
                await provider.UpdateAsync(record);
                retired.Add(text);
            }
        }

        // Display values are unique: ones that change move aside first, so two can swap.
        var wanted = sync.Values.Select((entry, i) => (Entry: entry, Order: i + 1, Record: Find(entry.Value))).ToList();
        if (displayProperty is not null)
        {
            foreach (var (entry, _, record) in wanted)
            {
                if (record is null || Equals(displayProperty.GetValue(record), entry.Display))
                    continue;
                displayProperty.SetValue(record, $"\u0001{record.Id}");
                await provider.UpdateAsync(record);
            }
        }
        foreach (var (entry, order, record) in wanted)
        {
            if (record is not null)
            {
                var changed = !Equals(orderProperty.GetValue(record), order)
                    || displayProperty is not null && !Equals(displayProperty.GetValue(record), entry.Display)
                    || Retired(record);
                if (!changed)
                    continue;
                orderProperty.SetValue(record, order);
                displayProperty?.SetValue(record, entry.Display);
                retiredProperty?.SetValue(record, false);
                await provider.UpdateAsync(record);
                updated++;
            }
            else
            {
                var created = (IRecord)Activator.CreateInstance(type)!;
                orderProperty.SetValue(created, order);
                valueProperty.SetValue(created, Convert(entry.Value));
                displayProperty?.SetValue(created, entry.Display);
                records.Add(await provider.InsertAsync(created));
                added++;
            }
        }

        // Retired values nothing uses any more go.
        foreach (var record in records.Where(r => Retired(r) && !wanted.Any(w => w.Record == r)).ToList())
            if (await TryDelete(provider, record))
            {
                records.Remove(record);
                cleaned++;
            }

        List<string> parts = [];
        if (added > 0) parts.Add($"{added} added");
        if (renamed > 0) parts.Add($"{renamed} renamed");
        if (removed > 0) parts.Add($"{removed} removed");
        if (updated > 0) parts.Add($"{updated} reordered or relabeled");
        if (cleaned > 0) parts.Add($"{cleaned} retired value{(cleaned == 1 ? "" : "s")} deleted");
        var message = parts.Count == 0 ? "Up to date." : string.Join(", ", parts) + ".";
        if (retired.Count > 0)
            message += $" Retired {string.Join(", ", retired)}: records still use {(retired.Count == 1 ? "it" : "them")}, so it stays until they're changed.";
        return (parts.Count > 0 || retired.Count > 0, message);
    }

    /// <summary>Deletes a record; false when the database refuses (other records point to it).</summary>
    private static async Task<bool> TryDelete(IDataSourceProvider provider, IRecord record)
    {
        try
        {
            await provider.DeleteAsync(new List<IRecord> { record });
            return true;
        }
        catch (Exception)
        {
            return false;
        }
    }

    private static async Task<List<IRecord>> ListAll<TRecord, TKey, T>(IDataSourceProvider<TRecord, TKey> provider)
        where TRecord : IRecord
        where TKey : class, IKey
        where T : class, TRecord
        => [.. (await provider.FindAsync<T>((records, _) => Task.FromResult<IEnumerable<T>>([.. records]))).Cast<IRecord>()];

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
