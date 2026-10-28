using Microsoft.Extensions.Configuration;
using System.Data;
using Ternary.Data;
using Ternary.Gears.Models;

namespace Ternary.Gears.Configuration;

public class GearsConfiguration : IGearsConfiguration
{
    private PropertyCollection _propertyCollection { get; set; }
    public DatabaseSettings DatabaseSettings { get; set; }
    public List<DatabaseSettings> ExternalConnections { get; set; } = [];
    public WorkerOptions WorkerOptions { get; set; }
    public FileLogging? FileLogging { get; set; }
    [ConfigurationKeyName("GlobalProperties")]
    internal Dictionary<string, object> GlobalProperties { get; set; } = [];
    public PropertyCollection Properties
    {
        get
        {
            if (_propertyCollection == null)
                CreatePropertyCollection();
            return _propertyCollection;
        }
    }
    public List<WorkStep> WorkSteps { get; set; } = [];
    IList<DatabaseSettings> IGearsConfiguration.ExternalConnections => ExternalConnections.Cast<DatabaseSettings>().ToList();
    IFileLogging? IGearsConfiguration.FileLogging => FileLogging;
    IWorkerOptions IGearsConfiguration.WorkerOptions => WorkerOptions;
    IList<IWorkStep> IGearsConfiguration.WorkSteps => WorkSteps.Cast<IWorkStep>().ToList();
    IPropertyCollection IGearsConfiguration.Properties => Properties;
    private void CreatePropertyCollection()
        => _propertyCollection = new PropertyCollection(WorkerOptions.MaxLevelConcurrency).WithProperties(GlobalProperties);

}
public interface IGearsConfiguration
{
    DatabaseSettings DatabaseSettings { get; }
    IList<DatabaseSettings> ExternalConnections { get; }
    IPropertyCollection Properties { get; }
    IFileLogging? FileLogging { get; }
    IWorkerOptions WorkerOptions { get; }
    IList<IWorkStep> WorkSteps { get; }
}
