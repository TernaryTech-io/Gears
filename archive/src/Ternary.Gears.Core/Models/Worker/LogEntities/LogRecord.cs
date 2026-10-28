using Microsoft.Extensions.Logging;
using System.Runtime.CompilerServices;
using Ternary.Data;

namespace Ternary.Gears.Models;

public abstract class LogRecord : RecordBase, ILogRecord
{
    public LogRecord() { }
    public LogRecord(string message, string? recordType, Key? recordId = null, Exception? exception = null,
        Guid? correlationId = null, LogLevel logLevel = LogLevel.Information,         
        [CallerMemberName] string caller = "", [CallerLineNumber] int line = 0)
    {
        Message = message;
        RecordType = recordType;
        RecordId = recordId;
        if(exception  != null)
            Exception = exception.Message + Environment.NewLine + exception.StackTrace;
        CorrelationId = correlationId;       
        LogLevel = logLevel;
        CallingMember = caller;
        CallingLine = line;
    }
    [DbColumn("log_level")]
    [DbHasConversion<string>()]
    public LogLevel LogLevel { get; set; }
    [DbIndex(GroupId = 0)]
    [DbColumn("record_type")]
    public string? RecordType { get; set; }
    [DbIndex(GroupId = 0)]
    [DbColumn("record_id")]
    [DbHasConversion<byte[]>(ValueConverterType = typeof(KeyByteConverter))]
    public Key? RecordId { get; set; }
    [DbColumn("calling_member")]
    public string? CallingMember { get; set; }
    [DbColumn("calling_long")]
    public int CallingLine { get; set; }
    [DbColumn("message")]
    public string? Message { get; set; }
    [DbColumn("exception")]
    public string? Exception { get; set; }
    [DbIndex]
    [DbColumn("correlation_id")]
    public Guid? CorrelationId { get; set; }
}
