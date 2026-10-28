using Microsoft.Extensions.Configuration;
using System.ComponentModel;

namespace Ternary.Gears.Configuration;

public class WorkerOptions : IWorkerOptions
{
    [ConfigurationKeyName("DefaultBatchSize")]
    [DefaultValue(2000)]
    public int DefaultBatchSize { get; set; } = 2000;
    [ConfigurationKeyName("WorkerIntervalMinutes")]
    [DefaultValue(2)]
    public int WorkerInterval { get; set; } = 2;
    [ConfigurationKeyName("MaxLevelConcurrency")]
    [DefaultValue(4)]
    public int MaxLevelConcurrency { get; set; } = 4;
}
public interface IWorkerOptions
{
    int DefaultBatchSize { get; set; }
    int WorkerInterval { get; set; }
    int MaxLevelConcurrency { get; set; }
}
