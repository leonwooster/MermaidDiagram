using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Pipes;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Win32.SafeHandles;
using MermaidDiagramApp.Services.Logging;

namespace MermaidDiagramApp.Services
{
    /// <summary>
    /// Wire format used to forward file paths from a newly launched instance to the running one.
    /// </summary>
    public static class SingleInstanceProtocol
    {
        /// <summary>Upper bound on a forwarded message, to protect the primary instance.</summary>
        public const int MaxPayloadBytes = 1024 * 1024;

        /// <summary>Upper bound on the number of files accepted in one message.</summary>
        public const int MaxFiles = 100;

        internal sealed class Message
        {
            public int Version { get; set; } = 1;
            public List<string> Files { get; set; } = new();
        }

        public static byte[] Encode(IEnumerable<string> paths)
        {
            var message = new Message { Files = paths.Where(p => !string.IsNullOrWhiteSpace(p)).Take(MaxFiles).ToList() };
            return JsonSerializer.SerializeToUtf8Bytes(message);
        }

        /// <summary>
        /// Decodes a forwarded message. Returns an empty list for malformed input instead of throwing.
        /// </summary>
        public static IReadOnlyList<string> Decode(byte[]? payload)
        {
            if (payload == null || payload.Length == 0 || payload.Length > MaxPayloadBytes)
            {
                return Array.Empty<string>();
            }

            try
            {
                var message = JsonSerializer.Deserialize<Message>(payload);
                return message?.Files?
                    .Where(p => !string.IsNullOrWhiteSpace(p))
                    .Take(MaxFiles)
                    .ToList() ?? (IReadOnlyList<string>)Array.Empty<string>();
            }
            catch (JsonException)
            {
                return Array.Empty<string>();
            }
        }
    }

    /// <summary>
    /// Keeps a single "primary" app instance per user session so that double-clicking another .md
    /// file in Explorer opens it as a new tab in the existing window instead of a new window.
    ///
    /// Uses a named mutex to elect the primary and a current-user-only named pipe to forward the
    /// (already absolute) file paths. This works identically for the unpackaged portable build and
    /// the MSIX package, and lets the launching process resolve relative paths against its own
    /// working directory before forwarding.
    /// </summary>
    public sealed class SingleInstanceService : IDisposable
    {
        private readonly ILogger _logger;
        private readonly string _mutexName;
        private readonly string _pipeName;
        private Mutex? _mutex;
        private CancellationTokenSource? _listenCts;

        public SingleInstanceService(ILogger logger)
        {
            _logger = logger ?? throw new ArgumentNullException(nameof(logger));

            var key = BuildInstanceKey();
            _mutexName = $@"Local\MermaidDiagramApp.SingleInstance.{key}";
            _pipeName = $"MermaidDiagramApp.SingleInstance.{key}";
        }

        /// <summary>
        /// True when this process owns the single-instance mutex and listens for forwarded files.
        /// </summary>
        public bool IsPrimary { get; private set; }

        /// <summary>
        /// Raised on a background thread when another instance forwards file paths.
        /// </summary>
        public event EventHandler<IReadOnlyList<string>>? FilesReceived;

        /// <summary>
        /// Attempts to become the primary instance. Returns false if another instance already is.
        /// </summary>
        public bool TryClaimPrimary()
        {
            if (IsPrimary)
            {
                return true;
            }

            try
            {
                var mutex = new Mutex(initiallyOwned: false, _mutexName, out var createdNew);
                if (createdNew)
                {
                    _mutex = mutex;
                    IsPrimary = true;
                }
                else
                {
                    mutex.Dispose();
                }
            }
            catch (Exception ex)
            {
                _logger.LogWarning($"Single-instance mutex unavailable: {ex.Message}", ex);
            }

            return IsPrimary;
        }

        /// <summary>
        /// Starts listening for paths forwarded by later instances. Only valid on the primary.
        /// </summary>
        public void StartListening()
        {
            if (!IsPrimary || _listenCts != null)
            {
                return;
            }

            _listenCts = new CancellationTokenSource();
            var token = _listenCts.Token;
            _ = Task.Run(() => ListenLoopAsync(token));
        }

        /// <summary>
        /// Sends file paths to the running primary instance and lets it take the foreground.
        /// Returns false if no primary could be reached, in which case the caller should open
        /// the files itself.
        /// </summary>
        public bool TryForwardToPrimary(IReadOnlyList<string> paths, int timeoutMilliseconds = 3000)
        {
            try
            {
                using var client = new NamedPipeClientStream(
                    ".", _pipeName, PipeDirection.InOut, PipeOptions.CurrentUserOnly);
                client.Connect(timeoutMilliseconds);

                // We were just launched by the user, so we hold foreground rights; pass them on so the
                // primary is allowed to bring its window to the front.
                if (GetNamedPipeServerProcessId(client.SafePipeHandle, out var serverPid))
                {
                    AllowSetForegroundWindow(serverPid);
                }

                var payload = SingleInstanceProtocol.Encode(paths);
                client.Write(payload, 0, payload.Length);
                client.Flush();
                try
                {
                    client.WaitForPipeDrain();
                }
                catch (IOException)
                {
                    // The server may already have closed its end after reading; that's fine.
                }

                _logger.LogInformation($"Forwarded {paths.Count} file(s) to the running instance");
                return true;
            }
            catch (Exception ex) when (ex is TimeoutException or IOException or UnauthorizedAccessException or InvalidOperationException)
            {
                _logger.LogWarning($"Could not forward files to the running instance: {ex.Message}");
                return false;
            }
        }

        private async Task ListenLoopAsync(CancellationToken token)
        {
            while (!token.IsCancellationRequested)
            {
                try
                {
                    using var server = new NamedPipeServerStream(
                        _pipeName,
                        PipeDirection.InOut,
                        1,
                        PipeTransmissionMode.Byte,
                        PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);

                    await server.WaitForConnectionAsync(token).ConfigureAwait(false);

                    var payload = await ReadPayloadAsync(server, token).ConfigureAwait(false);
                    var paths = SingleInstanceProtocol.Decode(payload);
                    if (paths.Count > 0)
                    {
                        _logger.LogInformation($"Received {paths.Count} file(s) from another instance");
                        FilesReceived?.Invoke(this, paths);
                    }
                }
                catch (OperationCanceledException)
                {
                    break;
                }
                catch (Exception ex)
                {
                    _logger.LogWarning($"Single-instance listener error: {ex.Message}", ex);
                    try
                    {
                        await Task.Delay(500, token).ConfigureAwait(false);
                    }
                    catch (OperationCanceledException)
                    {
                        break;
                    }
                }
            }
        }

        private static async Task<byte[]?> ReadPayloadAsync(Stream stream, CancellationToken token)
        {
            using var buffer = new MemoryStream();
            var chunk = new byte[8192];
            int read;
            while ((read = await stream.ReadAsync(chunk.AsMemory(0, chunk.Length), token).ConfigureAwait(false)) > 0)
            {
                buffer.Write(chunk, 0, read);
                if (buffer.Length > SingleInstanceProtocol.MaxPayloadBytes)
                {
                    return null;
                }
            }
            return buffer.ToArray();
        }

        /// <summary>
        /// Per-user, per-session key so different users (or RDP sessions) never share an instance.
        /// </summary>
        private static string BuildInstanceKey()
        {
            int sessionId;
            try
            {
                sessionId = System.Diagnostics.Process.GetCurrentProcess().SessionId;
            }
            catch
            {
                sessionId = 0;
            }

            var identity = $"{Environment.UserDomainName}\\{Environment.UserName}|{sessionId}";
            var hash = SHA256.HashData(Encoding.UTF8.GetBytes(identity.ToUpperInvariant()));
            return Convert.ToHexString(hash, 0, 8);
        }

        public void Dispose()
        {
            _listenCts?.Cancel();
            _listenCts?.Dispose();
            _listenCts = null;
            _mutex?.Dispose();
            _mutex = null;
            IsPrimary = false;
        }

        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool GetNamedPipeServerProcessId(SafePipeHandle pipe, out uint serverProcessId);

        [DllImport("user32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool AllowSetForegroundWindow(uint processId);
    }
}
