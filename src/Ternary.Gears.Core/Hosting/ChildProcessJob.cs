using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace Ternary.Gears.Hosting;

/// <summary>
/// A Windows job object that ends its processes when it's closed (<c>KILL_ON_JOB_CLOSE</c>). Gears
/// keeps one open for its whole life (<see cref="Shared"/>) and puts every app it starts in it, so
/// Windows ends the apps when Gears' process ends, however it ends (a crash, Task Manager, a
/// debugger stopped). Processes the apps start are in it too. Elsewhere it does nothing:
/// <see cref="AppProcessRecord"/> ends leftovers when Gears starts again.
/// </summary>
internal sealed class ChildProcessJob : IDisposable
{
    private const int JobObjectExtendedLimitInformation = 9;
    private const uint JobObjectLimitKillOnJobClose = 0x2000;

    private static readonly Lazy<ChildProcessJob> SharedJob = new(() => new ChildProcessJob());

    private readonly SafeFileHandle? _handle;

    /// <summary>The job Gears' apps run in. Never closed: Windows closes it when Gears' process ends.</summary>
    public static ChildProcessJob Shared => SharedJob.Value;

    /// <summary>Creates a job; on other systems (or if Windows refuses), one that does nothing.</summary>
    public ChildProcessJob()
    {
        if (!OperatingSystem.IsWindows())
            return;
        var handle = CreateJobObject(IntPtr.Zero, null);
        if (handle.IsInvalid)
        {
            Problem = new Win32Exception(Marshal.GetLastWin32Error()).Message;
            handle.Dispose();
            return;
        }
        var info = new JobObjectExtendedLimit { BasicLimitInformation = new JobObjectBasicLimit { LimitFlags = JobObjectLimitKillOnJobClose } };
        var size = Marshal.SizeOf<JobObjectExtendedLimit>();
        var memory = Marshal.AllocHGlobal(size);
        try
        {
            Marshal.StructureToPtr(info, memory, false);
            if (!SetInformationJobObject(handle, JobObjectExtendedLimitInformation, memory, (uint)size))
            {
                Problem = new Win32Exception(Marshal.GetLastWin32Error()).Message;
                handle.Dispose();
                return;
            }
        }
        finally
        {
            Marshal.FreeHGlobal(memory);
        }
        _handle = handle;
    }

    /// <summary>Whether processes added are ended with the job.</summary>
    public bool Active => _handle is { IsInvalid: false, IsClosed: false };

    /// <summary>Why Windows couldn't make the job, if it couldn't.</summary>
    public string? Problem { get; private set; }

    /// <summary>
    /// Puts a started process in the job. Returns why it couldn't, or <see langword="null"/>
    /// (also when there's no job to put it in).
    /// </summary>
    public string? Add(Process process)
    {
        if (!Active)
            return Problem;
        try
        {
            return AssignProcessToJobObject(_handle!, process.Handle) ? null : new Win32Exception(Marshal.GetLastWin32Error()).Message;
        }
        catch (InvalidOperationException)
        {
            return "The process had already exited.";
        }
    }

    /// <summary>Closes the job, which ends its processes.</summary>
    public void Dispose() => _handle?.Dispose();

    [StructLayout(LayoutKind.Sequential)]
    private struct JobObjectBasicLimit
    {
        public long PerProcessUserTimeLimit;
        public long PerJobUserTimeLimit;
        public uint LimitFlags;
        public UIntPtr MinimumWorkingSetSize;
        public UIntPtr MaximumWorkingSetSize;
        public uint ActiveProcessLimit;
        public UIntPtr Affinity;
        public uint PriorityClass;
        public uint SchedulingClass;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct IoCounters
    {
        public ulong ReadOperationCount;
        public ulong WriteOperationCount;
        public ulong OtherOperationCount;
        public ulong ReadTransferCount;
        public ulong WriteTransferCount;
        public ulong OtherTransferCount;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct JobObjectExtendedLimit
    {
        public JobObjectBasicLimit BasicLimitInformation;
        public IoCounters IoInfo;
        public UIntPtr ProcessMemoryLimit;
        public UIntPtr JobMemoryLimit;
        public UIntPtr PeakProcessMemoryUsed;
        public UIntPtr PeakJobMemoryUsed;
    }

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern SafeFileHandle CreateJobObject(IntPtr attributes, string? name);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetInformationJobObject(SafeFileHandle job, int infoClass, IntPtr info, uint length);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool AssignProcessToJobObject(SafeFileHandle job, IntPtr process);
}
