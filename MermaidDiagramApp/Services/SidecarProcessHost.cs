using System;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace MermaidDiagramApp.Services
{
    /// <summary>
    /// A real sidecar process (spec §3.7.1), same shape as <c>GitWorkspaceStatusService.RunGitAsync</c>:
    /// <c>UseShellExecute = false</c>, <c>CreateNoWindow</c>, arguments only through
    /// <c>ArgumentList</c> (never a command-line string), redirected UTF-8 stdio, and a scrubbed
    /// environment (<c>Environment.Clear()</c> then the launch spec's variables). On Windows the
    /// process is assigned to a <see cref="SidecarJobObject"/> (<c>JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE</c>,
    /// die on unhandled exception, memory cap) so it never outlives the app; elsewhere
    /// <see cref="Kill"/> uses <c>Kill(entireProcessTree: true)</c>. The JSON-RPC protocol lives in
    /// <see cref="SidecarSession"/>.
    /// </summary>
    public sealed class SidecarProcessHost : ISidecarProcess
    {
        private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);

        private readonly Process _process;
        private SidecarJobObject? _job;
        private int _killed;
        private int _disposed;

        private SidecarProcessHost(Process process, SidecarJobObject? job)
        {
            _process = process;
            _job = job;
            try
            {
                ProcessId = process.Id;
            }
            catch (InvalidOperationException)
            {
                ProcessId = 0;
            }
        }

        public int ProcessId { get; }

        /// <summary>True when the process was assigned to a Job Object (Windows only).</summary>
        public bool IsInJob => _job != null && !_job.IsClosed;

        public Stream StandardInput => _process.StandardInput.BaseStream;
        public Stream StandardOutput => _process.StandardOutput.BaseStream;
        public Stream StandardError => _process.StandardError.BaseStream;

        public bool HasExited
        {
            get
            {
                try
                {
                    return _process.HasExited;
                }
                catch (InvalidOperationException)
                {
                    return true;
                }
            }
        }

        public int? ExitCode
        {
            get
            {
                try
                {
                    return _process.HasExited ? _process.ExitCode : null;
                }
                catch (InvalidOperationException)
                {
                    return null;
                }
            }
        }

        /// <summary>
        /// Builds the start info from a validated spec: no shell, no window, redirected UTF-8
        /// (no BOM) stdio, working directory = plugin folder, literal arguments and the scrubbed
        /// environment. Pure (doesn't start anything).
        /// </summary>
        public static ProcessStartInfo CreateStartInfo(SidecarLaunchSpec spec)
        {
            if (spec == null) throw new ArgumentNullException(nameof(spec));
            var startInfo = new ProcessStartInfo
            {
                FileName = spec.FileName,
                WorkingDirectory = spec.WorkingDirectory,
                UseShellExecute = false,
                CreateNoWindow = true,
                ErrorDialog = false,
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                StandardInputEncoding = Utf8NoBom,
                StandardOutputEncoding = Utf8NoBom,
                StandardErrorEncoding = Utf8NoBom
            };
            foreach (var argument in spec.Arguments)
            {
                startInfo.ArgumentList.Add(argument);
            }
            // Environment scrub (T11): nothing from the app's environment leaks through by default
            startInfo.Environment.Clear();
            foreach (var pair in spec.Environment)
            {
                startInfo.Environment[pair.Key] = pair.Value;
            }
            return startInfo;
        }

        /// <summary>
        /// Starts the sidecar and (Windows) puts it into a Job Object. Creates the plugin temp folder
        /// first. Throws <see cref="InvalidOperationException"/> when the process can't start.
        /// </summary>
        public static SidecarProcessHost Start(SidecarLaunchSpec spec, long jobMemoryLimitBytes = SidecarJobObject.DefaultProcessMemoryLimitBytes)
        {
            var startInfo = CreateStartInfo(spec);
            try
            {
                Directory.CreateDirectory(spec.TempFolder);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
            {
                // The sidecar can still run; TEMP just points at a missing folder
            }

            Process? process;
            try
            {
                process = Process.Start(startInfo);
            }
            catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException or IOException or UnauthorizedAccessException or PlatformNotSupportedException)
            {
                throw new InvalidOperationException("The plugin process couldn't be started: " + ex.Message, ex);
            }
            if (process == null) throw new InvalidOperationException("The plugin process couldn't be started.");

            SidecarJobObject? job = null;
            if (OperatingSystem.IsWindows())
            {
                job = SidecarJobObject.TryCreate(jobMemoryLimitBytes);
                if (job != null)
                {
                    bool assigned;
                    try
                    {
                        assigned = job.TryAssign(process.Handle);
                    }
                    catch (InvalidOperationException)
                    {
                        assigned = false;
                    }
                    if (!assigned)
                    {
                        job.Dispose();
                        job = null;
                    }
                }
            }
            return new SidecarProcessHost(process, job);
        }

        public async Task<int> WaitForExitAsync(CancellationToken cancellationToken)
        {
            try
            {
                await _process.WaitForExitAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (InvalidOperationException)
            {
                return -1;
            }
            return ExitCode ?? -1;
        }

        public void Kill()
        {
            if (Interlocked.Exchange(ref _killed, 1) == 1 && HasExited) return;
            try
            {
                if (!_process.HasExited) _process.Kill(entireProcessTree: true);
            }
            catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception or NotSupportedException or AggregateException)
            {
                // Already gone or not ours to kill
            }
            // Closing the job kills anything the tree walk missed
            var job = Interlocked.Exchange(ref _job, null);
            job?.Dispose();
        }

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) == 1) return;
            Kill();
            try
            {
                _process.Dispose();
            }
            catch (Exception)
            {
                // Best effort
            }
        }
    }
}
