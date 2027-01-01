using System;
using System.Runtime.InteropServices;

namespace MermaidDiagramApp.Services
{
    /// <summary>
    /// Windows Job Object for one sidecar (spec §3.7.1): created with
    /// <c>JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE | JOB_OBJECT_LIMIT_DIE_ON_UNHANDLED_EXCEPTION |
    /// JOB_OBJECT_LIMIT_PROCESS_MEMORY</c> (1 GB default) and no active-process limit, so children are
    /// allowed but die with the job. The app holds the handle; closing it (dispose, or the app
    /// crashing) kills every process in the job. P/Invoke only (no WinRT); on other platforms
    /// <see cref="TryCreate"/> returns null and the host falls back to
    /// <c>Kill(entireProcessTree: true)</c>.
    /// </summary>
    public sealed class SidecarJobObject : IDisposable
    {
        public const long DefaultProcessMemoryLimitBytes = 1L * 1024 * 1024 * 1024;

        internal const uint JOB_OBJECT_LIMIT_PROCESS_MEMORY = 0x00000100;
        internal const uint JOB_OBJECT_LIMIT_DIE_ON_UNHANDLED_EXCEPTION = 0x00000400;
        internal const uint JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE = 0x00002000;
        private const int JobObjectExtendedLimitInformation = 9;

        /// <summary>The limit flags every sidecar job is created with.</summary>
        public const uint LimitFlags = JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE | JOB_OBJECT_LIMIT_DIE_ON_UNHANDLED_EXCEPTION | JOB_OBJECT_LIMIT_PROCESS_MEMORY;

        private IntPtr _handle;

        private SidecarJobObject(IntPtr handle)
        {
            _handle = handle;
        }

        public bool IsClosed => _handle == IntPtr.Zero;

        /// <summary>
        /// Creates and configures a job, or returns null off Windows or when any native call fails
        /// (never throws).
        /// </summary>
        public static SidecarJobObject? TryCreate(long processMemoryLimitBytes = DefaultProcessMemoryLimitBytes)
        {
            if (!OperatingSystem.IsWindowsVersionAtLeast(6, 2)) return null;
            try
            {
                var handle = CreateJobObjectW(IntPtr.Zero, null);
                if (handle == IntPtr.Zero) return null;

                var info = new JOBOBJECT_EXTENDED_LIMIT_INFORMATION();
                info.BasicLimitInformation.LimitFlags = LimitFlags;
                info.ProcessMemoryLimit = (UIntPtr)(ulong)System.Math.Max(64L * 1024 * 1024, processMemoryLimitBytes);

                var size = Marshal.SizeOf<JOBOBJECT_EXTENDED_LIMIT_INFORMATION>();
                var buffer = Marshal.AllocHGlobal(size);
                try
                {
                    Marshal.StructureToPtr(info, buffer, false);
                    if (!SetInformationJobObject(handle, JobObjectExtendedLimitInformation, buffer, (uint)size))
                    {
                        CloseHandle(handle);
                        return null;
                    }
                }
                finally
                {
                    Marshal.FreeHGlobal(buffer);
                }
                return new SidecarJobObject(handle);
            }
            catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException or MarshalDirectiveException)
            {
                return null;
            }
        }

        /// <summary>Assigns a started process (by handle) to the job. False when closed or the call fails.</summary>
        public bool TryAssign(IntPtr processHandle)
        {
            if (_handle == IntPtr.Zero || processHandle == IntPtr.Zero || !OperatingSystem.IsWindows()) return false;
            try
            {
                return AssignProcessToJobObject(_handle, processHandle);
            }
            catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException)
            {
                return false;
            }
        }

        /// <summary>Closes the job handle, which kills every process still in the job.</summary>
        public void Dispose()
        {
            var handle = _handle;
            _handle = IntPtr.Zero;
            if (handle == IntPtr.Zero || !OperatingSystem.IsWindows()) return;
            try
            {
                CloseHandle(handle);
            }
            catch (Exception)
            {
                // Best effort at shutdown
            }
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct JOBOBJECT_BASIC_LIMIT_INFORMATION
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
        private struct IO_COUNTERS
        {
            public ulong ReadOperationCount;
            public ulong WriteOperationCount;
            public ulong OtherOperationCount;
            public ulong ReadTransferCount;
            public ulong WriteTransferCount;
            public ulong OtherTransferCount;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct JOBOBJECT_EXTENDED_LIMIT_INFORMATION
        {
            public JOBOBJECT_BASIC_LIMIT_INFORMATION BasicLimitInformation;
            public IO_COUNTERS IoInfo;
            public UIntPtr ProcessMemoryLimit;
            public UIntPtr JobMemoryLimit;
            public UIntPtr PeakProcessMemoryUsed;
            public UIntPtr PeakJobMemoryUsed;
        }

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern IntPtr CreateJobObjectW(IntPtr lpJobAttributes, string? lpName);

        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool SetInformationJobObject(IntPtr hJob, int jobObjectInfoClass, IntPtr lpJobObjectInfo, uint cbJobObjectInfoLength);

        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool AssignProcessToJobObject(IntPtr hJob, IntPtr hProcess);

        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool CloseHandle(IntPtr hObject);
    }
}
