using Microsoft.Extensions.DependencyInjection;
using Ternary.Data;
using Ternary.Data.LiteDb;
using Ternary.Data.MongoDb;
using Ternary.Data.MsSql;
using Ternary.Data.MySql;
using Ternary.Data.PgSql;
using Ternary.Data.SqlLite;
using Ternary.Gears.Records;

namespace Ternary.Gears.Data;

/// <summary>Creates and updates the Gears database.</summary>
public sealed class GearsDatabaseBuilder(IDataSourceBuilder builder)
{
    /// <summary>The underlying Ternary.Data builder.</summary>
    public IDataSourceBuilder Builder { get; } = builder;

    /// <summary>
    /// Creates the database and any missing tables. Safe to call on every start.
    /// <c>CreateDatabase(false)</c>: every provider implements it as "create what's missing".
    /// </summary>
    /// <exception cref="InvalidOperationException">The builder reported a failure; its exception is the inner exception.</exception>
    public void EnsureCreated()
    {
        var result = Builder.CreateDatabase(dropIfExists: false);
        if (!result.IsSuccess)
            throw new InvalidOperationException($"The Gears database couldn't be created or updated: {result.Message}", result.Exception);
        // A newer Gears' columns on tables an older one made (a setting added to a record): creating
        // the database only adds missing tables, so a query naming the new column would fail.
        var updated = Builder.UpdateTables();
        if (!updated.IsSuccess)
            throw new InvalidOperationException($"The Gears database's tables couldn't be brought up to date: {updated.Message}", updated.Exception);
    }
}

/// <summary>Registers the Gears database.</summary>
public static class GearsDatabaseExtensions
{
    /// <summary>The providers the Gears database can use.</summary>
    public static IReadOnlyList<DataSourceProvider> SupportedProviders { get; } =
    [
        DataSourceProvider.PgSql, DataSourceProvider.MsSql, DataSourceProvider.MySql,
        DataSourceProvider.MongoDb, DataSourceProvider.LiteDb, DataSourceProvider.SqlLite
    ];

    /// <summary>
    /// Registers the Gears database on <see cref="DataSourceSettings.Provider"/>, plus
    /// <see cref="IDataSourceProvider{TRecord, TKey}"/> for <see cref="IGearsRecord"/> and
    /// <see cref="GearsDatabaseBuilder"/>.
    /// </summary>
    /// <exception cref="NotSupportedException">The provider isn't in <see cref="SupportedProviders"/>.</exception>
    public static IServiceCollection AddGearsDatabase(this IServiceCollection services, DatabaseSettings settings)
    {
        var interfaceType = typeof(IGearsRecord);
        _ = settings.Provider switch
        {
            DataSourceProvider.PgSql => services.UsePgSqlDataSource(interfaceType, settings),
            DataSourceProvider.MsSql => services.UseMsSqlDataSource(interfaceType, settings),
            DataSourceProvider.MySql => services.UseMySqlDataSource(interfaceType, settings),
            DataSourceProvider.MongoDb => services.UseMongoDbDataSource(interfaceType, settings),
            DataSourceProvider.LiteDb => services.UseLiteDbDataSource(interfaceType, settings),
            DataSourceProvider.SqlLite => services.UseSqlLiteDataSource(interfaceType, settings),
            _ => throw new NotSupportedException($"The Gears database can't use {settings.Provider}. Use one of: {string.Join(", ", SupportedProviders)}.")
        };

        var config = ITernaryData.GetDynamicConfiguraton(interfaceType, settings.Provider);
        services.AddSingleton<IDataSourceProvider<IGearsRecord, Key>>(sp => (IDataSourceProvider<IGearsRecord, Key>)sp.GetRequiredService(config.ServiceType));
        services.AddTransient(sp => new GearsDatabaseBuilder((IDataSourceBuilder)sp.GetRequiredService(config.BuilderType!)));
        return services;
    }
}
