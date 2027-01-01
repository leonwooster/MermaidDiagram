using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace MermaidDiagramApp.Services
{
    /// <summary>
    /// A started sidecar process as the session sees it: raw stdio streams, exit state and a tree
    /// kill. Implemented by <see cref="SidecarProcessHost"/> (real process) and by the test fake.
    /// Implementations never throw from <see cref="Kill"/> or <see cref="IDisposable.Dispose"/>.
    /// </summary>
    public interface ISidecarProcess : IDisposable
    {
        /// <summary>OS process id (0 when unknown).</summary>
        int ProcessId { get; }

        /// <summary>The sidecar's stdin (host writes UTF-8 JSON lines).</summary>
        Stream StandardInput { get; }

        /// <summary>The sidecar's stdout (JSON-RPC lines).</summary>
        Stream StandardOutput { get; }

        /// <summary>The sidecar's stderr (diagnostics; ring-buffered and redacted by the session).</summary>
        Stream StandardError { get; }

        bool HasExited { get; }

        /// <summary>Exit code once exited, otherwise null.</summary>
        int? ExitCode { get; }

        /// <summary>Completes when the process has exited; returns the exit code (-1 when unknown).</summary>
        Task<int> WaitForExitAsync(CancellationToken cancellationToken);

        /// <summary>Kills the process and its children (Job Object / entire process tree). Idempotent.</summary>
        void Kill();
    }

    /// <summary>Starts sidecar processes from a validated <see cref="SidecarLaunchSpec"/> (test seam).</summary>
    public interface IProcessLauncher
    {
        /// <summary>Starts the process; throws when it can't be started (the session records a fault).</summary>
        ISidecarProcess Start(SidecarLaunchSpec spec);
    }

    /// <summary>
    /// Production launcher: delegates to <see cref="SidecarProcessHost.Start"/> (no shell, literal
    /// argument list, scrubbed environment, Job Object on Windows).
    /// </summary>
    public sealed class SystemProcessLauncher : IProcessLauncher
    {
        public SystemProcessLauncher(long jobMemoryLimitBytes = SidecarJobObject.DefaultProcessMemoryLimitBytes)
        {
            JobMemoryLimitBytes = jobMemoryLimitBytes;
        }

        public long JobMemoryLimitBytes { get; }

        public ISidecarProcess Start(SidecarLaunchSpec spec) => SidecarProcessHost.Start(spec, JobMemoryLimitBytes);
    }
}
