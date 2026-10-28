using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Ternary.Cmd;
using Ternary.Gears;
using Ternary.Gears.Configuration;

[assembly: GearsAssembly(GearsAssemblyType.Worker)]

namespace Ternary.Gears.Worker;

public class GearsApp : IGearsApp
{
    private readonly ILogger<IGearsApp> _logger;
    private readonly IGearsConfiguration _configuraton;
    private readonly GearsAppBuilder _GearsAppBuilder;
    internal readonly CancellationTokenSource CancellationTokenSource;
    internal CmdApp Host { get; set; }
    internal GearsApp(CmdApp host, GearsAppBuilder builder)
    {
        Host = host;
        _GearsAppBuilder = builder;
        CancellationTokenSource = Services.GetRequiredService<CancellationTokenSource>();
        var logFactory = Services.GetRequiredService<ILoggerFactory>();
        _logger = logFactory.CreateLogger<GearsApp>();      
    }
    public void Run()
        => Host.Run();
    public Task RunAsync()
        => Host.RunAsync();
    public ILogger<IGearsApp> Logger => _logger;
    public IGearsConfiguration Configuation => _configuraton;
    public IServiceProvider Services => Host.Services;
    public void Dispose() => Host.Dispose();
    public void Stop()
        => CancellationTokenSource.Cancel();
    public Task StopAsync()
        => CancellationTokenSource.CancelAsync();
    internal async void ProcessExitHandler(object? sender, EventArgs e) => StopAsync().Wait();
    internal async void ConsoleCancelHandeler(object? sender, ConsoleCancelEventArgs e) => StopAsync().Wait();
}


