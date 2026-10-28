using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Text;

namespace Ternary.Gears;

public class WorkResult
{
    private DateTime _startTime;
    private DateTime _endTime;
    private WorkActionStatus _status;
    public DateTime StartTime { get => _startTime; }
    public DateTime EndTime { get => _endTime; }
    public TimeSpan DurationsMs { get => EndTime - StartTime; }
    public WorkActionStatus Status { get => _status; }
    protected WorkResult()
    {
        _status= WorkActionStatus.New;        
    }
    public static WorkResult Create()
        => new WorkResult();
    public void Start()
    {
        _startTime = DateTime.UtcNow;
        _status = WorkActionStatus.Running;
    }
    public void Stop(WorkActionStatus status)
    {
        _status = status;
        _endTime = DateTime.UtcNow;
    }
}
