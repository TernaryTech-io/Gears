using System.ComponentModel.DataAnnotations.Schema;
using Ternary.Data;

namespace Ternary.Gears.Models;

public abstract class WorkRecord : RecordBase, IWorkRecord, IRecord
{    
    public ProcessStatus Status { get; set; }
    public DateTime? ExecutionStart { get; set; }
    public DateTime? ExecutionEnd { get; set; }
    public double Duration { get; set; }
    [DbColumn(TypeName = "text")]
    public string? ExceptionMessage { get; set; }
    [DbColumn(TypeName = "text")]
    public string? ExceptionStack { get; set; }    
}
public interface IWorkRecord : IGearsDbRecord
{
    ProcessStatus Status { get; set; }
    DateTime? ExecutionStart { get; set; }
    DateTime? ExecutionEnd { get; set; }
    double Duration { get; set; }
    string? ExceptionMessage { get; set; }
    string? ExceptionStack { get; set; }
}
