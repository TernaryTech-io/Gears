using System.Reflection;
using Microsoft.Extensions.Configuration;
using Ternary.Data;

namespace GearsApp.Models;

/// <summary>
/// The model library's categories (record interfaces) and their settings. Hosts register a data
/// source per category; every category shares the project's one database. The Database Data
/// Sources' interfaces (<see cref="Databases"/>) are another application's databases instead,
/// each on its own connection, and are never migrated or dropped.
/// </summary>
/// <remarks>Gears owns this file: it's brought up to the current template when the model is saved.</remarks>
public static class ModelLibrary
{
    /// <summary>The configuration entry, under <c>TernaryData:DataSources</c>, for the project database.</summary>
    public const string DatabaseName = "Database";

    /// <summary>This assembly.</summary>
    public static Assembly Assembly => typeof(ModelLibrary).Assembly;

    /// <summary>The project database's categories: the public record interfaces declared in this assembly, apart from <see cref="Databases"/>.</summary>
    public static IReadOnlyList<Type> Categories { get; } =
        [.. Assembly.GetTypes().Where(t => t.IsInterface && t.IsPublic && typeof(IRecord).IsAssignableFrom(t) && !IsDatabase(t)).OrderBy(t => t.Name)];

    /// <summary>The Database Data Sources' record interfaces (<see cref="DatabaseDataSourceAttribute"/>), generated in <c>Data/Generated</c>.</summary>
    public static IReadOnlyList<Type> Databases { get; } =
        [.. Assembly.GetTypes().Where(t => t.IsInterface && t.IsPublic && typeof(IRecord).IsAssignableFrom(t) && IsDatabase(t)).OrderBy(t => t.Name)];

    /// <summary>Whether <paramref name="category"/> is a Database Data Source's: another application's database.</summary>
    public static bool IsDatabase(Type category) => category.IsDefined(typeof(DatabaseDataSourceAttribute), false);

    /// <summary>
    /// The settings for one category: the project database, with migrations in
    /// <c>Migrations/{Category}</c> under <paramref name="migrationsRoot"/>, compiled into this assembly.
    /// </summary>
    public static DatabaseSettings Settings(IConfiguration configuration, Type category, string? migrationsRoot = null)
    {
        var settings = DependenctInjectionExtentions.ReadSettings(configuration, DatabaseName);
        settings.Migrations.Assembly = Assembly.GetName().Name;
        settings.Migrations.Folder = Path.Combine(migrationsRoot ?? "Migrations", CategoryName(category)) + Path.DirectorySeparatorChar;
        return settings;
    }

    /// <summary>
    /// The settings for a Database Data Source (<c>TernaryData:DataSources:{CategoryName}</c>): an
    /// existing database, so nothing is migrated, created or dropped there.
    /// </summary>
    /// <remarks>
    /// An Azure Cosmos DB connection string names its database as Gears keeps it
    /// (<c>AccountEndpoint=…;AccountKey=…;Database=crm</c>), which is the settings'
    /// <c>DatabaseName</c> unless configuration gives one.
    /// </remarks>
    /// <returns><see langword="null"/> when its connection string isn't configured.</returns>
    public static DatabaseSettings? DatabaseSettings(IConfiguration configuration, Type database)
    {
        var name = CategoryName(database);
        if (string.IsNullOrWhiteSpace(configuration[$"TernaryData:DataSources:{name}:ConnectionString"]))
            return null;
        var settings = DependenctInjectionExtentions.ReadSettings(configuration, name);
        settings.Mode = DataSourceMode.ExistingDatabase;
        settings.Protection.NeverDeleteDatabase = true;
        settings.Migrations.Enabled = false;
        if (string.IsNullOrWhiteSpace(settings.DatabaseName) && CosmosDatabase(settings.ConnectionString) is { } cosmos)
            settings.DatabaseName = cosmos;
        return settings;
    }

    /// <summary>The database an Azure Cosmos DB connection string names (<c>Database=crm</c>), or <see langword="null"/>.</summary>
    private static string? CosmosDatabase(string? connectionString)
    {
        if (connectionString is null || !connectionString.Contains("AccountEndpoint", StringComparison.OrdinalIgnoreCase))
            return null;
        try
        {
            var pairs = new System.Data.Common.DbConnectionStringBuilder { ConnectionString = connectionString };
            return pairs.TryGetValue("Database", out var value) && value?.ToString() is { Length: > 0 } found ? found.Trim() : null;
        }
        catch (ArgumentException)
        {
            return null;
        }
    }

    /// <summary><c>IOnlineShop</c> → <c>OnlineShop</c>.</summary>
    public static string CategoryName(Type category)
        => category.Name.Length > 1 && category.Name[0] == 'I' && char.IsUpper(category.Name[1]) ? category.Name[1..] : category.Name;
}

/// <summary>
/// Marks a Database Data Source's record interface: another application's database, which
/// <see cref="ModelLibrary.Categories"/> leaves out and the API registers on its own connection.
/// Gears writes it on the interfaces it generates.
/// </summary>
/// <param name="name">The data source's name in Gears.</param>
[AttributeUsage(AttributeTargets.Interface, AllowMultiple = false)]
public sealed class DatabaseDataSourceAttribute(string name) : Attribute
{
    /// <summary>The data source's name in Gears.</summary>
    public string Name { get; } = name;
}
