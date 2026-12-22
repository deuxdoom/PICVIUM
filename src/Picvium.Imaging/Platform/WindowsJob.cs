using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace Picvium.Imaging.Platform;

/// <summary>
/// A Windows job for one helper process (GPR worker D-064, AI upscale engine D-075): per-process memory (commit) limit,
/// no child processes, no UI access, no error dialogs on unhandled exceptions, and the process is killed when the job
/// closes, also when Picvium itself ends.
/// </summary>
internal sealed class WindowsJob : IDisposable
{
    private readonly SafeJobHandle _handle;

    private WindowsJob(SafeJobHandle handle) => _handle = handle;

    /// <exception cref="Win32Exception">The job could not be created or limited.</exception>
    internal static WindowsJob Create(long memoryLimit)
    {
        var job = CreateJobObjectW(0, null);
        if (job.IsInvalid) throw new Win32Exception(Marshal.GetLastPInvokeError());
        try
        {
            var limits = new ExtendedLimitInformation
            {
                Basic = new BasicLimitInformation
                {
                    LimitFlags = LimitProcessMemory | LimitActiveProcess | LimitDieOnUnhandledException | LimitKillOnJobClose,
                    ActiveProcessLimit = 1,
                },
                ProcessMemoryLimit = (nuint)memoryLimit,
            };
            var ui = new UiRestrictions { Class = UiLimitAll };
            if (!SetInformationJobObject(job, ExtendedLimitInformationClass, ref limits, Marshal.SizeOf<ExtendedLimitInformation>())
                || !SetInformationJobObject(job, UiRestrictionsClass, ref ui, Marshal.SizeOf<UiRestrictions>()))
                throw new Win32Exception(Marshal.GetLastPInvokeError());
            return new WindowsJob(job);
        }
        catch { job.Dispose(); throw; }
    }

    /// <exception cref="Win32Exception">The process could not be placed in the job.</exception>
    internal void Assign(Process process)
    {
        if (!AssignProcessToJobObject(_handle, process.SafeHandle)) throw new Win32Exception(Marshal.GetLastPInvokeError());
    }

    /// <summary>The highest commit any process of the job reached, or null if the job could not be queried.</summary>
    internal long? PeakProcessMemory
    {
        get
        {
            var information = new ExtendedLimitInformation();
            return QueryInformationJobObject(_handle, ExtendedLimitInformationClass, ref information,
                Marshal.SizeOf<ExtendedLimitInformation>(), out _) ? (long)information.PeakProcessMemoryUsed : null;
        }
    }

    /// <summary>True when the peak commit came within 16 MiB of the limit: the usual sign of a stop by the limit.</summary>
    internal bool ReachedMemoryLimit(long memoryLimit) => PeakProcessMemory >= memoryLimit - (16L << 20);

    public void Dispose() => _handle.Dispose();

    private const int UiRestrictionsClass = 4, ExtendedLimitInformationClass = 9;
    private const uint LimitActiveProcess = 0x8, LimitProcessMemory = 0x100, LimitDieOnUnhandledException = 0x400,
        LimitKillOnJobClose = 0x2000, UiLimitAll = 0xFF;

    [StructLayout(LayoutKind.Sequential)]
    private struct BasicLimitInformation
    {
        public long PerProcessUserTimeLimit, PerJobUserTimeLimit;
        public uint LimitFlags;
        public nuint MinimumWorkingSetSize, MaximumWorkingSetSize;
        public uint ActiveProcessLimit;
        public nuint Affinity;
        public uint PriorityClass, SchedulingClass;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ExtendedLimitInformation
    {
        public BasicLimitInformation Basic;
        public ulong ReadOperationCount, WriteOperationCount, OtherOperationCount, ReadTransferCount, WriteTransferCount, OtherTransferCount;
        public nuint ProcessMemoryLimit, JobMemoryLimit, PeakProcessMemoryUsed, PeakJobMemoryUsed;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct UiRestrictions { public uint Class; }

    private sealed class SafeJobHandle() : SafeHandleZeroOrMinusOneIsInvalid(true)
    {
        protected override bool ReleaseHandle() => CloseHandle(handle);
    }

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern SafeJobHandle CreateJobObjectW(nint attributes, string? name);
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool SetInformationJobObject(SafeJobHandle job, int infoClass, ref ExtendedLimitInformation info, int length);
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool SetInformationJobObject(SafeJobHandle job, int infoClass, ref UiRestrictions info, int length);
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool QueryInformationJobObject(SafeJobHandle job, int infoClass, ref ExtendedLimitInformation info, int length, out int returned);
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool AssignProcessToJobObject(SafeJobHandle job, SafeProcessHandle process);
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool CloseHandle(nint handle);
}
