using Microsoft.Extensions.Logging;
using System.ComponentModel.DataAnnotations.Schema;
using System.Runtime.CompilerServices;
using Ternary.Data;
using Ternary.Gears.Worker;

namespace Ternary.Gears.Models;

[DbTable("ExecutionLogs", Schema = "gears")]
public class ExecutionLog : LogRecord, IExecutionLog
{
    public ExecutionLog() { }
    public ExecutionLog(IWorkerBase worker, string? message = null, Exception? exception = null,
        Guid? correlationId = null, LogLevel logLevel = LogLevel.Information,
        [CallerMemberName] string caller = "", [CallerLineNumber] int line = 0)
        : base(message ?? "Logging Execution", null,null, exception, correlationId, logLevel, caller, line)
    {
        Worker = worker.GetType().Name;
    }
    [DbColumn("worker")]
    public string? Worker { get; set; }
    [DbColumn("status")]
    public ProcessStatus Status { get; set; } = ProcessStatus.NotStarted;
    [DbColumn("start_time")]
    public DateTime Started { get; set; } = DateTime.Now;
    [DbColumn("finish_time")]
    public DateTime? Finished { get; set; }
    [NotMapped]
    public TimeSpan Duration
    {
        get
        {
            if (Finished.HasValue)
                return Finished.Value - Started;
            else
                return TimeSpan.Zero;
        }
    }
    [DbColumn("duration")]
    public double DurationMinutes { get; set; }
    public static ExecutionLog Init(IWorkerBase worker, Guid correlationId, [CallerMemberName] string caller = "", [CallerLineNumber] int line = 0)
    {
        return new ExecutionLog(worker, null, null, correlationId, LogLevel.Information, caller,line);
    }
    public ExecutionLog Success(string? message = null)
    {
        Message = string.Join(". ", [Message, message]);
        Status = ProcessStatus.Completed;
        return Complete();
    }
    public ExecutionLog Incomplete(Exception? ex, string? message = null)
    {
        Message = string.Join(". ", [Message, message]);
        Status = ProcessStatus.Incomplete;
        Exception = ex.Message + Environment.NewLine + ex.StackTrace;
        return Complete();
    }
    public ExecutionLog Error(Exception? ex, string? message = null)
    {
        Message = string.Join(". ", [Message, message]);
        Status = ProcessStatus.Error;
        Exception = ex.Message + Environment.NewLine + ex.StackTrace;
        return Complete();
    }
    public ExecutionLog Complete()
    {
        if (!Finished.HasValue)
        {
            Finished = DateTime.Now;
            DurationMinutes = Duration.TotalMinutes;
        }
        return this;
    }

}