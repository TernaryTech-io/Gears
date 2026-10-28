using Csv;
using LiteDB;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using System.Reflection;
using Ternary.Cmd;
using Ternary.Cmd.Builder;
using Ternary.Data;
using Ternary.Data.Csv;
using Ternary.Data.LiteDb;
using Ternary.Data.MongoDb;
using Ternary.Data.MsSql;
using Ternary.Data.MySql;
using Ternary.Data.PgSql;
using Ternary.Data.Spreadsheet;
using Ternary.Data.SqlLite;
using Ternary.Gears.CommandLine;
using Ternary.Gears.Models;
using Ternary.Gears.Services;
using Ternary.Gears.Worker;
using Ternary.Logging.Core;

namespace Ternary.Gears.Configuration;

internal static class ApplicationContext
{
    internal static Dictionary<Type, DataSourceConfiguration> RegisteredTypes = [];
}

public static class GearsAppBuilderExtensions
{
    internal static CmdAppBuilder CreateCmdAppBuilder(this GearsAppBuilder _this, string[] arguments)
    {
        var cliBuilder = CmdApp.CreateBuilder(arguments, (options) =>
        {
            options.EnableConvertArgumentNameToLowerCase = true;
            options.EnableConvertCommandNameToLowerCase = true;
            options.EnableConvertOptionNameToLowerCase = true;
            options.EnableShellCompletionSupport = true;
            options.TreatPublicMethodsAsCommands = false;
        });

        //AppDomain.CurrentDomain.AssemblyLoad += CurrentDomain_AssemblyLoad;

        return cliBuilder;
    }
    internal static GearsAppBuilder AddGearsCommands(this GearsAppBuilder _this)
    {
        //_this.WithCommandSet("as-service", "Runs the utility in service mode", (c) => { });
        //_this.WithCommandSet("database", "Commands for interacting with the database.", (c) => {
        //    c.AddCommands<DatabaseCommands>();
        //});
        return _this;
    }    
    internal static GearsAppBuilder AddCoreServices(this GearsAppBuilder builder, Action<GearsAppBuilder>? customBuilder = null)
    {
        builder.Services.AddSingleton(typeof(IWorkerOptions), sp =>
        {
            return builder.GearsConfiguration.WorkerOptions;
        });
        builder.Services.AddTransient<IGearsContext, GearsContext>();
        builder.Services.AddSingleton(new CancellationTokenSource());
        builder.Services.AddSingleton(typeof(IPropertyCollection), sp =>
        {
            return builder.GearsConfiguration.Properties;
        });
        builder.Services.AddSingleton(typeof(IGearsConfiguration), sp =>
        {
            return builder.GearsConfiguration;
        });
        builder.SetupGlobalLogFactory()
            .UseCustomBuilder(customBuilder)
            .RegisterGearsDataSource(builder.GearsConfiguration.DatabaseSettings)
            .RegisterExternalDataSources(builder.GearsConfiguration.ExternalConnections); //TO DO: This aint right
        builder.Services.AddSingleton(typeof(DataSourceProviderResolver), sp =>
        {
            return new DataSourceProviderResolver(ApplicationContext.RegisteredTypes);
        });
        if (builder.RunAsService)
            builder.AddWorkerServices();
        else
            builder.AddCliServices();
        return builder;
    }
    internal static GearsAppBuilder AddCliServices(this GearsAppBuilder builder)
    {
        builder.AddGearsCommands();
        builder.Services.AddTransient<DatabaseCommands>();
        return builder;
    }
    
    internal static GearsAppBuilder UseCustomBuilder(this GearsAppBuilder builder, Action<GearsAppBuilder>? customBuilder = null)
    {
        if (customBuilder != null)
            customBuilder(builder);
        return builder;
    }
    internal static GearsAppBuilder SetupGlobalLogFactory(this GearsAppBuilder builder)
    {
        var logging = builder.Configuration.GetRequiredSection("Logging");
        var loglevel = logging.GetSection("LogLevel").GetValue<LogLevel>("Default");

        var logFactory = LoggerFactory.Create(b =>
        {
            if (Environment.UserInteractive)
                b.AddColorConsole();
            b.SetMinimumLevel(loglevel);
            if (builder.GearsConfiguration.FileLogging != null)
            {
                b.AddFile(builder.GearsConfiguration.FileLogging.LogPath, LogLevel.Trace);
            }
        });
        builder.Services.AddSingleton(logFactory);
        return builder;
    }
    internal static GearsAppBuilder AddWorkerServices(this GearsAppBuilder builder)
    {
        builder.Services.RegisterGearsWorkers();
        return builder;
    }
    internal static IServiceCollection RegisterGearsWorkers(this IServiceCollection services)
    {
        IGearsBase.GetTypesByInterface<IWorkerBase>()
            .ForEach(t =>
            {
                services.AddSingleton(typeof(IWorkerBase), t);
            });
        return services;
    }

    internal static IServiceCollection RegisterGearsServices(this IServiceCollection services)
    {
        IGearsBase.GetTypesByInterface<IDataServiceBase>()
            .ForEach(t =>
            {
                services.AddSingleton(typeof(IDataServiceBase), t);
            });
        return services;
    }
    internal static GearsAppBuilder RegisterExternalDataSources(this GearsAppBuilder _this, List<DatabaseSettings> settings)
    {
        foreach (var s in settings)
        {
            var type = IGearsBase.GetTypesByInterface<IDataSource>()
                .FirstOrDefault(d =>
                {
                    var v = d.DataSourceProviderType();
                    if (v.HasValue && v.Value == s.Provider)
                        return true;
                    else return false;
                });
            if (type == null || type.IsAbstract || type.IsInterface)
                continue;
            else
            {
                var interfaceType = type.RecordInterfaceType();
                if (interfaceType == null)
                    continue;
                else
                    _this.RegisterDataSource(interfaceType, s);
            }
        }
        return _this;
    }
    private static void CurrentDomain_AssemblyLoad(object? sender, AssemblyLoadEventArgs args)
    {
        var att = args.LoadedAssembly.GetCustomAttribute<GearsAssemblyAttribute>();
        if (att == null)
            return;
        //Don't have access to anything here, not sure what I can do
        var sourceTypes = args.LoadedAssembly.GetTypesByInterface<IDataSource>();
        foreach (var s in sourceTypes)
        {
            var provider = s.DataSourceProviderType();
            var recordType = s.RecordInterfaceType();
            if (provider.HasValue && recordType != null)
            {
                AssemblyLoader(provider.Value);
                var config = ITernaryData.GetDynamicConfiguraton(recordType, provider.Value);
                ApplicationContext.RegisteredTypes.TryAdd(config.DataSourceType, config);
            }
        }
    }

    internal static GearsAppBuilder RegisterGearsDataSource(this GearsAppBuilder _this, DatabaseSettings settings)
        => _this.RegisterDataSource(typeof(IGearsDbRecord), settings);

    public static GearsAppBuilder AddDataSource<TRecord>(this GearsAppBuilder _this, DatabaseSettings? settings = null)
        where TRecord : IRecord
        => _this.AddDataSource(typeof(TRecord), settings);
    public static GearsAppBuilder AddDataSource(this GearsAppBuilder _this, Type recordType, DatabaseSettings? settings = null)
    {
        if (settings == null)
            settings = _this.GearsConfiguration.DatabaseSettings;
        return _this.RegisterDataSource(recordType, settings);
    }
    internal static GearsAppBuilder RegisterDataSource(this GearsAppBuilder _this, Type recordType, DatabaseSettings settings)
    {
        AssemblyLoader(settings.Provider);  
        if (settings.Provider == DataSourceProvider.LiteDb)
        {
            _this.Services.UseLiteDbDataSource(recordType, settings, (DatabaseSettings s, LiteDbOptions o) =>
            {
                o.ConfigureMapper(m =>
                {
                    m.EnumAsInteger = true;
                    m.EmptyStringToNull = true;
                    m.IncludeFields = false;
                    m.IncludeNonPublic = false;
                    m.SerializeNullValues = false;
                });                
            });
        }
        else if(settings.Provider == DataSourceProvider.MongoDb)
        {
            _this.Services.UseMongoDbDataSource(recordType, settings, (DatabaseSettings s, DbContextOptionsBuilder o) =>
            {
                o.BuildMongoDbOptions(settings);
            });
        }
        else if (settings.Provider == DataSourceProvider.PgSql)
        {
            _this.Services.UsePgSqlDataSource(recordType, settings, (DatabaseSettings s, DbContextOptionsBuilder o) =>
            {
                o.BuildPgSqlOptions(settings);
            });
        }
        else if (settings.Provider == DataSourceProvider.MsSql)
        {
            _this.Services.UseMsSqlDataSource(recordType, settings, (DatabaseSettings s, DbContextOptionsBuilder o) =>
            {
                o.BuildMsSqlOptions(settings);
            });
        }
        else if (settings.Provider == DataSourceProvider.SqlLite)
        {
            _this.Services.UseSqlLiteDataSource(recordType, settings, (DatabaseSettings s, DbContextOptionsBuilder o) =>
            {
                o.BuildSqlLiteOptions(settings); 
            });
        }
        else if(settings.Provider == DataSourceProvider.Csv)
        {
            _this.Services.UseCsvDataSource(recordType, settings, (DatabaseSettings s, Csv.CsvOptions o) =>
            {
                o.HeaderMode = HeaderMode.HeaderPresent;
                o.RowsToSkip = 0;
                o.ReturnEmptyForMissingColumn = true;
                o.Separator = ',';
            });
        }
        var config = IGearsBase.GetDynamicConfiguraton(recordType, settings.Provider);
        ApplicationContext.RegisteredTypes.Add(recordType, config);
        return _this;
    }
    private static void AssemblyLoader(DataSourceProvider provider)
    {
        Assembly.GetAssembly(typeof(IGearsDbRecord));
        Assembly? assembly = null;
        if (provider == DataSourceProvider.LiteDb)
            assembly = Assembly.GetAssembly(typeof(LiteDbCore));
        else if (provider == DataSourceProvider.SqlLite)
            assembly = Assembly.GetAssembly(typeof(SqlLiteCore));
        else if (provider == DataSourceProvider.PgSql)
            assembly = Assembly.GetAssembly(typeof(PgSqlCore));
        else if (provider == DataSourceProvider.MsSql)
            assembly = Assembly.GetAssembly(typeof(MsSqlCore));
        else if (provider == DataSourceProvider.MySql)
            assembly = Assembly.GetAssembly(typeof(MySqlCore));
        else if (provider == DataSourceProvider.MongoDb)
            assembly = Assembly.GetAssembly(typeof(MongoDbCore));
        else if(provider == DataSourceProvider.Csv)
            assembly = Assembly.GetAssembly(typeof(CsvCore));
        else if (provider == DataSourceProvider.Spreadsheet)
            assembly = Assembly.GetAssembly(typeof(SpreadsheetCore));
    }
    public static DbContextOptionsBuilder SetupEFProvider(this DbContextOptionsBuilder options, DatabaseSettings settings)
        => settings.Provider switch
        { 
            DataSourceProvider.PgSql => options.BuildPgSqlOptions(settings),
            DataSourceProvider.MsSql => options.BuildMsSqlOptions(settings),
            DataSourceProvider.MongoDb => options.BuildMongoDbOptions(settings),
            DataSourceProvider.SqlLite => options.BuildSqlLiteOptions(settings),
            DataSourceProvider.MySql => options.BuildMySqlOptions(settings),
            _ => throw new NotImplementedException()
        };
    
    public static DbContextOptionsBuilder BuildMsSqlOptions(this DbContextOptionsBuilder options, DatabaseSettings settings)
    {
        var assembly = GetMigrationAssembly();
        options.UseSqlServer(settings.ConnectionString, sql =>
        {
            sql.MigrationsAssembly(assembly);
            sql.CommandTimeout(settings.ExecutionTimeout * 60);
            if (settings.RetryAttempts > 0)
                sql.EnableRetryOnFailure(settings.RetryAttempts);
            sql.MaxBatchSize(settings.MaxBatchSize);
        });

        return options;
    }
    internal static DbContextOptionsBuilder BuildPgSqlOptions(this DbContextOptionsBuilder options, DatabaseSettings settings)
    {
        var assembly = GetMigrationAssembly();
        options.UseNPgSql(settings.ConnectionString, pgs =>
        {
            pgs.MigrationsAssembly(assembly.FullName);
            pgs.CommandTimeout(settings.ExecutionTimeout * 60);
            if (settings.RetryAttempts > 0)
                pgs.EnableRetryOnFailure(settings.RetryAttempts);
            pgs.MaxBatchSize(settings.MaxBatchSize);
        });

        return options;
    }
    internal static DbContextOptionsBuilder BuildSqlLiteOptions(this DbContextOptionsBuilder options, DatabaseSettings settings)
    {
        var assembly = GetMigrationAssembly();
        options.UseSqlite(settings.ConnectionString, sql =>
        {
            sql.MigrationsAssembly(assembly.FullName);
            sql.CommandTimeout(settings.ExecutionTimeout * 60);
            sql.MaxBatchSize(settings.MaxBatchSize);
        });

        return options;
    }
    internal static DbContextOptionsBuilder BuildMySqlOptions(this DbContextOptionsBuilder options, DatabaseSettings settings)
    {
        var assembly = GetMigrationAssembly();
        options.UseMySql(settings.ConnectionString, sql =>
        {
            sql.MigrationsAssembly(assembly.FullName);
            sql.CommandTimeout(settings.ExecutionTimeout * 60);
            sql.MaxBatchSize(settings.MaxBatchSize);
        });

        return options;
    }
    internal static DbContextOptionsBuilder BuildMongoDbOptions(this DbContextOptionsBuilder options, DatabaseSettings settings)
    {
        ArgumentException.ThrowIfNullOrEmpty(settings.DatabaseName, nameof(settings.DatabaseName));
        var assembly = GetMigrationAssembly();
        options.UseMongoDB(settings.ConnectionString, settings.DatabaseName);

        return options;
    }
    private static Assembly GetMigrationAssembly()
    {
        Assembly? assembly = null;
        var list = AppDomain.CurrentDomain.GetAssemblies()
            .Where(a => a.GetCustomAttribute<GearsAssemblyAttribute>() != null).ToList();
        list.ForEach(a =>
        {
            var att = a.GetCustomAttribute<GearsAssemblyAttribute>();
            if (att.AssemblyType == GearsAssemblyType.Implementation)
            {
                assembly = a;
                return;
            }            
        });
        return assembly ?? Assembly.GetEntryAssembly();
    }    
}

