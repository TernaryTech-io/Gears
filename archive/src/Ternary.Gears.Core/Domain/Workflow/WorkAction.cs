namespace Ternary.Gears;

public class WorkAction : IWorkAction
{
    internal WorkAction(string name, Action<IWorkAction, IGearsContext, CancellationToken> action)
    {
        Name = name;
        Work = action;
        _workResult = WorkResult.Create();
    }
    private WorkResult _workResult;
    public string Name { get; set; }
    public string? Message { get; set; }
    public WorkResult WorkResult { get; }    
    public WorkActionStatus Status { get => WorkResult.Status;  }
    public bool IsSuccessful { get => Status == WorkActionStatus.Success; }
    public bool IsCompleted { get => Status != WorkActionStatus.New || Status != WorkActionStatus.Running; }
    public bool IsFaulted { get => Status == WorkActionStatus.Faulted; }
    public Exception? Exception { get; set; }
    public virtual object? Result { get; set; }
    public Action<IWorkAction, IGearsContext, CancellationToken> Work { get; set; }
    public virtual IWorkAction Start()
    {
        
        return this;
    }
    public IWorkAction Success(string? message = null)
    {
        Message = message;
        _workResult.Stop(WorkActionStatus.Success);
        return Complete();
    }
    public IWorkAction Fail(string? message = null, Exception? ex = null)
    {
        Message = message;
        _workResult.Stop(WorkActionStatus.Failed);
        Exception = ex;
        return Complete();
    }
    internal IWorkAction Faulted(Exception ex)
    {
        Exception = ex;
        _workResult.Stop(WorkActionStatus.Faulted);
        return this;
    }
    internal IWorkAction Complete()
    {        
        return this;
    }
    public virtual T? GetResult<T>()
        => (T?)Result;
    public static IWorkAction Create(string name, Action<IWorkAction, IGearsContext, CancellationToken> action)
        => new WorkAction(name, action);
}

public interface IWorkAction
{
    string Name { get; set; }
    string? Message { get; set; }
    WorkActionStatus Status { get; }
    bool IsSuccessful { get; }
    bool IsCompleted { get; }
    bool IsFaulted { get; }
    Exception? Exception { get; set; }
    object? Result { get; set; }
    IWorkAction Start();
    IWorkAction Success(string? message = null);
    IWorkAction Fail(string? message = null, Exception? ex = null);
    T? GetResult<T>();
    Action<IWorkAction, IGearsContext, CancellationToken> Work { get; set; }
}
public enum WorkActionStatus
{
    New,
    Running,
    Completed,
    Success,
    Incomplete,
    Failed,
    Faulted
}