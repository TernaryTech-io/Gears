using Microsoft.Extensions.Logging;
using Ternary.Data;

namespace Ternary.Gears.Models;

public interface ILogRecord : IGearsDbRecord
{    
    LogLevel LogLevel { get; set; }
    string? RecordType { get; set; }
    Key? RecordId { get; set; }
    string? CallingMember { get; set; }
    int CallingLine { get; set; }    
    string? Message { get; set; }
    string? Exception { get; set; }
    Guid? CorrelationId { get; set; }
}
