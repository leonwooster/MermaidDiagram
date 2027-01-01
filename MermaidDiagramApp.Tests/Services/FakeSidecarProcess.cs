using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Channels;
using System.Threading.Tasks;
using MermaidDiagramApp.Models;
using MermaidDiagramApp.Services;

namespace MermaidDiagramApp.Tests.Services
{
    /// <summary>One direction of an in-memory pipe: writers enqueue chunks, the reader awaits them (cancellable).</summary>
    public sealed class FakePipeStream : Stream
    {
        private readonly Channel<byte[]> _channel = Channel.CreateUnbounded<byte[]>();
        private byte[]? _current;
        private int _offset;
        private long _written;

        /// <summary>When true, writes never complete (a process that stopped reading its stdin).</summary>
        public bool BlockWrites { get; set; }

        public long BytesWritten => Interlocked.Read(ref _written);
        public bool IsCompleted { get; private set; }

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => true;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }

        public void Complete()
        {
            IsCompleted = true;
            _channel.Writer.TryComplete();
        }

        public void Enqueue(byte[] bytes)
        {
            if (bytes.Length == 0) return;
            Interlocked.Add(ref _written, bytes.Length);
            _channel.Writer.TryWrite((byte[])bytes.Clone());
        }

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            while (_current == null || _offset >= _current.Length)
            {
                if (!await _channel.Reader.WaitToReadAsync(cancellationToken).ConfigureAwait(false)) return 0;
                if (_channel.Reader.TryRead(out var next))
                {
                    _current = next;
                    _offset = 0;
                }
            }
            var count = System.Math.Min(buffer.Length, _current.Length - _offset);
            _current.AsMemory(_offset, count).CopyTo(buffer);
            _offset += count;
            return count;
        }

        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
            ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

        public override int Read(byte[] buffer, int offset, int count) =>
            ReadAsync(buffer.AsMemory(offset, count)).AsTask().GetAwaiter().GetResult();

        public override async ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
        {
            if (IsCompleted) throw new IOException("The pipe is closed.");
            if (BlockWrites)
            {
                await Task.Delay(Timeout.Infinite, cancellationToken).ConfigureAwait(false);
            }
            Enqueue(buffer.ToArray());
        }

        public override Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
            WriteAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

        public override void Write(byte[] buffer, int offset, int count)
        {
            if (IsCompleted) throw new IOException("The pipe is closed.");
            Enqueue(buffer.AsSpan(offset, count).ToArray());
        }

        public override void Flush() { }
        public override Task FlushAsync(CancellationToken cancellationToken) => Task.CompletedTask;
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
    }

    /// <summary>
    /// Scriptable in-memory sidecar for <see cref="SidecarSession"/> tests: parses what the host writes
    /// to stdin, auto-answers <c>initialize</c> / <c>shutdown</c>, answers other requests through
    /// <see cref="Responders"/>, and lets tests write raw stdout/stderr and exit.
    /// </summary>
    public sealed class FakeSidecarProcess : ISidecarProcess
    {
        private static int _nextPid = 41000;
        private readonly TaskCompletionSource<int> _exit = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly ConcurrentQueue<JsonRpcMessage> _received = new();
        private readonly ConcurrentQueue<string> _receivedLines = new();
        private readonly Task _loop;
        private int _killCount;
        private int _disposeCount;

        public FakeSidecarProcess()
        {
            ProcessId = Interlocked.Increment(ref _nextPid);
            _loop = Task.Run(ReadStdinAsync);
        }

        public FakePipeStream Stdin { get; } = new();
        public FakePipeStream Stdout { get; } = new();
        public FakePipeStream Stderr { get; } = new();

        public int ProcessId { get; }
        public Stream StandardInput => Stdin;
        public Stream StandardOutput => Stdout;
        public Stream StandardError => Stderr;
        public bool HasExited => _exit.Task.IsCompleted;
        public int? ExitCode => _exit.Task.IsCompleted ? _exit.Task.Result : null;
        public int KillCount => Volatile.Read(ref _killCount);
        public int DisposeCount => Volatile.Read(ref _disposeCount);

        /// <summary>Answer <c>initialize</c> automatically with <see cref="InitializeResult"/>.</summary>
        public bool AutoInitialize { get; set; } = true;

        /// <summary>The <c>initialize</c> result; default = protocol 1 with every manifest id of <see cref="FakeSidecar.Manifest"/>.</summary>
        public object? InitializeResult { get; set; } = FakeSidecar.DefaultInitializeResult();

        /// <summary>Answer <c>shutdown</c> with null.</summary>
        public bool AnswerShutdown { get; set; } = true;

        /// <summary>Exit (code 0) when the <c>exit</c> notification arrives.</summary>
        public bool ExitOnExitNotification { get; set; } = true;

        /// <summary>Per-method responders: return a result object (or <see cref="FakeReply"/>); throwing sends an internal error.</summary>
        public ConcurrentDictionary<string, Func<JsonRpcRequest, object?>> Responders { get; } = new(StringComparer.Ordinal);

        /// <summary>Called for every parsed message (after recording) — e.g. to send host requests.</summary>
        public Action<FakeSidecarProcess, JsonRpcMessage>? OnMessage { get; set; }

        public IReadOnlyList<JsonRpcMessage> Received => Settled(_received).ToList();
        public IReadOnlyList<string> ReceivedLines => Settled(_receivedLines).ToList();

        public IReadOnlyList<JsonRpcRequest> RequestsFor(string method) =>
            Settled(_received).OfType<JsonRpcRequest>().Where(r => r.Method == method).ToList();

        public IReadOnlyList<JsonRpcNotification> NotificationsFor(string method) =>
            Settled(_received).OfType<JsonRpcNotification>().Where(n => n.Method == method).ToList();

        public IReadOnlyList<JsonRpcResponse> Responses => Settled(_received).OfType<JsonRpcResponse>().ToList();

        [ThreadStatic] private static bool _onStdinLoop;

        /// <summary>
        /// After exit, waits (bounded) for the stdin loop to parse everything the host wrote before the
        /// exit — e.g. a <c>$/cancelRequest</c> written just before <see cref="Kill"/>. Stdin is completed
        /// on exit, so the loop always finishes; skipped on the loop itself (OnMessage callbacks).
        /// </summary>
        private T Settled<T>(T source)
        {
            if (HasExited && !_onStdinLoop) _loop.Wait(TimeSpan.FromSeconds(5));
            return source;
        }

        public void SendLine(string line) => Stdout.Enqueue(Encoding.UTF8.GetBytes(line + "\n"));
        public void SendRaw(byte[] bytes) => Stdout.Enqueue(bytes);
        public void SendResult(JsonRpcId id, object? result) => SendLine(JsonRpcSerializer.SerializeResult(id, result));
        public void SendError(JsonRpcId id, int code, string message) => SendLine(JsonRpcSerializer.SerializeError(id, code, message));
        public void SendRequest(JsonRpcId id, string method, object? parameters) => SendLine(JsonRpcSerializer.SerializeRequest(id, method, parameters));
        public void SendNotification(string method, object? parameters) => SendLine(JsonRpcSerializer.SerializeNotification(method, parameters));
        public void WriteStderr(string text) => Stderr.Enqueue(Encoding.UTF8.GetBytes(text));

        /// <summary>Simulates the process exiting with <paramref name="code"/> (closes stdout/stderr).</summary>
        public void Exit(int code)
        {
            if (_exit.Task.IsCompleted) return;
            Stdout.Complete();
            Stderr.Complete();
            Stdin.Complete();
            _exit.TrySetResult(code);
        }

        public Task<int> WaitForExitAsync(CancellationToken cancellationToken) => _exit.Task.WaitAsync(cancellationToken);

        public void Kill()
        {
            Interlocked.Increment(ref _killCount);
            Exit(-9);
        }

        public void Dispose()
        {
            Interlocked.Increment(ref _disposeCount);
            Exit(-9);
        }

        /// <summary>Waits (bounded) until <paramref name="condition"/> holds.</summary>
        public static async Task<bool> WaitUntilAsync(Func<bool> condition, int timeoutMs = 3000)
        {
            var deadline = DateTime.UtcNow.AddMilliseconds(timeoutMs);
            while (DateTime.UtcNow < deadline)
            {
                if (condition()) return true;
                await Task.Delay(10).ConfigureAwait(false);
            }
            return condition();
        }

        private async Task ReadStdinAsync()
        {
            var reader = new JsonRpcLineReader(Stdin);
            try
            {
                while (true)
                {
                    var line = await reader.ReadLineAsync().ConfigureAwait(false);
                    if (line.Status == JsonRpcLineStatus.EndOfStream) return;
                    if (!line.IsLine) continue;
                    _receivedLines.Enqueue(line.Line!);
                    if (!JsonRpcSerializer.TryParse(line.Line, out var message, out _)) continue;
                    _received.Enqueue(message!);
                    _onStdinLoop = true;
                    try
                    {
                        Handle(message!);
                        OnMessage?.Invoke(this, message!);
                    }
                    finally
                    {
                        _onStdinLoop = false;
                    }
                }
            }
            catch (Exception)
            {
                // Torn down
            }
        }

        private void Handle(JsonRpcMessage message)
        {
            switch (message)
            {
                case JsonRpcRequest { Method: SidecarSession.InitializeMethod } init when AutoInitialize:
                    SendResult(init.Id, InitializeResult);
                    break;
                case JsonRpcRequest { Method: SidecarSession.ShutdownMethod } shutdown when AnswerShutdown:
                    SendResult(shutdown.Id, null);
                    break;
                case JsonRpcNotification { Method: SidecarSession.ExitNotification } when ExitOnExitNotification:
                    Exit(0);
                    break;
                case JsonRpcRequest request when Responders.TryGetValue(request.Method, out var responder):
                    object? result;
                    try
                    {
                        result = responder(request);
                    }
                    catch (Exception ex)
                    {
                        SendError(request.Id, JsonRpcErrorCodes.InternalError, ex.Message);
                        return;
                    }
                    switch (result)
                    {
                        case FakeReply { Silent: true }:
                            break;
                        case FakeReply { ErrorCode: { } code } reply:
                            SendError(request.Id, code, reply.ErrorMessage ?? "error");
                            break;
                        case FakeReply { RawLine: { } raw }:
                            SendLine(raw);
                            break;
                        default:
                            SendResult(request.Id, result);
                            break;
                    }
                    break;
            }
        }
    }

    /// <summary>Special responder outcomes for <see cref="FakeSidecarProcess.Responders"/>.</summary>
    public sealed record FakeReply(bool Silent = false, int? ErrorCode = null, string? ErrorMessage = null, string? RawLine = null)
    {
        public static FakeReply NoAnswer { get; } = new(Silent: true);
        public static FakeReply Error(int code, string message) => new(ErrorCode: code, ErrorMessage: message);
        public static FakeReply Raw(string line) => new(RawLine: line);
    }

    /// <summary>Launcher returning fakes; records every launch.</summary>
    public sealed class FakeProcessLauncher : IProcessLauncher
    {
        private readonly ConcurrentQueue<SidecarLaunchSpec> _launches = new();
        private readonly ConcurrentQueue<FakeSidecarProcess> _processes = new();

        public FakeProcessLauncher(Func<SidecarLaunchSpec, FakeSidecarProcess>? factory = null)
        {
            Factory = factory ?? (_ => new FakeSidecarProcess());
        }

        public Func<SidecarLaunchSpec, FakeSidecarProcess> Factory { get; set; }

        /// <summary>Configures every new process before it's returned.</summary>
        public Action<FakeSidecarProcess>? Configure { get; set; }

        public Exception? ThrowOnStart { get; set; }
        public IReadOnlyList<SidecarLaunchSpec> Launches => _launches.ToList();
        public IReadOnlyList<FakeSidecarProcess> Processes => _processes.ToList();
        public FakeSidecarProcess? Last => _processes.LastOrDefault();

        public ISidecarProcess Start(SidecarLaunchSpec spec)
        {
            _launches.Enqueue(spec);
            if (ThrowOnStart != null) throw ThrowOnStart;
            var process = Factory(spec);
            Configure?.Invoke(process);
            _processes.Enqueue(process);
            return process;
        }
    }

    /// <summary>
    /// In-memory <see cref="ISidecarFileSystem"/>: '/' and '\' are equivalent and comparison is
    /// case-sensitive except for Windows drive forms, so both <c>/data/x</c> and <c>C:\data\x</c> work.
    /// </summary>
    public sealed class FakeSidecarFileSystem : ISidecarFileSystem
    {
        private readonly ConcurrentDictionary<string, byte[]> _files = new(StringComparer.Ordinal);
        private readonly ConcurrentDictionary<string, byte> _folders = new(StringComparer.Ordinal);
        private readonly ConcurrentDictionary<string, byte> _links = new(StringComparer.Ordinal);

        public List<string> Writes { get; } = new();
        public bool ThrowOnWrite { get; set; }

        public static string Key(string path) =>
            Path.GetFullPath(path).Replace('\\', '/').TrimEnd('/');

        public FakeSidecarFileSystem AddFile(string path, string text) => AddFile(path, Encoding.UTF8.GetBytes(text));

        public FakeSidecarFileSystem AddFile(string path, byte[] bytes)
        {
            _files[Key(path)] = bytes;
            AddParents(path);
            return this;
        }

        public FakeSidecarFileSystem AddFolder(string path)
        {
            _folders[Key(path)] = 0;
            AddParents(path);
            return this;
        }

        public FakeSidecarFileSystem MarkLink(string path)
        {
            _links[Key(path)] = 0;
            return this;
        }

        public byte[]? Get(string path) => _files.TryGetValue(Key(path), out var bytes) ? bytes : null;

        private void AddParents(string path)
        {
            var parent = Path.GetDirectoryName(Path.GetFullPath(path));
            while (!string.IsNullOrEmpty(parent))
            {
                _folders[Key(parent)] = 0;
                parent = Path.GetDirectoryName(parent);
            }
        }

        public bool FileExists(string path) => _files.ContainsKey(Key(path));
        public bool DirectoryExists(string path) => _folders.ContainsKey(Key(path));
        public bool IsReparsePoint(string path) => _links.ContainsKey(Key(path));
        public long GetLength(string path) => _files.TryGetValue(Key(path), out var b) ? b.LongLength : -1;

        public byte[] ReadAllBytes(string path, long maxBytes)
        {
            if (!_files.TryGetValue(Key(path), out var bytes)) throw new FileNotFoundException(path);
            return bytes.Length > maxBytes + 1 ? bytes.Take((int)maxBytes + 1).ToArray() : bytes;
        }

        public void WriteAllBytesAtomic(string path, byte[] content)
        {
            if (ThrowOnWrite) throw new IOException("disk full");
            lock (Writes) Writes.Add(Key(path));
            AddFile(path, content);
        }
    }

    /// <summary>Builders for sidecar manifests, descriptors and launch specs used across the sidecar tests.</summary>
    public static class FakeSidecar
    {
        public const string PluginId = "com.example.sidecar";

        public static string Root => OperatingSystem.IsWindows() ? @"C:\mdd" : "/mdd";
        public static string PluginFolder => Path.Combine(Root, "plugins", PluginId);
        public static string DataRoot => Path.Combine(Root, "plugin-data");
        public static string Workspace => Path.Combine(Root, "workspace");

        public static IReadOnlyList<string> AllSidecarPermissions { get; } = new[]
        {
            PluginPermissionCatalog.DocumentRead, PluginPermissionCatalog.DocumentWrite, PluginPermissionCatalog.FilesImport,
            PluginPermissionCatalog.FilesExport, PluginPermissionCatalog.ClipboardWrite, PluginPermissionCatalog.Storage,
            PluginPermissionCatalog.FsWorkspaceRead, PluginPermissionCatalog.FsWorkspaceWrite,
            PluginPermissionCatalog.NetworkMediated, PluginPermissionCatalog.Secrets
        };

        public static PluginContributions Contributions() => new(
            new[] { new PluginImporterContribution("imp", "Importer", new[] { ".puml" }, false, false) },
            new[] { new PluginExporterContribution("exp", "Exporter", ".puml", new[] { "flowchart" }, false) },
            new[] { new PluginLinterContribution("lint", "Linter", new[] { "*" }, PluginLinterRunOn.Check) },
            Array.Empty<PluginThemeContribution>(),
            Array.Empty<PluginIconPackContribution>(),
            new[] { new PluginCommandContribution("cmd", "Command", "Test", PluginCommandWhen.Always) },
            Array.Empty<PluginOverlayContribution>());

        public static PluginManifest Manifest(
            string? entry = "bin/tool.exe",
            IReadOnlyList<string>? args = null,
            IReadOnlyList<string>? permissions = null,
            PluginTier tier = PluginTier.Sidecar,
            int timeoutMs = 15000,
            IReadOnlyList<PluginSecretSpec>? secrets = null,
            string id = PluginId,
            int protocolVersion = 1) =>
            new(1, id, "Sample Sidecar", SemVersion.Parse("1.0.0"), "Example", null, null, null, null, tier, entry,
                PluginActivation.OnUse, SemVersion.Parse("1.9.0"), null, permissions ?? AllSidecarPermissions, Contributions(),
                tier == PluginTier.Sidecar
                    ? new PluginSidecarSpec(args ?? new[] { "--stdio" }, protocolVersion, timeoutMs,
                        secrets ?? new[] { new PluginSecretSpec("api-token", "Server token") })
                    : null);

        public static PluginDescriptor Descriptor(PluginManifest? manifest = null, PluginState state = PluginState.Enabled,
            string? folder = null, string? hash = "hash-1") =>
            new(folder ?? PluginFolder, PluginSource.User, manifest ?? Manifest(), Array.Empty<PluginDiagnostic>(), hash, state, null);

        public static SidecarLaunchSpec Spec(int timeoutMs = 15000) => new(
            PluginId, "Sample Sidecar", Path.Combine(PluginFolder, "bin", "tool.exe"), PluginFolder, new[] { "--stdio" },
            new Dictionary<string, string> { ["MDD_PLUGIN_ID"] = PluginId }, Path.Combine(DataRoot, PluginId),
            Path.Combine(DataRoot, PluginId, "temp"), timeoutMs, new[] { "api-token" });

        /// <summary>Protocol 1 with every contribution id of <see cref="Manifest"/>.</summary>
        public static object DefaultInitializeResult() => new
        {
            protocolVersion = 1,
            capabilities = new { importers = new[] { "imp" }, exporters = new[] { "exp" }, linters = new[] { "lint" }, commands = new[] { "cmd" } }
        };

        /// <summary>A file system containing the default entry.</summary>
        public static FakeSidecarFileSystem FileSystemWithEntry(string relativeEntry = "bin/tool.exe") =>
            new FakeSidecarFileSystem().AddFile(Path.Combine(PluginFolder, relativeEntry.Replace('/', Path.DirectorySeparatorChar)), "MZ");

        public static SidecarSessionOptions FastOptions(
            int requestTimeoutMs = 2000, int startupTimeoutMs = 2000, int graceMs = 300,
            int maxLineBytes = JsonRpcLineReader.DefaultMaxLineBytes, long maxResponseBytes = 16L * 1024 * 1024,
            long maxWindowBytes = 64L * 1024 * 1024, TimeSpan? idle = null, int maxFaults = 3, int hostRequestTimeoutMs = 2000,
            int stderrRingBytes = 64 * 1024, int maxConcurrentHostRequests = 8) => new()
        {
            RequestTimeout = TimeSpan.FromMilliseconds(requestTimeoutMs),
            StartupTimeout = TimeSpan.FromMilliseconds(startupTimeoutMs),
            ShutdownGrace = TimeSpan.FromMilliseconds(graceMs),
            ExitDrainTimeout = TimeSpan.FromMilliseconds(300),
            IdleTimeout = idle ?? TimeSpan.FromMinutes(5),
            IdleCheckInterval = null,
            HostRequestTimeout = TimeSpan.FromMilliseconds(hostRequestTimeoutMs),
            MaxLineBytes = maxLineBytes,
            MaxResponseBytes = maxResponseBytes,
            MaxOutputBytesPerWindow = maxWindowBytes,
            MaxFaults = maxFaults,
            StderrRingBytes = stderrRingBytes,
            MaxConcurrentHostRequests = maxConcurrentHostRequests,
            AppVersion = "1.9.0",
            GrantedPermissions = AllSidecarPermissions
        };
    }
}
