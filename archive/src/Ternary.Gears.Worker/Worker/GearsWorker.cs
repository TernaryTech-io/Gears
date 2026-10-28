using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Ternary.Cmd;
using Ternary.Gears;
using Ternary.Gears.Configuration;

[assembly: GearsAssembly(GearsAssemblyType.Worker)]

namespace Ternary.Gears.Worker;

public class GearsWorker : IGearsWorker
{
    private readonly ILogger<IGearsWorker> _logger;
    private readonly IGearsConfiguration _configuraton;
    private readonly GearsAppBuilder _GearsWorkerBuilder;
    internal readonly CancellationTokenSource CancellationTokenSource;
    internal CmdApp Host { get; set; }
    internal GearsWorker(CmdApp host, GearsAppBuilder builder)
    {
        Host = host;
        _GearsWorkerBuilder = builder;
        CancellationTokenSource = Services.GetRequiredService<CancellationTokenSource>();
        var logFactory = Services.GetRequiredService<ILoggerFactory>();
        _logger = logFactory.CreateLogger<GearsWorker>();      
    }
    public void Run()
        => Host.Run();
    public Task RunAsync()
        => Host.RunAsync();
    public ILogger<IGearsWorker> Logger => _logger;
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


