using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Ternary.Cmd.Builder;
using Ternary.Gears.CommandLine;
using Ternary.Gears.Configuration;

namespace Ternary.Gears.Worker;

public interface IGearsWorker 
{
    ILogger<IGearsWorker> Logger { get; }
    IGearsConfiguration Configuation { get; }
}

public interface IGearsWorkerBuilder 
{
    IReadOnlyList<CommandSet> CommandSets { get; }
    bool RunAsProject { get; }
    bool RunAsService { get; }
    IConfigurationManager Configuration { get; }
    IHostEnvironment Environment { get; }
    ILoggingBuilder Logging { get; }
    IServiceCollection Services { get; }
    IGearsWorkerBuilder WithCommandSet<T>(string name, string? description, Action<ICmdCommandsBuilder> action)
        where T : class, IGearsCommand;
    IGearsWorkerBuilder WithCommandSet(string name, string? description, Action<ICmdCommandsBuilder> action);
}

public class CommandSet<T> : CommandSet
    where T : class, IGearsCommand
{
    
}
public class CommandSet
{
    public string Name { get; set; }
    public string? Description { get; set; }
    public Action<ICmdCommandsBuilder> CommandBody { get; set; }
}