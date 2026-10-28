using System.Reflection;
using Microsoft.Extensions.Configuration;
using Ternary.Data;

namespace GearsApp.Models;

/// <summary>
/// The model library's categories (record interfaces) and their settings. Hosts register a data
/// source per category; every category shares the project's one database.
/// </summary>
public static class ModelLibrary
{
    /// <summary>The configuration entry, under <c>TernaryData:DataSources</c>, for the project database.</summary>
    public const string DatabaseName = "Database";

    /// <summary>This assembly.</summary>
    public static Assembly Assembly => typeof(ModelLibrary).Assembly;

    /// <summary>Every category: the public record interfaces declared in this assembly.</summary>
    public static IReadOnlyList<Type> Categories { get; } =
        [.. Assembly.GetTypes().Where(t => t.IsInterface && t.IsPublic && typeof(IRecord).IsAssignableFrom(t)).OrderBy(t => t.Name)];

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

    /// <summary><c>IOnlineShop</c> → <c>OnlineShop</c>.</summary>
    public static string CategoryName(Type category)
        => category.Name.Length > 1 && category.Name[0] == 'I' && char.IsUpper(category.Name[1]) ? category.Name[1..] : category.Name;
}
