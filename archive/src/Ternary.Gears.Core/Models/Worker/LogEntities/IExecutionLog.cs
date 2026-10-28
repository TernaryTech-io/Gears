namespace Ternary.Gears.Models;

public interface IExecutionLog : ILogRecord
{        
    string? Worker { get; set; }
    ProcessStatus Status { get; set; }
    DateTime Started { get; set; }
    DateTime? Finished { get; set; }
    TimeSpan Duration
    {
        get
        {
            if (Finished.HasValue)
                return Finished.Value - Started;
            else
                return TimeSpan.Zero;
        }
    }
    double DurationMinutes { get; set; }
}
