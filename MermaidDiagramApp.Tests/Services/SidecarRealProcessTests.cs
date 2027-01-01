using System;
using System.Collections.Concurrent;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using MermaidDiagramApp.Services;

namespace MermaidDiagramApp.Tests.Services
{
    /// <summary>
    /// Real child processes (Linux <c>/bin/sh -c</c>, Windows <c>cmd /c</c>; OS-specific cases return
    /// early elsewhere): start, handshake, no-response kill, exit-code crash detection, tree kill,
    /// environment scrub and literal arguments (T9, T11, T12). Every wait is bounded; the class
    /// finishes in a few seconds.
    /// </summary>
    public sealed class SidecarRealProcessTests : IDisposable
    {
        private readonly string _folder;

        public SidecarRealProcessTests()
        {
            _folder = Path.Combine(Path.GetTempPath(), "mdd-sidecar-tests-" + Guid.NewGuid().ToString("N").Substring(0, 8));
            Directory.CreateDirectory(_folder);
        }

        public void Dispose()
        {
            try
            {
                Directory.Delete(_folder, recursive: true);
            }
            catch (Exception)
            {
                // Best effort
            }
        }

        private static string Shell => OperatingSystem.IsWindows()
            ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "cmd.exe")
            : "/bin/sh";

        private SidecarLaunchSpec ShellSpec(params string[] args) => new(
            FakeSidecar.PluginId, "Shell sidecar", Shell, _folder, args,
            SidecarLaunchSpec.BuildEnvironment(FakeSidecar.PluginId, _folder, Path.Combine(_folder, "temp"), "1.9.0",
                Environment.GetEnvironmentVariable, OperatingSystem.IsWindows()),
            _folder, Path.Combine(_folder, "temp"), 5000, Array.Empty<string>());

        private sealed class RecordingLauncher : IProcessLauncher
        {
            private readonly SystemProcessLauncher _inner = new();
            public ConcurrentQueue<ISidecarProcess> Started { get; } = new();

            public ISidecarProcess Start(SidecarLaunchSpec spec)
            {
                var process = _inner.Start(spec);
                Started.Enqueue(process);
                return process;
            }
        }

        private static async Task<string> ReadAllAsync(Stream stream, int timeoutMs = 5000)
        {
            using var cts = new CancellationTokenSource(timeoutMs);
            using var reader = new StreamReader(stream, Encoding.UTF8);
            return await reader.ReadToEndAsync(cts.Token);
        }

        [Fact]
        public async Task Handshake_Call_AndGracefulStop_WithARealProcess()
        {
            if (OperatingSystem.IsWindows()) return; // cmd can't echo JSON reliably; covered by the fake-process tests
            const string script =
                "read line; echo '{\"jsonrpc\":\"2.0\",\"id\":1,\"result\":{\"protocolVersion\":1,\"capabilities\":{\"importers\":[\"imp\"]}}}'; " +
                "read line; echo '{\"jsonrpc\":\"2.0\",\"id\":2,\"result\":{\"mermaid\":\"flowchart TD\"}}'; " +
                "read line; echo '{\"jsonrpc\":\"2.0\",\"id\":3,\"result\":null}'; read line; exit 0";
            var launcher = new RecordingLauncher();
            using var session = new SidecarSession(FakeSidecar.Descriptor(), ShellSpec("-c", script), launcher, FakeSidecar.FastOptions(requestTimeoutMs: 5000, startupTimeoutMs: 5000, graceMs: 2000));
            var result = await session.CallAsync("importer/import", new { id = "imp", text = "x" }).WaitAsync(TimeSpan.FromSeconds(10));
            Assert.True(result.IsSuccess, result.Error?.Message);
            Assert.Equal("flowchart TD", result.Result!.Value.GetProperty("mermaid").GetString());
            await session.StopAsync().WaitAsync(TimeSpan.FromSeconds(10));
            Assert.Equal(SidecarSessionState.Stopped, session.State);
            Assert.True(launcher.Started.Single().HasExited);
        }

        [Fact]
        public async Task NoResponse_TimesOut_AndTheProcessIsKilled()
        {
            var args = OperatingSystem.IsWindows() ? new[] { "/c", "ping -n 30 127.0.0.1 >nul" } : new[] { "-c", "sleep 30" };
            var launcher = new RecordingLauncher();
            var faults = 0;
            using var session = new SidecarSession(FakeSidecar.Descriptor(), ShellSpec(args), launcher, FakeSidecar.FastOptions(startupTimeoutMs: 800));
            session.Faulted += (_, _) => Interlocked.Increment(ref faults);
            var started = DateTime.UtcNow;
            var result = await session.CallAsync("importer/import", new { id = "imp" }).WaitAsync(TimeSpan.FromSeconds(10));
            Assert.Equal(SidecarErrorCodes.HandshakeFailed, result.Error!.Code);
            Assert.True(DateTime.UtcNow - started < TimeSpan.FromSeconds(5));
            var process = launcher.Started.Single();
            Assert.True(await FakeSidecarProcess.WaitUntilAsync(() => process.HasExited, 5000));
            Assert.Equal(1, faults);
        }

        [Fact]
        public async Task UnexpectedExit_IsReported_WithTheExitCode()
        {
            var args = OperatingSystem.IsWindows() ? new[] { "/c", "set /p line= & exit 3" } : new[] { "-c", "read line; exit 3" };
            using var session = new SidecarSession(FakeSidecar.Descriptor(), ShellSpec(args), new SystemProcessLauncher(), FakeSidecar.FastOptions(startupTimeoutMs: 5000));
            var result = await session.CallAsync("importer/import", new { id = "imp" }).WaitAsync(TimeSpan.FromSeconds(10));
            Assert.False(result.IsSuccess);
            Assert.Contains("code 3", result.Error!.Message);
            Assert.True(await FakeSidecarProcess.WaitUntilAsync(() => session.LastExitCode == 3, 3000));
        }

        [Fact]
        public async Task Kill_TakesDownTheWholeProcessTree()
        {
            var pidFile = Path.Combine(_folder, "child.pid");
            var args = OperatingSystem.IsWindows()
                ? new[] { "/c", "ping -n 30 127.0.0.1 >nul" }
                : new[] { "-c", "sleep 30 & echo $! > child.pid; wait" };
            using var process = SidecarProcessHost.Start(ShellSpec(args));
            int? childPid = null;
            if (!OperatingSystem.IsWindows())
            {
                Assert.True(await FakeSidecarProcess.WaitUntilAsync(() => File.Exists(pidFile) && File.ReadAllText(pidFile).Trim().Length > 0, 5000));
                childPid = int.Parse(File.ReadAllText(pidFile).Trim());
                Assert.True(IsAlive(childPid.Value));
            }
            process.Kill();
            Assert.True(await FakeSidecarProcess.WaitUntilAsync(() => process.HasExited, 5000));
            if (childPid.HasValue)
            {
                Assert.True(await FakeSidecarProcess.WaitUntilAsync(() => !IsAlive(childPid.Value), 5000), "child survived the tree kill");
            }
            process.Kill(); // idempotent
        }

        private static bool IsAlive(int pid)
        {
            // A killed child may linger as a zombie until reaped; that counts as dead
            var stat = $"/proc/{pid}/stat";
            try
            {
                if (!File.Exists(stat)) return false;
                var text = File.ReadAllText(stat);
                var state = text.Substring(text.LastIndexOf(')') + 2, 1);
                return state != "Z" && state != "X";
            }
            catch (IOException)
            {
                return false;
            }
        }

        [Fact]
        public async Task Environment_IsScrubbed_InTheRealProcess()
        {
            var args = OperatingSystem.IsWindows() ? new[] { "/c", "set" } : new[] { "-c", "env" };
            using var process = SidecarProcessHost.Start(ShellSpec(args));
            var output = await ReadAllAsync(process.StandardOutput);
            await process.WaitForExitAsync(new CancellationTokenSource(5000).Token);
            Assert.Contains("MDD_PLUGIN_ID=" + FakeSidecar.PluginId, output);
            Assert.Contains("MDD_PROTOCOL=1", output);
            Assert.DoesNotContain("USERPROFILE=", output);
            Assert.DoesNotContain("LOCALAPPDATA=", output);
            if (!OperatingSystem.IsWindows())
            {
                Assert.DoesNotContain("\nHOME=", "\n" + output);
                Assert.DoesNotContain("\nUSER=", "\n" + output);
            }
        }

        [Fact]
        public async Task Arguments_ArePassedLiterally_WithoutAShell()
        {
            if (OperatingSystem.IsWindows()) return; // cmd re-parses its own command line by design
            var marker = Path.Combine(_folder, "pwned");
            using var process = SidecarProcessHost.Start(ShellSpec("-c", "printf '%s\\n' \"$1\"", "sh", "a b; touch " + marker));
            var output = await ReadAllAsync(process.StandardOutput);
            await process.WaitForExitAsync(new CancellationTokenSource(5000).Token);
            Assert.Equal("a b; touch " + marker, output.TrimEnd('\n'));
            Assert.False(File.Exists(marker));
        }

        [Fact]
        public void MissingExecutable_FailsToStart()
        {
            var spec = ShellSpec() with { FileName = Path.Combine(_folder, "does-not-exist.exe") };
            Assert.Throws<InvalidOperationException>(() => SidecarProcessHost.Start(spec));
        }

        [Fact]
        public void JobObject_IsNullOffWindows_AndUsesTheSpecFlags()
        {
            Assert.Equal(0x2000u | 0x400u | 0x100u, SidecarJobObject.LimitFlags);
            Assert.Equal(1L << 30, SidecarJobObject.DefaultProcessMemoryLimitBytes);
            using var job = SidecarJobObject.TryCreate();
            if (OperatingSystem.IsWindows()) Assert.NotNull(job);
            else Assert.Null(job);
        }
    }
}
