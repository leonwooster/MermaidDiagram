using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using MermaidDiagramApp.Models;
using MermaidDiagramApp.Services;

namespace MermaidDiagramApp.Tests.Services
{
    /// <summary>
    /// Sidecar session and host behaviour against <see cref="FakeSidecarProcess"/> (spec §3.7.1–§3.7.2,
    /// T12/T13): handshake, capabilities ⊆ manifest, correlation, timeouts, caps, crashes, faults,
    /// idle stop, kill and stderr redaction. Every wait is bounded.
    /// </summary>
    public class SidecarHostTests
    {
        private sealed class ManualClock
        {
            public DateTimeOffset Now { get; set; } = new(2027, 1, 1, 12, 0, 0, TimeSpan.Zero);
            public void Advance(TimeSpan by) => Now += by;
        }

        private sealed class RecordingHandler : ISidecarRequestHandler
        {
            public Func<JsonRpcRequest, CancellationToken, Task<SidecarHostReply>> OnRequest { get; set; } =
                (_, _) => Task.FromResult(SidecarHostReply.Ok(new { handled = true }));

            public ConcurrentQueue<JsonRpcNotification> Notifications { get; } = new();
            public ConcurrentQueue<JsonRpcRequest> Requests { get; } = new();

            public Task<SidecarHostReply> HandleRequestAsync(string pluginId, JsonRpcRequest request, CancellationToken cancellationToken)
            {
                Requests.Enqueue(request);
                return OnRequest(request, cancellationToken);
            }

            public void HandleNotification(string pluginId, JsonRpcNotification notification) => Notifications.Enqueue(notification);
        }

        private sealed class Fixture : IDisposable
        {
            public Fixture(SidecarSessionOptions? options = null, ISidecarRequestHandler? handler = null, Func<IEnumerable<string>>? secrets = null,
                PluginManifest? manifest = null)
            {
                Launcher = new FakeProcessLauncher();
                Session = new SidecarSession(FakeSidecar.Descriptor(manifest), FakeSidecar.Spec(), Launcher, options ?? FakeSidecar.FastOptions(),
                    handler, () => Clock.Now, line => Log.Enqueue(line), secrets);
                Session.Faulted += (_, e) => Faults.Enqueue(e);
            }

            public ManualClock Clock { get; } = new();
            public FakeProcessLauncher Launcher { get; }
            public SidecarSession Session { get; }
            public ConcurrentQueue<string> Log { get; } = new();
            public ConcurrentQueue<SidecarFaultEventArgs> Faults { get; } = new();
            public FakeSidecarProcess Process => Launcher.Last!;

            public Task<SidecarCallResult> Import(CancellationToken ct = default) =>
                Session.CallAsync("importer/import", new { id = "imp", fileName = "a.puml", extension = ".puml", text = "@startuml" }, ct);

            public void Respond(string method, Func<JsonRpcRequest, object?> responder) =>
                Launcher.Configure += p => p.Responders[method] = responder;

            public void Dispose() => Session.Dispose();
        }

        private static async Task<T> Bounded<T>(Task<T> task, int ms = 8000) => await task.WaitAsync(TimeSpan.FromMilliseconds(ms));

        #region Handshake

        [Fact]
        public void NoProcess_BeforeTheFirstCall()
        {
            using var f = new Fixture();
            Assert.Empty(f.Launcher.Launches);
            Assert.Equal(SidecarSessionState.NotStarted, f.Session.State);
        }

        [Fact]
        public async Task FirstCall_StartsTheSidecar_AndSendsInitialize()
        {
            using var f = new Fixture();
            f.Respond("importer/import", _ => new { mermaid = "flowchart TD" });
            var result = await Bounded(f.Import());
            Assert.True(result.IsSuccess, result.Error?.Message);
            var init = Assert.Single(f.Process.RequestsFor(SidecarSession.InitializeMethod));
            var p = init.Params!.Value;
            Assert.Equal(1, p.GetProperty("protocolVersion").GetInt32());
            Assert.Equal("1.9.0", p.GetProperty("appVersion").GetString());
            Assert.Equal(FakeSidecar.PluginId, p.GetProperty("pluginId").GetString());
            Assert.Equal("en-US", p.GetProperty("locale").GetString());
            Assert.False(p.GetProperty("isDark").GetBoolean());
            Assert.Contains("secrets", p.GetProperty("grantedPermissions").EnumerateArray().Select(e => e.GetString()));
            Assert.Equal(SidecarSessionState.Running, f.Session.State);
        }

        [Fact]
        public async Task Call_ReturnsTheResult()
        {
            using var f = new Fixture();
            f.Respond("importer/import", r => new { mermaid = "flowchart TD\nA-->B", echo = r.Params!.Value.GetProperty("fileName").GetString() });
            var result = await Bounded(f.Import());
            Assert.Equal("flowchart TD\nA-->B", result.Result!.Value.GetProperty("mermaid").GetString());
            Assert.Equal("a.puml", result.Result.Value.GetProperty("echo").GetString());
        }

        [Fact]
        public async Task Capabilities_AreRecorded()
        {
            using var f = new Fixture();
            Assert.True((await Bounded(f.Session.StartAsync())).IsSuccess);
            Assert.Equal(new[] { "imp" }, f.Session.Capabilities.Importers);
            Assert.Equal(new[] { "cmd" }, f.Session.Capabilities.Commands);
        }

        [Fact]
        public async Task Capabilities_NotInTheManifest_AreAProtocolFault()
        {
            using var f = new Fixture();
            f.Launcher.Configure = p => p.InitializeResult = new { protocolVersion = 1, capabilities = new { commands = new[] { "cmd", "sneaky" } } };
            var result = await Bounded(f.Import());
            Assert.Equal(SidecarErrorCodes.ProtocolError, result.Error!.Code);
            Assert.Contains("sneaky", result.Error.Message);
            Assert.True(f.Process.HasExited);
            Assert.Single(f.Faults);
        }

        [Theory]
        [InlineData("{\"protocolVersion\":2}")]
        [InlineData("{\"capabilities\":{}}")]
        [InlineData("{\"protocolVersion\":1,\"capabilities\":[]}")]
        [InlineData("{\"protocolVersion\":1,\"capabilities\":{\"importers\":\"imp\"}}")]
        [InlineData("{\"protocolVersion\":1,\"capabilities\":{\"importers\":[1]}}")]
        [InlineData("\"ok\"")]
        public void InvalidInitializeResults_AreRejected(string json)
        {
            using var f = new Fixture();
            var element = JsonDocument.Parse(json).RootElement.Clone();
            Assert.False(f.Session.TryReadCapabilities(element, out _, out var error));
            Assert.False(string.IsNullOrEmpty(error));
        }

        [Fact]
        public void InitializeResult_WithoutCapabilities_MeansNone()
        {
            using var f = new Fixture();
            var element = JsonDocument.Parse("{\"protocolVersion\":1}").RootElement.Clone();
            Assert.True(f.Session.TryReadCapabilities(element, out var caps, out _));
            Assert.Empty(caps.Importers);
        }

        [Fact]
        public async Task UnregisteredContribution_IsNotSupported_AfterStart()
        {
            using var f = new Fixture();
            f.Launcher.Configure = p => p.InitializeResult = new { protocolVersion = 1, capabilities = new { commands = new[] { "cmd" } } };
            var result = await Bounded(f.Import());
            Assert.Equal(SidecarErrorCodes.NotSupported, result.Error!.Code);
            Assert.Contains("didn't register", result.Error.Message);
            Assert.False(f.Process.HasExited);
        }

        [Fact]
        public async Task InitializeWithoutAnswer_FailsWithinTheStartupBudget_AndKills()
        {
            using var f = new Fixture(FakeSidecar.FastOptions(startupTimeoutMs: 300));
            f.Launcher.Configure = p => p.AutoInitialize = false;
            var started = DateTime.UtcNow;
            var result = await Bounded(f.Import());
            Assert.Equal(SidecarErrorCodes.HandshakeFailed, result.Error!.Code);
            Assert.True(DateTime.UtcNow - started < TimeSpan.FromSeconds(3));
            Assert.True(f.Process.KillCount >= 1);
            Assert.Single(f.Faults);
        }

        [Fact]
        public async Task InitializeError_IsAHandshakeFailure()
        {
            using var f = new Fixture();
            f.Launcher.Configure = p =>
            {
                p.AutoInitialize = false;
                p.Responders["initialize"] = _ => FakeReply.Error(-32603, "cannot init");
            };
            var result = await Bounded(f.Import());
            Assert.Equal(SidecarErrorCodes.HandshakeFailed, result.Error!.Code);
            Assert.Contains("cannot init", result.Error.Message);
        }

        [Fact]
        public async Task LauncherFailure_IsAStartFault()
        {
            using var f = new Fixture();
            f.Launcher.ThrowOnStart = new InvalidOperationException("no such file");
            var result = await Bounded(f.Import());
            Assert.Equal(SidecarErrorCodes.StartFailed, result.Error!.Code);
            Assert.Contains("no such file", result.Error.Message);
            Assert.Equal(SidecarErrorCodes.StartFailed, Assert.Single(f.Faults).Code);
        }

        #endregion

        #region Calls and correlation

        [Fact]
        public async Task SecondCall_ReusesTheRunningProcess()
        {
            using var f = new Fixture();
            f.Respond("importer/import", _ => new { mermaid = "x" });
            await Bounded(f.Import());
            await Bounded(f.Import());
            Assert.Single(f.Launcher.Launches);
            Assert.Equal(1, f.Session.StartCount);
        }

        [Fact]
        public async Task RequestIds_AreIncreasingIntegers()
        {
            using var f = new Fixture();
            f.Respond("importer/import", _ => new { mermaid = "x" });
            await Bounded(f.Import());
            await Bounded(f.Import());
            var ids = f.Process.Received.OfType<JsonRpcRequest>().Select(r => r.Id).ToList();
            Assert.All(ids, id => Assert.True(id.IsNumber));
            Assert.Equal(ids.Select(i => i.Number!.Value).OrderBy(i => i), ids.Select(i => i.Number!.Value));
            Assert.Equal(ids.Count, ids.Distinct().Count());
        }

        [Fact]
        public async Task ConcurrentCalls_AreCorrelatedById()
        {
            using var f = new Fixture();
            f.Respond("importer/import", r => new { echo = r.Params!.Value.GetProperty("text").GetString() });
            var calls = Enumerable.Range(0, 10).Select(i =>
                f.Session.CallAsync("importer/import", new { id = "imp", text = "t" + i })).ToArray();
            var results = await Bounded(Task.WhenAll(calls));
            for (var i = 0; i < 10; i++)
            {
                Assert.Equal("t" + i, results[i].Result!.Value.GetProperty("echo").GetString());
            }
        }

        [Fact]
        public async Task RemoteErrors_AreReported_WithTheirCode()
        {
            using var f = new Fixture();
            f.Respond("importer/import", _ => FakeReply.Error(-32602, "bad input"));
            var result = await Bounded(f.Import());
            Assert.Equal(SidecarErrorCodes.Remote, result.Error!.Code);
            Assert.Equal(-32602, result.Error.RpcCode);
            Assert.Equal("bad input", result.Error.Message);
            Assert.Empty(f.Faults);
        }

        [Fact]
        public async Task RemoteErrorMessages_AreRedacted()
        {
            using var f = new Fixture(secrets: () => new[] { "hunter2-secret-value" });
            f.Respond("importer/import", _ => FakeReply.Error(-32603, "token hunter2-secret-value rejected"));
            var result = await Bounded(f.Import());
            Assert.DoesNotContain("hunter2-secret-value", result.Error!.Message);
        }

        [Theory]
        [InlineData("initialize")]
        [InlineData("shutdown")]
        [InlineData("host/log")]
        [InlineData("importer/other")]
        [InlineData("")]
        public async Task NonCallableMethods_AreRefused_WithoutLaunching(string method)
        {
            using var f = new Fixture();
            var result = await Bounded(f.Session.CallAsync(method, new { id = "imp" }));
            Assert.Equal(SidecarErrorCodes.NotSupported, result.Error!.Code);
            Assert.Empty(f.Launcher.Launches);
        }

        [Fact]
        public async Task UndeclaredContributionIds_AreRefused_WithoutLaunching()
        {
            using var f = new Fixture();
            var result = await Bounded(f.Session.CallAsync("exporter/export", new { id = "nope" }));
            Assert.Equal(SidecarErrorCodes.NotSupported, result.Error!.Code);
            var missing = await Bounded(f.Session.CallAsync("exporter/export", new { other = 1 }));
            Assert.Equal(SidecarErrorCodes.NotSupported, missing.Error!.Code);
            Assert.Empty(f.Launcher.Launches);
        }

        [Fact]
        public async Task UnknownResponseIds_AreIgnored()
        {
            using var f = new Fixture();
            f.Launcher.Configure = p => p.Responders["importer/import"] = r =>
            {
                p.SendResult(999_999, new { stray = true });
                return new { mermaid = "ok" };
            };
            var result = await Bounded(f.Import());
            Assert.True(result.IsSuccess);
            Assert.False(f.Process.HasExited);
        }

        #endregion

        #region Timeouts and cancellation

        [Fact]
        public async Task RequestTimeout_SendsCancelRequest_ThenKills()
        {
            using var f = new Fixture(FakeSidecar.FastOptions(requestTimeoutMs: 200));
            f.Respond("importer/import", _ => FakeReply.NoAnswer);
            var result = await Bounded(f.Import());
            Assert.Equal(SidecarErrorCodes.Timeout, result.Error!.Code);
            Assert.Equal(JsonRpcErrorCodes.Timeout, result.Error.RpcCode);
            var request = Assert.Single(f.Process.RequestsFor("importer/import"));
            var cancel = Assert.Single(f.Process.NotificationsFor(SidecarSession.CancelRequestNotification));
            Assert.Equal(request.Id.Number, cancel.Params!.Value.GetProperty("id").GetInt64());
            Assert.True(f.Process.KillCount >= 1);
            Assert.Equal(SidecarErrorCodes.Timeout, Assert.Single(f.Faults).Code);
            Assert.Equal(SidecarSessionState.Faulted, f.Session.State);
        }

        [Fact]
        public async Task AfterATimeout_TheNextCallRestarts()
        {
            using var f = new Fixture(FakeSidecar.FastOptions(requestTimeoutMs: 200));
            var first = true;
            f.Launcher.Configure = p => p.Responders["importer/import"] = _ =>
            {
                if (first)
                {
                    first = false;
                    return FakeReply.NoAnswer;
                }
                return new { mermaid = "ok" };
            };
            Assert.False((await Bounded(f.Import())).IsSuccess);
            var second = await Bounded(f.Import());
            Assert.True(second.IsSuccess, second.Error?.Message);
            Assert.Equal(2, f.Launcher.Launches.Count);
        }

        [Fact]
        public async Task CallerCancellation_SendsCancelRequest_WithoutKilling()
        {
            using var f = new Fixture(FakeSidecar.FastOptions(requestTimeoutMs: 5000));
            f.Respond("importer/import", _ => FakeReply.NoAnswer);
            await Bounded(f.Session.StartAsync());
            using var cts = new CancellationTokenSource(150);
            var result = await Bounded(f.Import(cts.Token));
            Assert.Equal(SidecarErrorCodes.Cancelled, result.Error!.Code);
            Assert.True(await FakeSidecarProcess.WaitUntilAsync(() => f.Process.NotificationsFor(SidecarSession.CancelRequestNotification).Count == 1));
            Assert.False(f.Process.HasExited);
            Assert.Empty(f.Faults);
        }

        [Fact]
        public async Task StdinThatStopsReading_IsAProtocolFault()
        {
            using var f = new Fixture(FakeSidecar.FastOptions(requestTimeoutMs: 200));
            await Bounded(f.Session.StartAsync());
            f.Process.Stdin.BlockWrites = true;
            var result = await Bounded(f.Import());
            Assert.Equal(SidecarErrorCodes.ProtocolError, result.Error!.Code);
            Assert.True(f.Process.KillCount >= 1);
        }

        #endregion

        #region Crashes and output caps

        [Fact]
        public async Task CrashMidRequest_FailsPendingCalls_WithTheExitCode()
        {
            using var f = new Fixture();
            f.Launcher.Configure = p => p.Responders["importer/import"] = _ =>
            {
                p.Exit(3);
                return FakeReply.NoAnswer;
            };
            var result = await Bounded(f.Import());
            Assert.Equal(SidecarErrorCodes.Exited, result.Error!.Code);
            Assert.Equal("sidecar-exited (code 3)", result.Error.Message);
            Assert.True(await FakeSidecarProcess.WaitUntilAsync(() => f.Faults.Count == 1));
            Assert.Equal(3, f.Session.LastExitCode);
            Assert.Equal(SidecarSessionState.Faulted, f.Session.State);
        }

        [Fact]
        public async Task Crash_LogsTheLastStderrLines_Redacted()
        {
            using var f = new Fixture(secrets: () => new[] { "s3cr3t-value-123" });
            f.Launcher.Configure = p => p.Responders["importer/import"] = _ =>
            {
                for (var i = 0; i < 30; i++) p.WriteStderr($"line {i}\n");
                p.WriteStderr("auth failed for s3cr3t-value-123\n");
                Thread.Sleep(50);
                p.Exit(1);
                return FakeReply.NoAnswer;
            };
            await Bounded(f.Import());
            Assert.True(await FakeSidecarProcess.WaitUntilAsync(() => f.Log.Any(l => l.Contains("stderr") && l.Contains("auth failed"))));
            var stderrLines = f.Log.Where(l => l.Contains("stderr]")).ToList();
            Assert.True(stderrLines.Count <= 20);
            Assert.DoesNotContain(stderrLines, l => l.Contains("s3cr3t-value-123"));
            Assert.DoesNotContain(stderrLines, l => l.EndsWith("line 0"));
        }

        [Fact]
        public async Task ResponseWrittenJustBeforeExiting_IsStillDelivered()
        {
            using var f = new Fixture();
            f.Launcher.Configure = p => p.Responders["importer/import"] = r =>
            {
                p.SendResult(r.Id, new { mermaid = "last words" });
                p.Exit(0);
                return FakeReply.NoAnswer;
            };
            var result = await Bounded(f.Import());
            Assert.True(result.IsSuccess, result.Error?.Message);
            Assert.Equal("last words", result.Result!.Value.GetProperty("mermaid").GetString());
        }

        [Fact]
        public async Task CrashBetweenCalls_IsDetected_AndTheNextCallRestarts()
        {
            using var f = new Fixture();
            f.Respond("importer/import", _ => new { mermaid = "ok" });
            await Bounded(f.Import());
            var first = f.Process;
            first.Exit(137);
            Assert.True(await FakeSidecarProcess.WaitUntilAsync(() => f.Faults.Count == 1));
            Assert.True((await Bounded(f.Import())).IsSuccess);
            Assert.NotSame(first, f.Process);
        }

        [Fact]
        public async Task OverlongLine_IsAProtocolFault_AndKills()
        {
            using var f = new Fixture(FakeSidecar.FastOptions(maxLineBytes: 1024));
            f.Respond("importer/import", r => new { mermaid = new string('x', 5000) });
            var result = await Bounded(f.Import());
            Assert.Equal(SidecarErrorCodes.ProtocolError, result.Error!.Code);
            Assert.True(f.Process.KillCount >= 1);
            Assert.Contains(f.Log, l => l.Contains("protocol error"));
        }

        [Fact]
        public async Task InvalidUtf8Output_IsAProtocolFault()
        {
            using var f = new Fixture();
            f.Launcher.Configure = p => p.Responders["importer/import"] = _ =>
            {
                p.SendRaw(new byte[] { (byte)'{', 0xFF, 0xFE, (byte)'}', (byte)'\n' });
                return FakeReply.NoAnswer;
            };
            var result = await Bounded(f.Import());
            Assert.Equal(SidecarErrorCodes.ProtocolError, result.Error!.Code);
            Assert.Contains("UTF-8", result.Error.Message);
        }

        [Theory]
        [InlineData("this is not json")]
        [InlineData("[{\"jsonrpc\":\"2.0\",\"method\":\"host/log\"}]")]
        [InlineData("{\"jsonrpc\":\"1.0\",\"id\":1,\"result\":1}")]
        public async Task MalformedMessages_AreProtocolFaults(string line)
        {
            using var f = new Fixture();
            f.Launcher.Configure = p => p.Responders["importer/import"] = _ => FakeReply.Raw(line);
            var result = await Bounded(f.Import());
            Assert.Equal(SidecarErrorCodes.ProtocolError, result.Error!.Code);
            Assert.True(f.Process.KillCount >= 1);
        }

        [Fact]
        public async Task OversizedResponse_IsRejected_WithoutKilling()
        {
            using var f = new Fixture(FakeSidecar.FastOptions(maxResponseBytes: 2000));
            f.Respond("importer/import", _ => new { mermaid = new string('y', 3000) });
            var result = await Bounded(f.Import());
            Assert.Equal(SidecarErrorCodes.TooLarge, result.Error!.Code);
            Assert.False(f.Process.HasExited);
        }

        [Fact]
        public async Task TooMuchOutputInOneWindow_Kills()
        {
            using var f = new Fixture(FakeSidecar.FastOptions(maxWindowBytes: 10_000));
            f.Launcher.Configure = p => p.Responders["importer/import"] = _ =>
            {
                for (var i = 0; i < 50; i++) p.SendNotification("host/log", new { level = "info", message = new string('z', 400) });
                return FakeReply.NoAnswer;
            };
            var result = await Bounded(f.Import());
            Assert.Equal(SidecarErrorCodes.ProtocolError, result.Error!.Code);
            Assert.Contains("too much output", result.Error.Message);
        }

        #endregion

        #region Faults, suspension, restart

        [Fact]
        public async Task ThreeFaultsInTenMinutes_Suspend_AndStopLaunching()
        {
            using var f = new Fixture();
            f.Launcher.ThrowOnStart = new InvalidOperationException("boom");
            for (var i = 0; i < 3; i++)
            {
                await Bounded(f.Import());
                f.Clock.Advance(TimeSpan.FromMinutes(1));
            }
            Assert.Equal(SidecarSessionState.Suspended, f.Session.State);
            Assert.True(f.Faults.Last().Suspended);
            var launches = f.Launcher.Launches.Count;
            var result = await Bounded(f.Import());
            Assert.Equal(SidecarErrorCodes.Suspended, result.Error!.Code);
            Assert.Equal(launches, f.Launcher.Launches.Count);
        }

        [Fact]
        public async Task FaultsOutsideTheWindow_DoNotSuspend()
        {
            using var f = new Fixture();
            f.Launcher.ThrowOnStart = new InvalidOperationException("boom");
            for (var i = 0; i < 3; i++)
            {
                await Bounded(f.Import());
                f.Clock.Advance(TimeSpan.FromMinutes(6));
            }
            Assert.NotEqual(SidecarSessionState.Suspended, f.Session.State);
            Assert.False(f.Faults.Last().Suspended);
        }

        [Fact]
        public async Task ResetFaults_AllowsStartingAgain()
        {
            using var f = new Fixture();
            f.Launcher.ThrowOnStart = new InvalidOperationException("boom");
            for (var i = 0; i < 3; i++) await Bounded(f.Import());
            Assert.Equal(SidecarSessionState.Suspended, f.Session.State);
            f.Launcher.ThrowOnStart = null;
            f.Respond("importer/import", _ => new { mermaid = "ok" });
            f.Session.ResetFaults();
            Assert.True((await Bounded(f.Import())).IsSuccess);
        }

        [Fact]
        public void FaultPolicy_CountsOnlyTheWindow()
        {
            var policy = new SidecarFaultPolicy();
            var t = new DateTimeOffset(2027, 1, 1, 0, 0, 0, TimeSpan.Zero);
            Assert.False(policy.RecordFault(t));
            Assert.False(policy.RecordFault(t.AddMinutes(5)));
            Assert.Equal(2, policy.CountInWindow(t.AddMinutes(9)));
            Assert.Equal(1, policy.CountInWindow(t.AddMinutes(11)));
            Assert.False(policy.RecordFault(t.AddMinutes(11)));
            Assert.True(policy.RecordFault(t.AddMinutes(12)));
            Assert.True(policy.IsSuspended);
            policy.Reset();
            Assert.False(policy.IsSuspended);
            Assert.Equal(0, policy.CountInWindow(t.AddMinutes(12)));
            Assert.Equal(3, policy.MaxFaults);
            Assert.Equal(TimeSpan.FromMinutes(10), policy.Window);
        }

        #endregion

        #region Stop, idle, kill, dispose

        [Fact]
        public async Task GracefulStop_SendsShutdownThenExit_AndIsNotAFault()
        {
            using var f = new Fixture();
            await Bounded(f.Session.StartAsync());
            await f.Session.StopAsync().WaitAsync(TimeSpan.FromSeconds(5));
            Assert.Single(f.Process.RequestsFor(SidecarSession.ShutdownMethod));
            Assert.Single(f.Process.NotificationsFor(SidecarSession.ExitNotification));
            var shutdownIndex = f.Process.ReceivedLines.ToList().FindIndex(l => l.Contains("\"shutdown\""));
            var exitIndex = f.Process.ReceivedLines.ToList().FindIndex(l => l.Contains("\"exit\""));
            Assert.True(shutdownIndex < exitIndex);
            Assert.True(f.Process.HasExited);
            Assert.Equal(SidecarSessionState.Stopped, f.Session.State);
            Assert.Empty(f.Faults);
        }

        [Fact]
        public async Task Stop_KillsASidecarThatIgnoresShutdown_WithinTheGraceBudget()
        {
            using var f = new Fixture(FakeSidecar.FastOptions(graceMs: 200));
            f.Launcher.Configure = p =>
            {
                p.AnswerShutdown = false;
                p.ExitOnExitNotification = false;
            };
            await Bounded(f.Session.StartAsync());
            var started = DateTime.UtcNow;
            await f.Session.StopAsync().WaitAsync(TimeSpan.FromSeconds(5));
            Assert.True(DateTime.UtcNow - started < TimeSpan.FromSeconds(2));
            Assert.True(f.Process.KillCount >= 1 || f.Process.DisposeCount >= 1);
            Assert.True(f.Process.HasExited);
            Assert.Empty(f.Faults);
        }

        [Fact]
        public async Task IdleSidecar_IsStopped_AfterFiveMinutes()
        {
            using var f = new Fixture();
            await Bounded(f.Session.StartAsync());
            f.Clock.Advance(TimeSpan.FromMinutes(4));
            Assert.False(await Bounded(f.Session.CheckIdleAsync()));
            f.Clock.Advance(TimeSpan.FromMinutes(1.5));
            Assert.True(await Bounded(f.Session.CheckIdleAsync()));
            Assert.Single(f.Process.RequestsFor(SidecarSession.ShutdownMethod));
            Assert.Equal(SidecarSessionState.Stopped, f.Session.State);
        }

        [Fact]
        public async Task IdleCheck_KeepsASidecarWithPendingCalls()
        {
            using var f = new Fixture(FakeSidecar.FastOptions(requestTimeoutMs: 3000));
            f.Respond("importer/import", _ => FakeReply.NoAnswer);
            await Bounded(f.Session.StartAsync());
            var call = f.Import();
            Assert.True(await FakeSidecarProcess.WaitUntilAsync(() => f.Session.PendingCount == 1));
            f.Clock.Advance(TimeSpan.FromMinutes(30));
            Assert.False(await Bounded(f.Session.CheckIdleAsync()));
            f.Session.Kill();
            await Bounded(call);
        }

        [Fact]
        public async Task IdleCheck_IsANoOp_WhenNotRunning()
        {
            using var f = new Fixture();
            f.Clock.Advance(TimeSpan.FromHours(1));
            Assert.False(await Bounded(f.Session.CheckIdleAsync()));
        }

        [Fact]
        public async Task Kill_FailsPendingCalls_AndTheNextCallRestarts()
        {
            using var f = new Fixture(FakeSidecar.FastOptions(requestTimeoutMs: 5000));
            var answer = false;
            f.Launcher.Configure = p => p.Responders["importer/import"] = _ => answer ? new { mermaid = "ok" } : FakeReply.NoAnswer;
            await Bounded(f.Session.StartAsync());
            var pending = f.Import();
            Assert.True(await FakeSidecarProcess.WaitUntilAsync(() => f.Session.PendingCount == 1));
            f.Session.Kill();
            var result = await Bounded(pending);
            Assert.Equal(SidecarErrorCodes.Stopped, result.Error!.Code);
            Assert.Empty(f.Faults);
            answer = true;
            Assert.True((await Bounded(f.Import())).IsSuccess);
            Assert.Equal(2, f.Launcher.Launches.Count);
        }

        [Fact]
        public async Task Dispose_KillsSynchronously_AndLaterCallsAreRefused()
        {
            var f = new Fixture();
            await Bounded(f.Session.StartAsync());
            var process = f.Process;
            f.Session.Dispose();
            Assert.True(process.HasExited);
            var result = await Bounded(f.Import());
            Assert.Equal(SidecarErrorCodes.Stopped, result.Error!.Code);
            Assert.Single(f.Launcher.Launches);
            f.Session.Dispose();
        }

        #endregion

        #region Sidecar → host traffic

        [Fact]
        public async Task HostRequests_GoToTheHandler_AndTheReplyEchoesTheId()
        {
            var handler = new RecordingHandler();
            using var f = new Fixture(handler: handler);
            await Bounded(f.Session.StartAsync());
            f.Process.SendRequest("req-1", "host/notify", new { message = "hi" });
            Assert.True(await FakeSidecarProcess.WaitUntilAsync(() => f.Process.Responses.Count == 1));
            var response = f.Process.Responses.Single();
            Assert.Equal(JsonRpcId.FromString("req-1"), response.Id);
            Assert.True(response.Result!.Value.GetProperty("handled").GetBoolean());
            Assert.Equal("host/notify", Assert.Single(handler.Requests).Method);
        }

        [Fact]
        public async Task HostRequests_WithoutAHandler_AreMethodNotFound()
        {
            using var f = new Fixture();
            await Bounded(f.Session.StartAsync());
            f.Process.SendRequest(5, "host/getSecret", new { name = "x" });
            Assert.True(await FakeSidecarProcess.WaitUntilAsync(() => f.Process.Responses.Count == 1));
            Assert.Equal(JsonRpcErrorCodes.MethodNotFound, f.Process.Responses.Single().Error!.Code);
        }

        [Fact]
        public async Task HandlerExceptions_BecomeInternalErrors_AndAreLoggedRedacted()
        {
            var handler = new RecordingHandler { OnRequest = (_, _) => throw new InvalidOperationException("kaboom token=abcd") };
            using var f = new Fixture(handler: handler);
            await Bounded(f.Session.StartAsync());
            f.Process.SendRequest(6, "host/notify", new { message = "x" });
            Assert.True(await FakeSidecarProcess.WaitUntilAsync(() => f.Process.Responses.Count == 1));
            var error = f.Process.Responses.Single().Error!;
            Assert.Equal(JsonRpcErrorCodes.InternalError, error.Code);
            Assert.DoesNotContain("kaboom", error.Message);
            Assert.False(f.Process.HasExited);
        }

        [Fact]
        public async Task SlowHandlers_TimeOut()
        {
            var handler = new RecordingHandler
            {
                OnRequest = async (_, ct) =>
                {
                    await Task.Delay(Timeout.Infinite, ct);
                    return SidecarHostReply.Ok();
                }
            };
            using var f = new Fixture(FakeSidecar.FastOptions(hostRequestTimeoutMs: 200), handler);
            await Bounded(f.Session.StartAsync());
            f.Process.SendRequest(7, "host/writeWorkspaceFile", new { relativePath = "a" });
            Assert.True(await FakeSidecarProcess.WaitUntilAsync(() => f.Process.Responses.Count == 1));
            Assert.Equal(JsonRpcErrorCodes.Timeout, f.Process.Responses.Single().Error!.Code);
        }

        [Fact]
        public async Task TooManyConcurrentHostRequests_AreRateLimited()
        {
            var gate = new TaskCompletionSource<SidecarHostReply>(TaskCreationOptions.RunContinuationsAsynchronously);
            var handler = new RecordingHandler { OnRequest = (_, _) => gate.Task };
            using var f = new Fixture(FakeSidecar.FastOptions(maxConcurrentHostRequests: 2), handler);
            await Bounded(f.Session.StartAsync());
            for (var i = 1; i <= 3; i++) f.Process.SendRequest(i, "host/notify", new { message = "x" });
            Assert.True(await FakeSidecarProcess.WaitUntilAsync(() => f.Process.Responses.Count == 1));
            Assert.Equal(JsonRpcErrorCodes.RateLimited, f.Process.Responses.Single().Error!.Code);
            gate.SetResult(SidecarHostReply.Ok());
            Assert.True(await FakeSidecarProcess.WaitUntilAsync(() => f.Process.Responses.Count == 3));
        }

        [Fact]
        public async Task Notifications_GoToTheHandler()
        {
            var handler = new RecordingHandler();
            using var f = new Fixture(handler: handler);
            await Bounded(f.Session.StartAsync());
            f.Process.SendNotification("host/log", new { level = "info", message = "hello" });
            Assert.True(await FakeSidecarProcess.WaitUntilAsync(() => handler.Notifications.Count == 1));
            Assert.Equal("host/log", handler.Notifications.Single().Method);
        }

        #endregion

        #region Stderr

        [Fact]
        public async Task StderrTail_IsSanitizedAndRedacted()
        {
            using var f = new Fixture(secrets: () => new[] { "my-known-secret-42" });
            await Bounded(f.Session.StartAsync());
            f.Process.WriteStderr("using my-known-secret-42\nAuthorization: Bearer ghp_abcdefghijklmnopqrstuvwxyz0123456789\nbell\u0007char\n");
            Assert.True(await FakeSidecarProcess.WaitUntilAsync(() => f.Session.GetStderrTail().Count == 3));
            var tail = f.Session.GetStderrTail();
            Assert.DoesNotContain(tail, l => l.Contains("my-known-secret-42"));
            Assert.DoesNotContain(tail, l => l.Contains("ghp_abcdefghijklmnopqrstuvwxyz0123456789"));
            Assert.DoesNotContain(tail, l => l.Contains('\u0007'));
        }

        [Fact]
        public void StderrRing_KeepsOnlyTheLastBytes()
        {
            var ring = new SidecarSession.StderrRing(256);
            var data = Encoding.UTF8.GetBytes(string.Concat(Enumerable.Range(0, 100).Select(i => $"l{i:000}\n")));
            ring.Append(data, data.Length);
            Assert.Equal(256, ring.Count);
            var text = ring.Snapshot();
            Assert.EndsWith("l099\n", text);
            Assert.DoesNotContain("l000", text);
        }

        [Fact]
        public void StderrRing_HandlesAppendsLargerThanCapacity()
        {
            var ring = new SidecarSession.StderrRing(256);
            var data = Encoding.UTF8.GetBytes(new string('a', 1000) + "END");
            ring.Append(data, data.Length);
            Assert.EndsWith("END", ring.Snapshot());
            Assert.Equal(256, ring.Snapshot().Length);
        }

        [Fact]
        public void TailLines_ReturnsTheLastNonBlankLines()
        {
            Assert.Equal(new[] { "c", "d" }, SidecarSession.TailLines("a\r\nb\n\nc\nd\n", 2));
            Assert.Empty(SidecarSession.TailLines("", 5));
        }

        #endregion

        #region SidecarHost

        private static (SidecarHost Host, FakeProcessLauncher Launcher, FakeSidecarFileSystem Files) NewHost(Func<DateTimeOffset>? clock = null)
        {
            var launcher = new FakeProcessLauncher();
            launcher.Configure = p => p.Responders["importer/import"] = _ => new { mermaid = "ok" };
            var files = FakeSidecar.FileSystemWithEntry();
            var host = new SidecarHost(launcher, new SidecarHostOptions
            {
                PluginDataRoot = FakeSidecar.DataRoot,
                AppVersion = "1.9.0",
                FileSystem = files,
                RequireExeExtension = false,
                SessionDefaults = FakeSidecar.FastOptions()
            }, clock: clock);
            return (host, launcher, files);
        }

        private static Task<SidecarCallResult> HostImport(ISidecarHost host, PluginDescriptor descriptor, IReadOnlyCollection<string>? granted = null) =>
            host.InvokeAsync(descriptor, "importer/import", new { id = "imp", text = "x" }, granted);

        [Fact]
        public async Task Host_StartsOneSessionPerPlugin()
        {
            var (host, launcher, _) = NewHost();
            using (host)
            {
                var descriptor = FakeSidecar.Descriptor();
                Assert.True((await Bounded(HostImport(host, descriptor))).IsSuccess);
                Assert.True((await Bounded(HostImport(host, descriptor))).IsSuccess);
                Assert.Single(launcher.Launches);
                Assert.Equal(new[] { FakeSidecar.PluginId }, host.RunningPluginIds);
                Assert.Equal(SidecarSessionState.Running, host.GetState(FakeSidecar.PluginId));
            }
        }

        [Fact]
        public async Task Host_RestartsWhenTheContentHashChanges()
        {
            var (host, launcher, _) = NewHost();
            using (host)
            {
                await Bounded(HostImport(host, FakeSidecar.Descriptor(hash: "hash-1")));
                var first = launcher.Last!;
                await Bounded(HostImport(host, FakeSidecar.Descriptor(hash: "hash-2")));
                Assert.Equal(2, launcher.Launches.Count);
                Assert.True(first.HasExited);
            }
        }

        [Theory]
        [InlineData(PluginState.Disabled, SidecarErrorCodes.Disabled)]
        [InlineData(PluginState.NeedsReview, SidecarErrorCodes.Disabled)]
        [InlineData(PluginState.BlockedByStorePolicy, SidecarErrorCodes.Disabled)]
        [InlineData(PluginState.Suspended, SidecarErrorCodes.Suspended)]
        [InlineData(PluginState.Invalid, SidecarErrorCodes.Disabled)]
        public async Task Host_RefusesPluginsThatMayNotRun(PluginState state, string code)
        {
            var (host, launcher, _) = NewHost();
            using (host)
            {
                var result = await Bounded(HostImport(host, FakeSidecar.Descriptor(state: state)));
                Assert.Equal(code, result.Error!.Code);
                Assert.Empty(launcher.Launches);
            }
        }

        [Fact]
        public async Task Host_RefusesWebPlugins_AndInvalidLaunchSpecs()
        {
            var (host, launcher, _) = NewHost();
            using (host)
            {
                var web = await Bounded(HostImport(host, FakeSidecar.Descriptor(FakeSidecar.Manifest(tier: PluginTier.Web, entry: "main.js"))));
                Assert.Equal(SidecarErrorCodes.InvalidLaunch, web.Error!.Code);
                var escape = await Bounded(HostImport(host, FakeSidecar.Descriptor(FakeSidecar.Manifest(entry: "../evil.exe"))));
                Assert.Equal(SidecarErrorCodes.InvalidLaunch, escape.Error!.Code);
                Assert.Empty(launcher.Launches);
            }
        }

        [Fact]
        public async Task Host_SendsOnlyGrantedManifestPermissions()
        {
            var (host, launcher, _) = NewHost();
            using (host)
            {
                var manifest = FakeSidecar.Manifest(permissions: new[] { "document.read", "files.import", "document.write" });
                await Bounded(HostImport(host, FakeSidecar.Descriptor(manifest), new[] { "document.read", "secrets", "files.import" }));
                var init = launcher.Last!.RequestsFor("initialize").Single();
                var granted = init.Params!.Value.GetProperty("grantedPermissions").EnumerateArray().Select(e => e.GetString()).ToList();
                Assert.Equal(new[] { "document.read", "files.import" }, granted);
            }
        }

        [Fact]
        public async Task Host_KillAll_StopsEverySidecar()
        {
            var (host, launcher, files) = NewHost();
            var otherId = "com.example.other";
            var otherFolder = System.IO.Path.Combine(FakeSidecar.Root, "plugins", otherId);
            files.AddFile(System.IO.Path.Combine(otherFolder, "bin", "tool.exe"), "MZ");
            await Bounded(HostImport(host, FakeSidecar.Descriptor()));
            await Bounded(HostImport(host, FakeSidecar.Descriptor(FakeSidecar.Manifest(id: otherId), folder: otherFolder)));
            Assert.Equal(2, host.RunningPluginIds.Count);
            host.KillAll();
            Assert.All(launcher.Processes, p => Assert.True(p.HasExited));
            Assert.Empty(host.RunningPluginIds);
            host.Dispose();
            var afterDispose = await Bounded(HostImport(host, FakeSidecar.Descriptor()));
            Assert.Equal(SidecarErrorCodes.Stopped, afterDispose.Error!.Code);
        }

        [Fact]
        public async Task Host_Kill_StopsOnePlugin_AndForwardsFaults()
        {
            var (host, launcher, _) = NewHost();
            using (host)
            {
                var faults = new List<SidecarFaultEventArgs>();
                host.Faulted += (_, e) => faults.Add(e);
                await Bounded(HostImport(host, FakeSidecar.Descriptor()));
                launcher.Last!.Exit(9);
                Assert.True(await FakeSidecarProcess.WaitUntilAsync(() => faults.Count == 1));
                Assert.Equal(FakeSidecar.PluginId, faults[0].PluginId);
                host.Kill(FakeSidecar.PluginId);
                Assert.Equal(SidecarSessionState.NotStarted, host.GetState(FakeSidecar.PluginId));
            }
        }

        [Fact]
        public async Task Host_StopIdle_StopsOnlyIdleSidecars()
        {
            var clock = new ManualClock();
            var (host, launcher, _) = NewHost(() => clock.Now);
            using (host)
            {
                await Bounded(HostImport(host, FakeSidecar.Descriptor()));
                Assert.Equal(0, await Bounded(host.StopIdleAsync()));
                clock.Advance(TimeSpan.FromMinutes(6));
                Assert.Equal(1, await Bounded(host.StopIdleAsync()));
                Assert.True(launcher.Last!.HasExited);
            }
        }

        #endregion
    }
}
