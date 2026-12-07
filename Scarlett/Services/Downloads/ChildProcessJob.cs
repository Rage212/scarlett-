using System;
using System.Diagnostics;
using System.Runtime.InteropServices;

namespace Scarlett.Services.Downloads
{
    /// <summary>
    /// A Windows job object that ends its processes when Scarlett ends, however it ends (closed, crashed, killed): the
    /// handle is never closed by Scarlett, so Windows closes it with the process and kill-on-job-close does the rest.
    /// Only helper processes are put in it, one by one (legendary); their children and worker pools inherit the job.
    /// Scarlett itself, the power button daemon, games, Steam and explorer are never in it. The handle isn't
    /// inheritable, so no child can keep the job alive.
    /// </summary>
    internal static class ChildProcessJob
    {
        private static readonly object Gate = new();
        private static IntPtr _job;
        private static bool _failed;

        /// <summary>Put a process Scarlett just started in the job. Logs and carries on when that isn't possible.</summary>
        public static void Add(Process process, string what)
        {
            try
            {
                var job = Job();
                if (job == IntPtr.Zero) return;
                if (!AssignProcessToJobObject(job, process.Handle))
                    DebugLogger.Log($"[Jobs] {what} ({process.Id}) not tied to Scarlett: error {Marshal.GetLastWin32Error()}");
            }
            catch (Exception ex) { DebugLogger.Log($"[Jobs] {what} not tied to Scarlett: {ex.Message}"); }
        }

        private static IntPtr Job()
        {
            lock (Gate)
            {
                if (_job != IntPtr.Zero || _failed) return _job;
                var job = CreateJobObject(IntPtr.Zero, null); // no security attributes: the handle isn't inheritable
                if (job == IntPtr.Zero)
                {
                    _failed = true;
                    DebugLogger.Log($"[Jobs] couldn't create the job object: error {Marshal.GetLastWin32Error()}");
                    return IntPtr.Zero;
                }
                var info = new JOBOBJECT_EXTENDED_LIMIT_INFORMATION();
                info.BasicLimitInformation.LimitFlags = 0x2000; // JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE
                if (!SetInformationJobObject(job, 9 /*JobObjectExtendedLimitInformation*/, ref info, (uint)Marshal.SizeOf<JOBOBJECT_EXTENDED_LIMIT_INFORMATION>()))
                {
                    _failed = true;
                    DebugLogger.Log($"[Jobs] couldn't set kill-on-close: error {Marshal.GetLastWin32Error()}");
                    CloseHandle(job);
                    return IntPtr.Zero;
                }
                return _job = job;
            }
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct JOBOBJECT_BASIC_LIMIT_INFORMATION
        {
            public long PerProcessUserTimeLimit, PerJobUserTimeLimit;
            public uint LimitFlags;
            public UIntPtr MinimumWorkingSetSize, MaximumWorkingSetSize;
            public uint ActiveProcessLimit;
            public UIntPtr Affinity;
            public uint PriorityClass, SchedulingClass;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct IO_COUNTERS { public ulong ReadOperationCount, WriteOperationCount, OtherOperationCount, ReadTransferCount, WriteTransferCount, OtherTransferCount; }

        [StructLayout(LayoutKind.Sequential)]
        private struct JOBOBJECT_EXTENDED_LIMIT_INFORMATION
        {
            public JOBOBJECT_BASIC_LIMIT_INFORMATION BasicLimitInformation;
            public IO_COUNTERS IoInfo;
            public UIntPtr ProcessMemoryLimit, JobMemoryLimit, PeakProcessMemoryUsed, PeakJobMemoryUsed;
        }

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)] private static extern IntPtr CreateJobObject(IntPtr attributes, string? name);
        [DllImport("kernel32.dll", SetLastError = true)] private static extern bool SetInformationJobObject(IntPtr job, int infoClass, ref JOBOBJECT_EXTENDED_LIMIT_INFORMATION info, uint length);
        [DllImport("kernel32.dll", SetLastError = true)] private static extern bool AssignProcessToJobObject(IntPtr job, IntPtr process);
        [DllImport("kernel32.dll")] private static extern bool CloseHandle(IntPtr handle);
    }
}
