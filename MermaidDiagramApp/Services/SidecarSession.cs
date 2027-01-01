using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using MermaidDiagramApp.Models;
using MermaidDiagramApp.Services.Logging;

namespace MermaidDiagramApp.Services
{
    /// <summary>Lifecycle state of one sidecar session.</summary>
    public enum SidecarSessionState { NotStarted, Starting, Running, Stopping, Stopped, Faulted, Suspended }

    /// <summary>Stable error codes of <see cref="SidecarCallResult"/>.</summary>
    public static class SidecarErrorCodes
    {
        public const string Disabled = "disabled";
        public const string InvalidLaunch = "launch-invalid";
        public const string StartFailed = "start-failed";
        public const string HandshakeFailed = "handshake-failed";
        public const string Exited = "sidecar-exited";
        public const string Timeout = "timeout";
        public const string ProtocolError = "protocol-error";
        public const string TooLarge = "too-large";
        public const string Suspended = "suspended";
        public const string Cancelled = "cancelled";
        public const string Stopped = "stopped";
        public const string NotSupported = "not-supported";
        public const string Remote = "remote-error";
    }

    /// <summary>An error from a sidecar call. <see cref="RpcCode"/> is set for errors the sidecar returned.</summary>
    public sealed record SidecarError(string Code, string Message, int? RpcCode = null, JsonElement? Data = null);

    /// <summary>Outcome of a sidecar call: a (detached) JSON result or an error.</summary>
    public sealed record SidecarCallResult(JsonElement? Result, SidecarError? Error)
    {
        public bool IsSuccess => Error == null;
        public static SidecarCallResult Ok(JsonElement? result) => new(result, null);
        public static SidecarCallResult Fail(string code, string message, int? rpcCode = null, JsonElement? data = null) =>
            new(null, new SidecarError(code, message, rpcCode, data));
    }

    /// <summary>Contribution ids a sidecar reported in its <c>initialize</c> result (always ⊆ the manifest).</summary>
    public sealed record SidecarCapabilities(
        IReadOnlyList<string> Importers, IReadOnlyList<string> Exporters,
        IReadOnlyList<string> Linters, IReadOnlyList<string> Commands)
    {
        public static SidecarCapabilities Empty { get; } = new(Array.Empty<string>(), Array.Empty<string>(), Array.Empty<string>(), Array.Empty<string>());
    }

    /// <summary>Reply to a sidecar → host request: a result or a JSON-RPC error.</summary>
    public sealed record SidecarHostReply(JsonElement? Result, JsonRpcError? Error)
    {
        public static SidecarHostReply Ok(object? result = null) => new(JsonRpcSerializer.ToElement(result), null);
        public static SidecarHostReply Fail(int code, string message) => new(null, new JsonRpcError(code, message));
    }

    /// <summary>Handles sidecar → host traffic (implemented by <see cref="SidecarPermissionMediator"/>).</summary>
    public interface ISidecarRequestHandler
    {
        Task<SidecarHostReply> HandleRequestAsync(string pluginId, JsonRpcRequest request, CancellationToken cancellationToken);
        void HandleNotification(string pluginId, JsonRpcNotification notification);
    }

    /// <summary>Raised when a session records a fault.</summary>
    public sealed class SidecarFaultEventArgs : EventArgs
    {
        public SidecarFaultEventArgs(string pluginId, string code, string message, bool suspended, DateTimeOffset at)
        {
            PluginId = pluginId;
            Code = code;
            Message = message;
            Suspended = suspended;
            At = at;
        }

        public string PluginId { get; }
        public string Code { get; }
        public string Message { get; }
        public bool Suspended { get; }
        public DateTimeOffset At { get; }
    }

    /// <summary>
    /// Fault accounting (spec §3.7.1): <see cref="MaxFaults"/> faults within <see cref="Window"/>
    /// (3 in 10 minutes) suspend the plugin until <see cref="Reset"/> (Reload / app restart).
    /// </summary>
    public sealed class SidecarFaultPolicy
    {
        private readonly List<DateTimeOffset> _faults = new();
        private readonly object _lock = new();

        public SidecarFaultPolicy(int maxFaults = 3, TimeSpan? window = null)
        {
            MaxFaults = System.Math.Max(1, maxFaults);
            Window = window ?? TimeSpan.FromMinutes(10);
        }

        public int MaxFaults { get; }
        public TimeSpan Window { get; }
        public bool IsSuspended { get; private set; }

        /// <summary>Records a fault; true when this fault (or an earlier one) suspended the plugin.</summary>
        public bool RecordFault(DateTimeOffset now)
        {
            lock (_lock)
            {
                _faults.Add(now);
                _faults.RemoveAll(t => now - t > Window || t > now);
                if (_faults.Count >= MaxFaults) IsSuspended = true;
                return IsSuspended;
            }
        }

        /// <summary>Faults inside the window ending at <paramref name="now"/>.</summary>
        public int CountInWindow(DateTimeOffset now)
        {
            lock (_lock)
            {
                return _faults.Count(t => now - t <= Window && t <= now);
            }
        }

        public void Reset()
        {
            lock (_lock)
            {
                _faults.Clear();
                IsSuspended = false;
            }
        }
    }

    /// <summary>Tunables of a <see cref="SidecarSession"/> (defaults from spec §3.7 / §8.2).</summary>
    public sealed class SidecarSessionOptions
    {
        public TimeSpan StartupTimeout { get; init; } = TimeSpan.FromSeconds(5);

        /// <summary>Per-request timeout; null → the manifest's <c>requestTimeoutMs</c>.</summary>
        public TimeSpan? RequestTimeout { get; init; }

        public TimeSpan IdleTimeout { get; init; } = TimeSpan.FromMinutes(5);

        /// <summary>How often the idle timer checks; null disables the timer (callers use <see cref="SidecarSession.CheckIdleAsync"/>).</summary>
        public TimeSpan? IdleCheckInterval { get; init; } = TimeSpan.FromSeconds(30);

        public TimeSpan ShutdownGrace { get; init; } = TimeSpan.FromSeconds(2);
        public TimeSpan HostRequestTimeout { get; init; } = TimeSpan.FromMinutes(2);

        /// <summary>Budget to wait for buffered stdout after the process exits, before failing pending calls.</summary>
        public TimeSpan ExitDrainTimeout { get; init; } = TimeSpan.FromSeconds(1);

        public int MaxLineBytes { get; init; } = JsonRpcLineReader.DefaultMaxLineBytes;
        public long MaxResponseBytes { get; init; } = 16L * 1024 * 1024;
        public long MaxOutputBytesPerWindow { get; init; } = 64L * 1024 * 1024;
        public int StderrRingBytes { get; init; } = 64 * 1024;
        public int CrashLogLines { get; init; } = 20;
        public int MaxConcurrentHostRequests { get; init; } = 8;
        public int MaxFaults { get; init; } = 3;
        public TimeSpan FaultWindow { get; init; } = TimeSpan.FromMinutes(10);

        public string AppVersion { get; init; } = "0.0.0";
        public string Locale { get; init; } = "en-US";
        public bool IsDark { get; init; }

        /// <summary>Permissions the user granted (sent in <c>initialize</c>).</summary>
        public IReadOnlyList<string> GrantedPermissions { get; init; } = Array.Empty<string>();
    }

    /// <summary>
    /// One sidecar plugin's JSON-RPC session (spec §3.7): lazy start on the first call with a
    /// 5 s startup budget including the <c>initialize</c> handshake (capabilities must be ⊆ the
    /// manifest contributions), request correlation with increasing integer ids, per-request
    /// timeout → <c>$/cancelRequest</c> → kill, output caps (line, response, per-window total),
    /// a 64 KB stderr ring (redacted; last 20 lines logged on crash), unexpected exit → pending calls
    /// fail with <c>sidecar-exited (code N)</c>, fault accounting (3 in 10 minutes → suspended),
    /// graceful idle stop (<c>shutdown</c> → <c>exit</c> → wait → kill) and a synchronous kill on
    /// dispose. Sidecar → host requests go to an <see cref="ISidecarRequestHandler"/>. Every await
    /// is bounded by a timeout.
    /// </summary>
    public sealed class SidecarSession : IDisposable
    {
        public const string InitializeMethod = "initialize";
        public const string ShutdownMethod = "shutdown";
        public const string ExitNotification = "exit";
        public const string CancelRequestNotification = "$/cancelRequest";

        /// <summary>Host → sidecar methods callers may use, and the capability kind each needs.</summary>
        public static IReadOnlyDictionary<string, PluginContributionKind> CallableMethods { get; } =
            new Dictionary<string, PluginContributionKind>(StringComparer.Ordinal)
            {
                ["importer/import"] = PluginContributionKind.Importer,
                ["exporter/export"] = PluginContributionKind.Exporter,
                ["linter/lint"] = PluginContributionKind.Linter,
                ["command/run"] = PluginContributionKind.Command
            };

        private static readonly UTF8Encoding Utf8NoBom = new(false);

        private readonly PluginDescriptor _descriptor;
        private readonly PluginManifest _manifest;
        private readonly SidecarLaunchSpec _spec;
        private readonly IProcessLauncher _launcher;
        private readonly SidecarSessionOptions _options;
        private readonly ISidecarRequestHandler? _handler;
        private readonly Func<DateTimeOffset> _clock;
        private readonly Action<string>? _log;
        private readonly Func<IEnumerable<string>>? _knownSecrets;
        private readonly SidecarFaultPolicy _faults;
        private readonly SemaphoreSlim _gate = new(1, 1);
        private readonly Timer? _idleTimer;
        private ProcessRun? _current;
        private long _nextId;
        private int _disposed;
        private int _idleCheckRunning;
        private SidecarSessionState _state = SidecarSessionState.NotStarted;
        private DateTimeOffset _lastActivity;
        private string _lastStderrTail = string.Empty;

        public SidecarSession(
            PluginDescriptor descriptor,
            SidecarLaunchSpec spec,
            IProcessLauncher launcher,
            SidecarSessionOptions? options = null,
            ISidecarRequestHandler? handler = null,
            Func<DateTimeOffset>? clock = null,
            Action<string>? log = null,
            Func<IEnumerable<string>>? knownSecrets = null)
        {
            _descriptor = descriptor ?? throw new ArgumentNullException(nameof(descriptor));
            _manifest = descriptor.Manifest ?? throw new ArgumentException("The descriptor has no manifest.", nameof(descriptor));
            _spec = spec ?? throw new ArgumentNullException(nameof(spec));
            _launcher = launcher ?? throw new ArgumentNullException(nameof(launcher));
            _options = options ?? new SidecarSessionOptions();
            _handler = handler;
            _clock = clock ?? (() => DateTimeOffset.UtcNow);
            _log = log;
            _knownSecrets = knownSecrets;
            _faults = new SidecarFaultPolicy(_options.MaxFaults, _options.FaultWindow);
            _lastActivity = _clock();
            if (_options.IdleCheckInterval is { } interval && interval > TimeSpan.Zero)
            {
                _idleTimer = new Timer(_ => _ = CheckIdleAsync(), null, interval, interval);
            }
        }

        public string PluginId => _manifest.Id;
        public PluginDescriptor Descriptor => _descriptor;

        /// <summary>Content hash the session was created for (a change means the files changed: restart).</summary>
        public string? ContentHash => _descriptor.ContentHash;

        public SidecarSessionState State => _faults.IsSuspended ? SidecarSessionState.Suspended : _state;
        public bool IsRunning => _current != null && State == SidecarSessionState.Running;
        public SidecarCapabilities Capabilities { get; private set; } = SidecarCapabilities.Empty;
        public int? LastExitCode { get; private set; }
        public int StartCount { get; private set; }
        public SidecarFaultPolicy Faults => _faults;
        public DateTimeOffset LastActivity => _lastActivity;

        /// <summary>Number of calls waiting for a response on the current process.</summary>
        public int PendingCount => _current?.Pending.Count ?? 0;

        /// <summary>Effective request timeout.</summary>
        public TimeSpan RequestTimeout => _options.RequestTimeout ?? TimeSpan.FromMilliseconds(_spec.RequestTimeoutMs);

        public event EventHandler<SidecarFaultEventArgs>? Faulted;

        /// <summary>Last stderr lines of the running (or last crashed) process, sanitized and redacted.</summary>
        public IReadOnlyList<string> GetStderrTail(int maxLines = 20)
        {
            var text = _current?.Stderr.Snapshot() ?? _lastStderrTail;
            return TailLines(text, maxLines).Select(Redact).ToList();
        }

        /// <summary>Sanitizes and redacts one diagnostic line (control characters, known secrets, secret patterns).</summary>
        public string Redact(string? line) =>
            AiSecretRedactor.Redact(StripControlCharacters(LogSanitizer.Sanitize(line, 500)), _knownSecrets?.Invoke());

        /// <summary>Replaces control characters (including line breaks and bidi-free C0/C1 codes) with spaces so a line can't forge log entries.</summary>
        public static string StripControlCharacters(string? text)
        {
            if (string.IsNullOrEmpty(text)) return string.Empty;
            var hasControl = false;
            foreach (var ch in text)
            {
                if (char.IsControl(ch))
                {
                    hasControl = true;
                    break;
                }
            }
            if (!hasControl) return text;
            var builder = new StringBuilder(text.Length);
            foreach (var ch in text) builder.Append(char.IsControl(ch) ? ' ' : ch);
            return builder.ToString();
        }

        #region Calls

        /// <summary>
        /// Calls a host → sidecar method (<see cref="CallableMethods"/>), starting the sidecar first if
        /// needed. <paramref name="parameters"/> must be an object whose <c>id</c> names a contribution
        /// the sidecar registered. Never throws (except for disposal races, reported as errors).
        /// </summary>
        public async Task<SidecarCallResult> CallAsync(string method, object? parameters, CancellationToken cancellationToken = default)
        {
            if (Volatile.Read(ref _disposed) == 1) return SidecarCallResult.Fail(SidecarErrorCodes.Stopped, "The plugin was stopped.");
            if (_faults.IsSuspended) return SuspendedResult();
            if (method == null || !CallableMethods.TryGetValue(method, out var kind))
                return SidecarCallResult.Fail(SidecarErrorCodes.NotSupported, $"'{method}' isn't a sidecar method the app can call.");

            JsonElement? element;
            try
            {
                element = JsonRpcSerializer.ToElement(parameters);
            }
            catch (Exception ex) when (ex is NotSupportedException or JsonException or ArgumentException or InvalidOperationException)
            {
                return SidecarCallResult.Fail(SidecarErrorCodes.NotSupported, "The call parameters couldn't be serialized.");
            }
            if (element is not { ValueKind: JsonValueKind.Object } p ||
                !p.TryGetProperty("id", out var idProperty) || idProperty.ValueKind != JsonValueKind.String)
                return SidecarCallResult.Fail(SidecarErrorCodes.NotSupported, "The call needs a contribution 'id'.");
            var contributionId = idProperty.GetString() ?? string.Empty;
            if (!ManifestIds(kind).Contains(contributionId, StringComparer.Ordinal))
                return SidecarCallResult.Fail(SidecarErrorCodes.NotSupported, $"The plugin doesn't declare '{contributionId}'.");

            _lastActivity = _clock();
            var (run, startError) = await EnsureStartedAsync(cancellationToken).ConfigureAwait(false);
            if (run == null) return startError!;

            if (!CapabilityIds(kind).Contains(contributionId, StringComparer.Ordinal))
                return SidecarCallResult.Fail(SidecarErrorCodes.NotSupported, $"The plugin didn't register '{contributionId}'.");

            var result = await SendRequestAsync(run, method, element, RequestTimeout, cancellationToken, recordTimeoutFault: true).ConfigureAwait(false);
            _lastActivity = _clock();
            return result;
        }

        private SidecarCallResult SuspendedResult() =>
            SidecarCallResult.Fail(SidecarErrorCodes.Suspended, "The plugin failed repeatedly and was suspended. Reload it to try again.");

        private IEnumerable<string> ManifestIds(PluginContributionKind kind) => kind switch
        {
            PluginContributionKind.Importer => _manifest.Contributes.Importers.Select(c => c.Id),
            PluginContributionKind.Exporter => _manifest.Contributes.Exporters.Select(c => c.Id),
            PluginContributionKind.Linter => _manifest.Contributes.Linters.Select(c => c.Id),
            PluginContributionKind.Command => _manifest.Contributes.Commands.Select(c => c.Id),
            _ => Enumerable.Empty<string>()
        };

        private IEnumerable<string> CapabilityIds(PluginContributionKind kind) => kind switch
        {
            PluginContributionKind.Importer => Capabilities.Importers,
            PluginContributionKind.Exporter => Capabilities.Exporters,
            PluginContributionKind.Linter => Capabilities.Linters,
            PluginContributionKind.Command => Capabilities.Commands,
            _ => Enumerable.Empty<string>()
        };

        /// <summary>Starts the sidecar (if not running) and completes the handshake. Useful for "warm up".</summary>
        public async Task<SidecarCallResult> StartAsync(CancellationToken cancellationToken = default)
        {
            var (run, error) = await EnsureStartedAsync(cancellationToken).ConfigureAwait(false);
            return run != null ? SidecarCallResult.Ok(null) : error!;
        }

        private async Task<(ProcessRun? Run, SidecarCallResult? Error)> EnsureStartedAsync(CancellationToken cancellationToken)
        {
            var existing = _current;
            if (existing != null && !existing.IsFinished && _state == SidecarSessionState.Running) return (existing, null);

            var gateBudget = _options.StartupTimeout + _options.ShutdownGrace + _options.ShutdownGrace;
            bool entered;
            try
            {
                entered = await _gate.WaitAsync(gateBudget, cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return (null, SidecarCallResult.Fail(SidecarErrorCodes.Cancelled, "The call was cancelled."));
            }
            catch (ObjectDisposedException)
            {
                return (null, SidecarCallResult.Fail(SidecarErrorCodes.Stopped, "The plugin was stopped."));
            }
            if (!entered) return (null, SidecarCallResult.Fail(SidecarErrorCodes.Timeout, "The plugin is busy starting or stopping. Try again."));

            try
            {
                existing = _current;
                if (existing != null && !existing.IsFinished && _state == SidecarSessionState.Running) return (existing, null);
                if (Volatile.Read(ref _disposed) == 1) return (null, SidecarCallResult.Fail(SidecarErrorCodes.Stopped, "The plugin was stopped."));
                if (_faults.IsSuspended) return (null, SuspendedResult());

                _state = SidecarSessionState.Starting;
                var startedAt = DateTimeOffset.UtcNow;
                ISidecarProcess process;
                try
                {
                    process = _launcher.Start(_spec);
                }
                catch (Exception ex)
                {
                    var message = "The plugin couldn't be started: " + Redact(ex.Message);
                    _state = SidecarSessionState.Faulted;
                    RecordFault(SidecarErrorCodes.StartFailed, message);
                    return (null, SidecarCallResult.Fail(SidecarErrorCodes.StartFailed, message));
                }

                StartCount++;
                var run = new ProcessRun(process, _options.StderrRingBytes);
                _current = run;
                run.Reader = Task.Run(() => ReadStdoutAsync(run));
                run.ErrorReader = Task.Run(() => ReadStderrAsync(run));
                run.ExitWatcher = Task.Run(() => WatchExitAsync(run));

                var remaining = _options.StartupTimeout - (DateTimeOffset.UtcNow - startedAt);
                if (remaining < TimeSpan.FromMilliseconds(1)) remaining = TimeSpan.FromMilliseconds(1);
                var initParams = new Dictionary<string, object?>
                {
                    ["protocolVersion"] = SidecarLaunchSpec.ProtocolVersion,
                    ["appVersion"] = _options.AppVersion,
                    ["pluginId"] = _manifest.Id,
                    ["grantedPermissions"] = _options.GrantedPermissions.ToArray(),
                    ["locale"] = _options.Locale,
                    ["isDark"] = _options.IsDark
                };
                var init = await SendRequestAsync(run, InitializeMethod, JsonRpcSerializer.ToElement(initParams), remaining,
                    cancellationToken, recordTimeoutFault: false).ConfigureAwait(false);
                if (!init.IsSuccess)
                {
                    if (init.Error!.Code == SidecarErrorCodes.Cancelled)
                    {
                        KillRun(run, SidecarErrorCodes.Cancelled, "The call was cancelled.");
                        _state = SidecarSessionState.Stopped;
                        return (null, init);
                    }
                    var message = init.Error.Code == SidecarErrorCodes.Timeout
                        ? $"The plugin didn't finish starting within {_options.StartupTimeout.TotalSeconds:0.#} s."
                        : "The plugin didn't complete the handshake: " + init.Error.Message;
                    KillRun(run, SidecarErrorCodes.HandshakeFailed, message);
                    _state = SidecarSessionState.Faulted;
                    if (init.Error.Code is not (SidecarErrorCodes.Exited or SidecarErrorCodes.ProtocolError))
                        RecordFault(SidecarErrorCodes.HandshakeFailed, message);
                    return (null, SidecarCallResult.Fail(SidecarErrorCodes.HandshakeFailed, message));
                }

                if (!TryReadCapabilities(init.Result, out var capabilities, out var capabilityError))
                {
                    var message = "The plugin's handshake is invalid: " + capabilityError;
                    KillRun(run, SidecarErrorCodes.ProtocolError, message);
                    _state = SidecarSessionState.Faulted;
                    RecordFault(SidecarErrorCodes.ProtocolError, message);
                    return (null, SidecarCallResult.Fail(SidecarErrorCodes.ProtocolError, message));
                }

                Capabilities = capabilities;
                _state = SidecarSessionState.Running;
                _lastActivity = _clock();
                _log?.Invoke($"Sidecar {PluginId} started (pid {process.ProcessId}).");
                return (run, null);
            }
            finally
            {
                try
                {
                    _gate.Release();
                }
                catch (ObjectDisposedException)
                {
                    // Disposed while starting
                }
            }
        }

        /// <summary>
        /// Validates an <c>initialize</c> result: <c>protocolVersion</c> 1 and optional
        /// <c>capabilities.{importers,exporters,linters,commands}</c> string arrays, each ⊆ the
        /// manifest contributions of that kind.
        /// </summary>
        internal bool TryReadCapabilities(JsonElement? result, out SidecarCapabilities capabilities, out string error)
        {
            capabilities = SidecarCapabilities.Empty;
            error = string.Empty;
            if (result is not { ValueKind: JsonValueKind.Object } root)
            {
                error = "the initialize result must be an object.";
                return false;
            }
            if (!root.TryGetProperty("protocolVersion", out var version) || version.ValueKind != JsonValueKind.Number ||
                !version.TryGetInt32(out var v) || v != SidecarLaunchSpec.ProtocolVersion)
            {
                error = "protocolVersion must be 1.";
                return false;
            }
            var lists = new Dictionary<PluginContributionKind, List<string>>
            {
                [PluginContributionKind.Importer] = new(),
                [PluginContributionKind.Exporter] = new(),
                [PluginContributionKind.Linter] = new(),
                [PluginContributionKind.Command] = new()
            };
            if (root.TryGetProperty("capabilities", out var caps) && caps.ValueKind != JsonValueKind.Null)
            {
                if (caps.ValueKind != JsonValueKind.Object)
                {
                    error = "capabilities must be an object.";
                    return false;
                }
                foreach (var (name, kind) in new[]
                {
                    ("importers", PluginContributionKind.Importer), ("exporters", PluginContributionKind.Exporter),
                    ("linters", PluginContributionKind.Linter), ("commands", PluginContributionKind.Command)
                })
                {
                    if (!caps.TryGetProperty(name, out var array) || array.ValueKind == JsonValueKind.Null) continue;
                    if (array.ValueKind != JsonValueKind.Array)
                    {
                        error = $"capabilities.{name} must be a list of ids.";
                        return false;
                    }
                    var declared = new HashSet<string>(ManifestIds(kind), StringComparer.Ordinal);
                    foreach (var item in array.EnumerateArray())
                    {
                        if (item.ValueKind != JsonValueKind.String)
                        {
                            error = $"capabilities.{name} must be a list of ids.";
                            return false;
                        }
                        var id = item.GetString() ?? string.Empty;
                        if (!declared.Contains(id))
                        {
                            error = $"'{LogSanitizer.Sanitize(id, 60)}' in capabilities.{name} isn't declared in plugin.json.";
                            return false;
                        }
                        if (!lists[kind].Contains(id, StringComparer.Ordinal)) lists[kind].Add(id);
                    }
                }
            }
            capabilities = new SidecarCapabilities(
                lists[PluginContributionKind.Importer], lists[PluginContributionKind.Exporter],
                lists[PluginContributionKind.Linter], lists[PluginContributionKind.Command]);
            return true;
        }

        private async Task<SidecarCallResult> SendRequestAsync(ProcessRun run, string method, JsonElement? parameters,
            TimeSpan timeout, CancellationToken cancellationToken, bool recordTimeoutFault)
        {
            var id = Interlocked.Increment(ref _nextId);
            var completion = new TaskCompletionSource<JsonRpcResponse>(TaskCreationOptions.RunContinuationsAsynchronously);
            if (run.Pending.IsEmpty) Interlocked.Exchange(ref run.WindowBytes, 0);
            run.Pending[id] = completion;
            if (run.IsFinished)
            {
                run.Pending.TryRemove(id, out _);
                return run.FinishError ?? SidecarCallResult.Fail(SidecarErrorCodes.Stopped, "The plugin was stopped.");
            }

            var line = JsonRpcSerializer.SerializeRequest(JsonRpcId.FromNumber(id), method, parameters);
            var written = await WriteLineAsync(run, line, timeout).ConfigureAwait(false);
            if (!written)
            {
                run.Pending.TryRemove(id, out _);
                if (run.IsFinished) return run.FinishError ?? SidecarCallResult.Fail(SidecarErrorCodes.Stopped, "The plugin was stopped.");
                var message = "The plugin stopped reading its input.";
                KillRun(run, SidecarErrorCodes.ProtocolError, message);
                _state = SidecarSessionState.Faulted;
                RecordFault(SidecarErrorCodes.ProtocolError, message);
                return SidecarCallResult.Fail(SidecarErrorCodes.ProtocolError, message);
            }

            using var waitCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            var delay = Task.Delay(timeout, waitCts.Token);
            Task finished;
            try
            {
                finished = await Task.WhenAny(completion.Task, delay).ConfigureAwait(false);
            }
            finally
            {
                waitCts.Cancel();
            }

            if (finished == completion.Task)
            {
                var response = await completion.Task.ConfigureAwait(false);
                if (response.Error != null)
                {
                    var error = response.Error;
                    return error.Code switch
                    {
                        JsonRpcErrorCodes.TooLarge when response.Id == null => SidecarCallResult.Fail(SidecarErrorCodes.TooLarge, error.Message, error.Code),
                        _ when IsLocalFailure(response) => SidecarCallResult.Fail(LocalCode(response), error.Message),
                        _ => SidecarCallResult.Fail(SidecarErrorCodes.Remote, Redact(error.Message), error.Code, error.Data)
                    };
                }
                return SidecarCallResult.Ok(response.Result);
            }

            run.Pending.TryRemove(id, out _);
            // Tell the sidecar to stop working on it (best effort, bounded)
            await WriteLineAsync(run, JsonRpcSerializer.SerializeNotification(CancelRequestNotification, new { id }),
                TimeSpan.FromMilliseconds(250)).ConfigureAwait(false);

            if (cancellationToken.IsCancellationRequested)
            {
                return SidecarCallResult.Fail(SidecarErrorCodes.Cancelled, "The call was cancelled.");
            }

            var timeoutMessage = $"The plugin didn't answer '{method}' within {timeout.TotalSeconds:0.#} s.";
            if (recordTimeoutFault)
            {
                KillRun(run, SidecarErrorCodes.Timeout, timeoutMessage);
                _state = SidecarSessionState.Faulted;
                RecordFault(SidecarErrorCodes.Timeout, timeoutMessage);
            }
            return SidecarCallResult.Fail(SidecarErrorCodes.Timeout, timeoutMessage, JsonRpcErrorCodes.Timeout);
        }

        // Local failures (exit, kill, protocol) are delivered to pending calls as synthetic responses
        // with a null id and the reason in data.
        private static bool IsLocalFailure(JsonRpcResponse response) =>
            response.Id == null && response.Error?.Data is { ValueKind: JsonValueKind.String };

        private static string LocalCode(JsonRpcResponse response) => response.Error!.Data!.Value.GetString() ?? SidecarErrorCodes.Stopped;

        private static JsonRpcResponse LocalFailure(string code, string message) =>
            new(null, null, new JsonRpcError(JsonRpcErrorCodes.InternalError, message, JsonSerializer.SerializeToElement(code)));

        private async Task<bool> WriteLineAsync(ProcessRun run, string line, TimeSpan timeout)
        {
            if (run.IsFinished) return false;
            var bytes = Utf8NoBom.GetBytes(line + "\n");
            bool entered;
            try
            {
                entered = await run.WriteLock.WaitAsync(timeout).ConfigureAwait(false);
            }
            catch (ObjectDisposedException)
            {
                return false;
            }
            if (!entered) return false;
            try
            {
                if (run.IsFinished) return false;
                using var cts = new CancellationTokenSource(timeout);
                var write = WriteAndFlushAsync(run.Process.StandardInput, bytes, cts.Token);
                var done = await Task.WhenAny(write, Task.Delay(timeout + TimeSpan.FromMilliseconds(50))).ConfigureAwait(false);
                if (done != write)
                {
                    // Observe the abandoned write so it doesn't surface as an unobserved exception
                    _ = write.ContinueWith(t => _ = t.Exception, TaskScheduler.Default);
                    return false;
                }
                await write.ConfigureAwait(false);
                return true;
            }
            catch (Exception ex) when (ex is IOException or ObjectDisposedException or OperationCanceledException or InvalidOperationException or NotSupportedException)
            {
                return false;
            }
            finally
            {
                try
                {
                    run.WriteLock.Release();
                }
                catch (ObjectDisposedException)
                {
                    // Run torn down
                }
            }
        }

        private static async Task WriteAndFlushAsync(Stream stream, byte[] bytes, CancellationToken cancellationToken)
        {
            await stream.WriteAsync(bytes, cancellationToken).ConfigureAwait(false);
            await stream.FlushAsync(cancellationToken).ConfigureAwait(false);
        }

        #endregion

        #region Reader loops

        private async Task ReadStdoutAsync(ProcessRun run)
        {
            var reader = new JsonRpcLineReader(run.Process.StandardOutput, _options.MaxLineBytes);
            try
            {
                while (!run.IsFinished)
                {
                    var line = await reader.ReadLineAsync(run.Cts.Token).ConfigureAwait(false);
                    if (line.Status == JsonRpcLineStatus.EndOfStream) break;
                    if (line.Status == JsonRpcLineStatus.LineTooLong)
                    {
                        ProtocolViolation(run, $"The plugin wrote a line larger than {_options.MaxLineBytes / (1024 * 1024.0):0.#} MB.");
                        break;
                    }
                    if (line.Status == JsonRpcLineStatus.InvalidUtf8)
                    {
                        ProtocolViolation(run, "The plugin wrote output that isn't valid UTF-8.");
                        break;
                    }

                    var window = Interlocked.Add(ref run.WindowBytes, line.ByteCount);
                    if (window > _options.MaxOutputBytesPerWindow)
                    {
                        ProtocolViolation(run, "The plugin wrote too much output.");
                        break;
                    }

                    if (!JsonRpcSerializer.TryParse(line.Line, out var message, out var parseError, out var errorId))
                    {
                        ProtocolViolation(run, "The plugin sent an invalid JSON-RPC message: " + parseError!.Message);
                        break;
                    }
                    switch (message)
                    {
                        case JsonRpcResponse response:
                            DeliverResponse(run, response, line.ByteCount);
                            break;
                        case JsonRpcRequest request:
                            DispatchInbound(run, request);
                            break;
                        case JsonRpcNotification notification:
                            DeliverNotification(notification);
                            break;
                    }
                }
            }
            catch (Exception ex) when (ex is OperationCanceledException or IOException or ObjectDisposedException or InvalidOperationException)
            {
                // Process gone or run torn down
            }
        }

        private void DeliverResponse(ProcessRun run, JsonRpcResponse response, long byteCount)
        {
            if (response.Id is not { IsNumber: true } id)
            {
                _log?.Invoke($"Sidecar {PluginId} sent a response with an unknown id; ignored.");
                return;
            }
            if (!run.Pending.TryRemove(id.Number!.Value, out var completion))
            {
                // Late answer after a timeout/cancel
                return;
            }
            if (byteCount > _options.MaxResponseBytes)
            {
                completion.TrySetResult(new JsonRpcResponse(null, null, new JsonRpcError(JsonRpcErrorCodes.TooLarge,
                    $"The plugin's response is larger than {_options.MaxResponseBytes / (1024 * 1024)} MB.")));
                return;
            }
            completion.TrySetResult(response);
        }

        private void DeliverNotification(JsonRpcNotification notification)
        {
            if (_handler == null) return;
            try
            {
                _handler.HandleNotification(PluginId, notification);
            }
            catch (Exception ex)
            {
                _log?.Invoke($"Sidecar {PluginId} notification '{LogSanitizer.Sanitize(notification.Method, 60)}' failed: {Redact(ex.Message)}");
            }
        }

        private void DispatchInbound(ProcessRun run, JsonRpcRequest request)
        {
            if (Interlocked.Increment(ref run.InboundCount) > _options.MaxConcurrentHostRequests)
            {
                Interlocked.Decrement(ref run.InboundCount);
                _ = WriteLineAsync(run, JsonRpcSerializer.SerializeError(request.Id, JsonRpcErrorCodes.RateLimited, "Too many requests at once."),
                    _options.ShutdownGrace);
                return;
            }
            _ = Task.Run(async () =>
            {
                try
                {
                    var reply = await HandleInboundAsync(run, request).ConfigureAwait(false);
                    var line = reply.Error != null
                        ? JsonRpcSerializer.SerializeError(request.Id, reply.Error)
                        : JsonRpcSerializer.SerializeResult(request.Id, reply.Result);
                    await WriteLineAsync(run, line, _options.ShutdownGrace).ConfigureAwait(false);
                }
                finally
                {
                    Interlocked.Decrement(ref run.InboundCount);
                }
            });
        }

        private async Task<SidecarHostReply> HandleInboundAsync(ProcessRun run, JsonRpcRequest request)
        {
            if (_handler == null) return SidecarHostReply.Fail(JsonRpcErrorCodes.MethodNotFound, $"Unknown method '{LogSanitizer.Sanitize(request.Method, 60)}'.");
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(run.Cts.Token);
            cts.CancelAfter(_options.HostRequestTimeout);
            try
            {
                var task = _handler.HandleRequestAsync(PluginId, request, cts.Token);
                var done = await Task.WhenAny(task, Task.Delay(_options.HostRequestTimeout + TimeSpan.FromMilliseconds(100), run.Cts.Token)).ConfigureAwait(false);
                if (done != task)
                {
                    _ = task.ContinueWith(t => _ = t.Exception, TaskScheduler.Default);
                    return SidecarHostReply.Fail(JsonRpcErrorCodes.Timeout, "The host didn't finish the request in time.");
                }
                return await task.ConfigureAwait(false) ?? SidecarHostReply.Ok();
            }
            catch (OperationCanceledException)
            {
                return SidecarHostReply.Fail(JsonRpcErrorCodes.Timeout, "The host didn't finish the request in time.");
            }
            catch (Exception ex)
            {
                _log?.Invoke($"Sidecar {PluginId} host request '{LogSanitizer.Sanitize(request.Method, 60)}' failed: {Redact(ex.Message)}");
                return SidecarHostReply.Fail(JsonRpcErrorCodes.InternalError, "The host couldn't handle the request.");
            }
        }

        private async Task ReadStderrAsync(ProcessRun run)
        {
            var buffer = new byte[4096];
            try
            {
                while (true)
                {
                    var read = await run.Process.StandardError.ReadAsync(buffer.AsMemory(), run.Cts.Token).ConfigureAwait(false);
                    if (read <= 0) break;
                    run.Stderr.Append(buffer, read);
                }
            }
            catch (Exception ex) when (ex is OperationCanceledException or IOException or ObjectDisposedException or InvalidOperationException)
            {
                // Process gone
            }
        }

        private async Task WatchExitAsync(ProcessRun run)
        {
            int code;
            try
            {
                code = await run.Process.WaitForExitAsync(run.Cts.Token).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is OperationCanceledException or ObjectDisposedException or InvalidOperationException)
            {
                return; // Killed or stopped by the host; KillRun handled the bookkeeping
            }

            // Let buffered responses written just before exiting arrive first
            if (run.Reader != null)
            {
                await Task.WhenAny(run.Reader, Task.Delay(_options.ExitDrainTimeout)).ConfigureAwait(false);
            }
            if (run.ErrorReader != null)
            {
                await Task.WhenAny(run.ErrorReader, Task.Delay(TimeSpan.FromMilliseconds(200))).ConfigureAwait(false);
            }

            LastExitCode = code;
            if (run.ExpectedExit)
            {
                FinishRun(run, SidecarErrorCodes.Stopped, "The plugin was stopped.");
                return;
            }

            var message = $"sidecar-exited (code {code})";
            var tail = TailLines(run.Stderr.Snapshot(), _options.CrashLogLines).Select(Redact).ToList();
            _log?.Invoke($"Sidecar {PluginId} exited unexpectedly (code {code}).");
            foreach (var line in tail) _log?.Invoke($"[{PluginId} stderr] {line}");
            if (FinishRun(run, SidecarErrorCodes.Exited, message))
            {
                _state = SidecarSessionState.Faulted;
                RecordFault(SidecarErrorCodes.Exited, message);
            }
        }

        private void ProtocolViolation(ProcessRun run, string message)
        {
            if (run.IsFinished) return;
            _log?.Invoke($"Sidecar {PluginId} protocol error: {message}");
            KillRun(run, SidecarErrorCodes.ProtocolError, message);
            _state = SidecarSessionState.Faulted;
            RecordFault(SidecarErrorCodes.ProtocolError, message);
        }

        #endregion

        #region Stop / kill / idle

        /// <summary>
        /// Graceful stop: <c>shutdown</c> request → <c>exit</c> notification → wait up to the grace
        /// period → kill. Not a fault. Bounded by about twice the grace period.
        /// </summary>
        public async Task StopAsync(CancellationToken cancellationToken = default)
        {
            bool entered;
            try
            {
                entered = await _gate.WaitAsync(_options.StartupTimeout + _options.ShutdownGrace, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is OperationCanceledException or ObjectDisposedException)
            {
                Kill();
                return;
            }
            try
            {
                var run = _current;
                if (run == null || run.IsFinished)
                {
                    if (_state is SidecarSessionState.Running or SidecarSessionState.Starting) _state = SidecarSessionState.Stopped;
                    return;
                }
                _state = SidecarSessionState.Stopping;
                run.ExpectedExit = true;
                var grace = _options.ShutdownGrace;
                await SendRequestAsync(run, ShutdownMethod, JsonRpcSerializer.ToElement(new Dictionary<string, object?>()), grace,
                    CancellationToken.None, recordTimeoutFault: false).ConfigureAwait(false);
                await WriteLineAsync(run, JsonRpcSerializer.SerializeNotification(ExitNotification, (JsonElement?)null), grace).ConfigureAwait(false);
                try
                {
                    using var exitCts = new CancellationTokenSource(grace);
                    var wait = run.Process.WaitForExitAsync(exitCts.Token);
                    await Task.WhenAny(wait, Task.Delay(grace + TimeSpan.FromMilliseconds(50))).ConfigureAwait(false);
                    _ = wait.ContinueWith(t => _ = t.Exception, TaskScheduler.Default);
                }
                catch (Exception ex) when (ex is OperationCanceledException or InvalidOperationException or ObjectDisposedException)
                {
                    // Fall through to the kill
                }
                if (run.Process.HasExited) LastExitCode = run.Process.ExitCode;
                KillRun(run, SidecarErrorCodes.Stopped, "The plugin was stopped.");
                _state = SidecarSessionState.Stopped;
                _log?.Invoke($"Sidecar {PluginId} stopped.");
            }
            finally
            {
                try
                {
                    _gate.Release();
                }
                catch (ObjectDisposedException)
                {
                    // Disposed meanwhile
                }
            }
        }

        /// <summary>Kills the current process immediately (disable, uninstall, reload, app exit). Synchronous; not a fault.</summary>
        public void Kill()
        {
            var run = _current;
            if (run != null)
            {
                run.ExpectedExit = true;
                KillRun(run, SidecarErrorCodes.Stopped, "The plugin was stopped.");
            }
            if (_state is SidecarSessionState.Running or SidecarSessionState.Starting or SidecarSessionState.Stopping)
                _state = SidecarSessionState.Stopped;
        }

        /// <summary>
        /// Stops the sidecar when it has been idle (no pending calls, no host requests in flight)
        /// for at least <see cref="SidecarSessionOptions.IdleTimeout"/> by the injected clock.
        /// True when it stopped the process.
        /// </summary>
        public async Task<bool> CheckIdleAsync()
        {
            if (Interlocked.Exchange(ref _idleCheckRunning, 1) == 1) return false;
            try
            {
                var run = _current;
                if (run == null || run.IsFinished || _state != SidecarSessionState.Running) return false;
                if (!run.Pending.IsEmpty || Volatile.Read(ref run.InboundCount) > 0) return false;
                if (_clock() - _lastActivity < _options.IdleTimeout) return false;
                _log?.Invoke($"Sidecar {PluginId} idle; stopping.");
                await StopAsync().ConfigureAwait(false);
                return true;
            }
            catch (Exception)
            {
                return false;
            }
            finally
            {
                Volatile.Write(ref _idleCheckRunning, 0);
            }
        }

        /// <summary>Clears the fault history and suspension (Reload).</summary>
        public void ResetFaults()
        {
            _faults.Reset();
            if (_state == SidecarSessionState.Faulted) _state = SidecarSessionState.NotStarted;
        }

        private void KillRun(ProcessRun run, string code, string message)
        {
            if (!FinishRun(run, code, message)) return;
            try
            {
                run.Process.Kill();
            }
            catch (Exception)
            {
                // ISidecarProcess.Kill shouldn't throw; be defensive anyway
            }
        }

        /// <summary>Marks the run finished once: fails pending calls, cancels loops, detaches it. True for the first caller.</summary>
        private bool FinishRun(ProcessRun run, string code, string message)
        {
            if (!run.TryFinish(SidecarCallResult.Fail(code, message))) return false;
            _lastStderrTail = run.Stderr.Snapshot();
            foreach (var key in run.Pending.Keys.ToList())
            {
                if (run.Pending.TryRemove(key, out var completion)) completion.TrySetResult(LocalFailure(code, message));
            }
            try
            {
                run.Cts.Cancel();
            }
            catch (ObjectDisposedException)
            {
                // Already torn down
            }
            Interlocked.CompareExchange(ref _current, null, run);
            if (code != SidecarErrorCodes.Stopped)
            {
                try
                {
                    run.Process.Kill();
                }
                catch (Exception)
                {
                    // Defensive
                }
            }
            try
            {
                run.Process.Dispose();
            }
            catch (Exception)
            {
                // Defensive
            }
            return true;
        }

        private void RecordFault(string code, string message)
        {
            var now = _clock();
            var suspended = _faults.RecordFault(now);
            _log?.Invoke($"Sidecar {PluginId} fault {code}{(suspended ? " (suspended)" : string.Empty)}.");
            try
            {
                Faulted?.Invoke(this, new SidecarFaultEventArgs(PluginId, code, message, suspended, now));
            }
            catch (Exception)
            {
                // Subscribers must not break the session
            }
        }

        /// <summary>Kills the process synchronously (no awaits) and stops the idle timer.</summary>
        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) == 1) return;
            _idleTimer?.Dispose();
            Kill();
        }

        #endregion

        #region Helpers

        internal static IReadOnlyList<string> TailLines(string text, int maxLines)
        {
            if (string.IsNullOrEmpty(text) || maxLines <= 0) return Array.Empty<string>();
            var lines = text.Replace("\r\n", "\n").Split('\n').Where(l => l.Trim().Length > 0).ToList();
            return lines.Count <= maxLines ? lines : lines.Skip(lines.Count - maxLines).ToList();
        }

        private sealed class ProcessRun
        {
            private int _finished;

            public ProcessRun(ISidecarProcess process, int stderrBytes)
            {
                Process = process;
                Stderr = new StderrRing(stderrBytes);
            }

            public ISidecarProcess Process { get; }
            public CancellationTokenSource Cts { get; } = new();
            public ConcurrentDictionary<long, TaskCompletionSource<JsonRpcResponse>> Pending { get; } = new();
            public SemaphoreSlim WriteLock { get; } = new(1, 1);
            public StderrRing Stderr { get; }
            public Task? Reader { get; set; }
            public Task? ErrorReader { get; set; }
            public Task? ExitWatcher { get; set; }
            public long WindowBytes;
            public int InboundCount;
            public volatile bool ExpectedExit;
            public bool IsFinished => Volatile.Read(ref _finished) == 1;
            public SidecarCallResult? FinishError { get; private set; }

            public bool TryFinish(SidecarCallResult error)
            {
                if (Interlocked.Exchange(ref _finished, 1) == 1) return false;
                FinishError = error;
                return true;
            }
        }

        /// <summary>Keeps the last N bytes of stderr.</summary>
        internal sealed class StderrRing
        {
            private readonly byte[] _buffer;
            private readonly object _lock = new();
            private int _start;
            private int _count;

            public StderrRing(int capacity)
            {
                _buffer = new byte[System.Math.Max(256, capacity)];
            }

            public int Capacity => _buffer.Length;
            public int Count
            {
                get
                {
                    lock (_lock) return _count;
                }
            }

            public void Append(byte[] data, int length)
            {
                lock (_lock)
                {
                    var offset = 0;
                    if (length > _buffer.Length)
                    {
                        offset = length - _buffer.Length;
                        length = _buffer.Length;
                    }
                    for (var i = 0; i < length; i++)
                    {
                        var index = (_start + _count) % _buffer.Length;
                        _buffer[index] = data[offset + i];
                        if (_count < _buffer.Length) _count++;
                        else _start = (_start + 1) % _buffer.Length;
                    }
                }
            }

            public string Snapshot()
            {
                lock (_lock)
                {
                    var bytes = new byte[_count];
                    for (var i = 0; i < _count; i++) bytes[i] = _buffer[(_start + i) % _buffer.Length];
                    return Encoding.UTF8.GetString(bytes);
                }
            }
        }

        #endregion
    }
}
