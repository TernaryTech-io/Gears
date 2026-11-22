// Only ModelLibrary from the models: importing their namespace would let a model's name (Task, say) clash with a framework type.
using ModelLibrary = GearsApp.Models.ModelLibrary;
using Ternary.Data;
using Ternary.Data.GearsProvider;
using Ternary.Gears.Pipelines;

namespace GearsApp.Worker;

/// <summary>
/// The work tables' record interface: their own tables in the project database, apart from the
/// model library's categories (their migrations never touch them). Ternary.Data finds an
/// interface's data source only in its own assembly, so the records, and their data source in
/// <c>GearsWork.Data.cs</c>, live here.
/// </summary>
/// <remarks>Gears owns this file: it's brought up to the current template when the model is saved.</remarks>
public interface IGearsWorkRecord : IRecord;

/// <summary>A run of a pipeline.</summary>
[DbTable("gears_work_run")]
public class GearsWorkRun : WorkRunRecord, IGearsWorkRecord;

/// <summary>A work item: a record at a node.</summary>
[DbTable("gears_work_item")]
public class GearsWorkItem : WorkItemRecord, IGearsWorkRecord;

/// <summary>A work item's state, stored as what its node changed.</summary>
[DbTable("gears_work_state")]
public class GearsWorkState : WorkStateRecord, IGearsWorkRecord;

/// <summary>A link from a source record to the record made from it.</summary>
[DbTable("gears_work_lineage")]
public class GearsWorkLineage : WorkLineageRecord, IGearsWorkRecord;

/// <summary>A worker's count of a field's results.</summary>
[DbTable("gears_work_count")]
public class GearsWorkCount : WorkCountRecord, IGearsWorkRecord;

/// <summary>A worker's registration and heartbeat.</summary>
[DbTable("gears_work_host")]
public class GearsWorkHost : WorkHostRecord, IGearsWorkRecord;

/// <summary>A worker's count of a profile measure (Analyze's).</summary>
[DbTable("gears_work_profile")]
public class GearsWorkProfile : WorkProfileRecord, IGearsWorkRecord;

/// <summary>One of the environment's Workers: a Worker started with --worker-id reads it.</summary>
[DbTable("gears_work_worker")]
public class GearsWorkWorker : WorkWorkerRecord, IGearsWorkRecord;

/// <summary>Registers the work queue on the project database.</summary>
public static class GearsWork
{
    /// <summary>
    /// The work tables' data source (the project database, in large batches and with time for
    /// a large save) and the pipeline store on it.
    /// </summary>
    public static IServiceCollection AddGearsWork(this IServiceCollection services, IConfiguration configuration)
    {
        var settings = DependenctInjectionExtentions.ReadSettings(configuration, ModelLibrary.DatabaseName);
        settings.Protection.NeverDeleteDatabase = true;
        // The work tables are made by WorkTables, never by the project's migrations.
        settings.Migrations.Enabled = false;
        settings.MaxBatchSize = Math.Max(settings.MaxBatchSize, 1000);
        settings.ExecutionTimeout = Math.Max(settings.ExecutionTimeout, 300);
        services.UseGearsProviderDataSource(typeof(IGearsWorkRecord), settings);
        return services.AddPipelineStore<GearsWorkRun, GearsWorkItem, GearsWorkState, GearsWorkLineage, GearsWorkCount, GearsWorkHost, GearsWorkProfile, GearsWorkWorker>(
            typeof(IGearsWorkRecord), DataSourceProvider.GearsProvider);
    }
}
