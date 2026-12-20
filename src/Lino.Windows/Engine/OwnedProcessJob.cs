using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

[assembly: InternalsVisibleTo("Lino.Engine.WindowsSmoke")]

namespace Lino.Windows.Engine;

// Owns one unnamed Job. This type does not launch processes or accept a PID,
// path, config or endpoint. Callers must pass only their own freshly started
// child, before making any configuration available to it.
internal sealed class OwnedProcessJob : IDisposable
{
    private readonly SafeFileHandle _job;
    private bool _enrolled;

    private OwnedProcessJob(SafeFileHandle job) => _job=job;

    internal void EnrollChild(Process child)
    {
        if(_enrolled) throw new InvalidOperationException("This Job already owns a child.");
        if(!AssignProcessToJobObject(_job,child.SafeHandle))
            throw new Win32Exception(Marshal.GetLastWin32Error(),
                "Could not enroll the owned child in its Windows Job; this host may restrict nested Jobs.");
        _enrolled=true;
    }

    public void Dispose() => _job.Dispose();

    internal static OwnedProcessJob Create()
    {
        var job=CreateJobObjectW(IntPtr.Zero,null);
        if(job.IsInvalid)
        {
            int error=Marshal.GetLastWin32Error();
            job.Dispose();
            throw new Win32Exception(error,"Could not create the owned process Job.");
        }
        var limits=new JobExtendedLimits { Basic=new JobBasicLimits { Flags=0x2000 } }; // KILL_ON_JOB_CLOSE
        if(SetInformationJobObject(job,9,ref limits,(uint)Marshal.SizeOf<JobExtendedLimits>())) return new OwnedProcessJob(job);
        int setError=Marshal.GetLastWin32Error();
        job.Dispose();
        throw new Win32Exception(setError,"Could not configure kill-on-close for the owned process Job.");
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct JobBasicLimits
    {
        public long ProcessTime, JobTime;
        public uint Flags;
        public nuint MinimumWorkingSet, MaximumWorkingSet;
        public uint ActiveProcessLimit;
        public nuint Affinity;
        public uint PriorityClass, SchedulingClass;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct JobExtendedLimits
    {
        public JobBasicLimits Basic;
        public ulong ReadOperations, WriteOperations, OtherOperations, ReadBytes, WriteBytes, OtherBytes;
        public nuint ProcessMemory, JobMemory, PeakProcessMemory, PeakJobMemory;
    }

    [DllImport("kernel32.dll",ExactSpelling=true,CharSet=CharSet.Unicode,SetLastError=true)]
    private static extern SafeFileHandle CreateJobObjectW(IntPtr attributes,string? name);

    [DllImport("kernel32.dll",ExactSpelling=true,SetLastError=true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetInformationJobObject(SafeFileHandle job,int infoClass,ref JobExtendedLimits limits,uint length);

    [DllImport("kernel32.dll",ExactSpelling=true,SetLastError=true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool AssignProcessToJobObject(SafeFileHandle job,SafeProcessHandle process);
}
