using CliWrap;
using Microsoft.CodeAnalysis;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.Metrics;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Ternary.Cmd.Builder;
using Ternary.Gears.CommandLine;
using Ternary.Gears.Configuration;

namespace Ternary.Gears.Worker;

public class GearsAppBuilder : IGearsAppBuilder
{
    private readonly List<CommandSet> _commandSets = [];
    internal readonly CmdAppBuilder _builder;
    private GearsApp _app;
    internal GearsAppBuilder(string[] args, Action<GearsAppBuilder>? customBuilder = null)
    {        
        RunAsProject = IsProject();
        if(RunAsProject && ProjectExecutable != null)
        {
            var task = Cli.Wrap(ProjectExecutable.FullName)
                .WithArguments(args)
                .WithWorkingDirectory(ProjectExecutable.Directory!.FullName)
                .WithValidation(CommandResultValidation.None)
                .WithStandardInputPipe(PipeSource.FromStream(Console.OpenStandardInput()))
                .WithStandardOutputPipe(PipeTarget.ToStream(Console.OpenStandardOutput()))
                .WithStandardErrorPipe(PipeTarget.ToStream(Console.OpenStandardError()))
                .ExecuteAsync();
            task.Task.Wait();
            System.Environment.Exit(0);
        }
        var arguments = IsService(args);
        _builder = this.CreateCmdAppBuilder(arguments);
        ConfigureGearsApp(customBuilder);        
    }
    public bool RunAsProject { get; protected set; }
    public bool RunAsService { get; protected set; }
    public FileInfo? ProjectExecutable { get; protected set; }
    public GearsConfiguration GearsConfiguration { get; protected set; }
    public IConfigurationManager Configuration => _builder.Configuration;
    public IHostEnvironment Environment => _builder.Environment;
    public ILoggingBuilder Logging => _builder.Logging;
    public IServiceCollection Services => _builder.Services;
    public IReadOnlyList<CommandSet> CommandSets => _commandSets;
    public GearsApp Build()
    {
        var host = _builder.Build();
        host.RegisterGearsCommands(CommandSets);
        var app = new GearsApp(host, this);
        app.RegisterCancelEvents();            
        return app;
    }
    public static GearsAppBuilder Create(string[] args, Action<GearsAppBuilder>? builderAction = null)
    {
        var b = new GearsAppBuilder(args);
        if (builderAction != null)
            builderAction(b);
        return b;
    }
    internal GearsAppBuilder ConfigureGearsApp(Action<GearsAppBuilder>? customBuilder = null)
    {
        Configuration
            .AddConfiguration(LoadInstanceConfig());
        GearsConfiguration = _builder.Configuration.GetSection("GearsConfiguration").Get<GearsConfiguration>()
            ?? throw new Exception("Could not load the Gears Configuration");
        this.AddCoreServices(customBuilder);
        return this;
    }
    internal IConfigurationRoot LoadInstanceConfig()
    {        
        return new ConfigurationBuilder()
        .SetBasePath(AppContext.BaseDirectory)
        .AddJsonFile("appsettings.json", optional: false, reloadOnChange: true)
        .Build();
    }
    public IGearsAppBuilder WithCommandSet(string name, string? description, Action<ICmdCommandsBuilder> action)
    {
        _commandSets.Add(new CommandSet
        {
            Name = name,
            Description = description,
            CommandBody = action
        });
        return this;
    }
    public IGearsAppBuilder WithCommandSet<T>(string name, string? description, Action<ICmdCommandsBuilder> action)
        where T : class, IGearsCommand
    {
        _builder.Services.AddTransient<T>();
        _commandSets.Add(new CommandSet<T>
        {
            Name = name,
            Description = description,
            CommandBody = action
        });
        return this;
    }
    private string[] IsService(string[] args)
    {
        var arguments = args.ToList();
        if (arguments.Any(a => a.Equals("as-service", StringComparison.CurrentCultureIgnoreCase)))
        {
            var arg = args.FirstOrDefault(a => a.Equals("as-service", StringComparison.CurrentCultureIgnoreCase));
            RunAsService = true;
            arguments.Remove(arg ?? "as-service");
        }
        return arguments.ToArray();
    }       
    private bool IsProject()
    {
        var dir = new DirectoryInfo(System.Environment.CurrentDirectory);
        var projFiles = dir.GetFiles("*.csproj", SearchOption.TopDirectoryOnly);
        if (projFiles.Count() > 0)
        {
            var file = projFiles.First();
            var executableName = Path.ChangeExtension(file.Name, "exe");
            var exeFile = dir.GetFiles(executableName, SearchOption.AllDirectories)
                .OrderByDescending(f => f.LastWriteTime)
                .FirstOrDefault();
            if (exeFile != null)
                ProjectExecutable = exeFile;
            return true;
        }
        else
            return false;
    }
}


