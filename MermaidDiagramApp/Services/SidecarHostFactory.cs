using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using MermaidDiagramApp.Models;

namespace MermaidDiagramApp.Services
{
    /// <summary>
    /// Runs Tier 2 sidecar plugins for the app: one <see cref="SidecarSession"/> per plugin id,
    /// created lazily on the first call. <see cref="DisabledSidecarHost"/> (Store edition) refuses
    /// everything.
    /// </summary>
    public interface ISidecarHost : IDisposable
    {
        /// <summary>False for the Store edition (C10).</summary>
        bool IsEnabled { get; }

        /// <summary>User-facing reason when <see cref="IsEnabled"/> is false.</summary>
        string? DisabledReason { get; }

        /// <summary>Plugin ids with a running process.</summary>
        IReadOnlyList<string> RunningPluginIds { get; }

        /// <summary>
        /// Calls <paramref name="method"/> (<see cref="SidecarSession.CallableMethods"/>) on the plugin,
        /// starting it if needed. Never throws; failures come back as <see cref="SidecarCallResult.Error"/>.
        /// </summary>
        Task<SidecarCallResult> InvokeAsync(PluginDescriptor descriptor, string method, object? parameters,
            IReadOnlyCollection<string>? grantedPermissions = null, CancellationToken cancellationToken = default);

        SidecarSessionState GetState(string pluginId);

        /// <summary>Graceful stop of one plugin (shutdown → exit → kill).</summary>
        Task StopAsync(string pluginId, CancellationToken cancellationToken = default);

        /// <summary>Immediate kill of one plugin (disable, uninstall, reload). Synchronous.</summary>
        void Kill(string pluginId);

        /// <summary>Immediate kill of every sidecar (<c>CleanupPlugins()</c> at app exit). Synchronous, bounded.</summary>
        void KillAll();

        /// <summary>Clears fault history / suspension for a plugin (Reload).</summary>
        void ResetFaults(string pluginId);

        /// <summary>Stops idle sidecars; returns how many were stopped.</summary>
        Task<int> StopIdleAsync();

        event EventHandler<SidecarFaultEventArgs>? Faulted;
    }

    /// <summary>Host-wide settings for <see cref="SidecarHost"/>.</summary>
    public sealed class SidecarHostOptions
    {
        /// <summary>Root of per-plugin data folders (<c>PluginDataFolder</c>); each sidecar gets <c>&lt;root&gt;\&lt;id&gt;</c>.</summary>
        public string PluginDataRoot { get; init; } = string.Empty;

        public string AppVersion { get; init; } = "0.0.0";
        public string Locale { get; init; } = "en-US";
        public bool IsDark { get; init; }

        /// <summary>Template for per-session options (timeouts, caps). Per-plugin values (permissions, app info) are filled in.</summary>
        public SidecarSessionOptions SessionDefaults { get; init; } = new();

        /// <summary>File access used for launch-time entry checks.</summary>
        public ISidecarFileSystem? FileSystem { get; init; }

        /// <summary>Require a <c>.exe</c> entry; null → on Windows only.</summary>
        public bool? RequireExeExtension { get; init; }
    }

    /// <summary>
    /// The standalone-edition host: validates the descriptor (valid sidecar manifest, state Enabled
    /// or Faulted), builds a <see cref="SidecarLaunchSpec"/>, keeps one session per plugin and
    /// restarts it when the plugin's content hash changes (binary swap → new process).
    /// </summary>
    public sealed class SidecarHost : ISidecarHost
    {
        private readonly IProcessLauncher _launcher;
        private readonly SidecarHostOptions _options;
        private readonly ISidecarRequestHandler? _handler;
        private readonly Func<DateTimeOffset>? _clock;
        private readonly Action<string>? _log;
        private readonly Func<IEnumerable<string>>? _knownSecrets;
        private readonly Dictionary<string, SidecarSession> _sessions = new(StringComparer.Ordinal);
        private readonly object _lock = new();
        private int _disposed;

        public SidecarHost(
            IProcessLauncher launcher,
            SidecarHostOptions options,
            ISidecarRequestHandler? handler = null,
            Func<DateTimeOffset>? clock = null,
            Action<string>? log = null,
            Func<IEnumerable<string>>? knownSecrets = null)
        {
            _launcher = launcher ?? throw new ArgumentNullException(nameof(launcher));
            _options = options ?? throw new ArgumentNullException(nameof(options));
            _handler = handler;
            _clock = clock;
            _log = log;
            _knownSecrets = knownSecrets;
        }

        public bool IsEnabled => true;
        public string? DisabledReason => null;

        public IReadOnlyList<string> RunningPluginIds
        {
            get
            {
                lock (_lock)
                {
                    return _sessions.Values.Where(s => s.IsRunning).Select(s => s.PluginId).OrderBy(id => id, StringComparer.Ordinal).ToList();
                }
            }
        }

        public event EventHandler<SidecarFaultEventArgs>? Faulted;

        public async Task<SidecarCallResult> InvokeAsync(PluginDescriptor descriptor, string method, object? parameters,
            IReadOnlyCollection<string>? grantedPermissions = null, CancellationToken cancellationToken = default)
        {
            if (Volatile.Read(ref _disposed) == 1) return SidecarCallResult.Fail(SidecarErrorCodes.Stopped, "Plugins are shutting down.");
            var manifest = descriptor?.Manifest;
            if (descriptor == null || manifest == null)
                return SidecarCallResult.Fail(SidecarErrorCodes.InvalidLaunch, "The plugin has no valid manifest.");
            if (manifest.Tier != PluginTier.Sidecar)
                return SidecarCallResult.Fail(SidecarErrorCodes.InvalidLaunch, "Only sidecar plugins run as a process.");
            if (descriptor.State == PluginState.BlockedByStorePolicy)
                return SidecarCallResult.Fail(SidecarErrorCodes.Disabled, SidecarHostFactory.StoreEditionMessage);
            if (descriptor.State == PluginState.Suspended)
                return SidecarCallResult.Fail(SidecarErrorCodes.Suspended, "The plugin failed repeatedly and was suspended. Reload it to try again.");
            if (descriptor.State is not (PluginState.Enabled or PluginState.Faulted))
                return SidecarCallResult.Fail(SidecarErrorCodes.Disabled, "The plugin isn't enabled.");

            var session = GetOrCreateSession(descriptor, grantedPermissions, out var error);
            if (session == null) return SidecarCallResult.Fail(SidecarErrorCodes.InvalidLaunch, error);
            return await session.CallAsync(method, parameters, cancellationToken).ConfigureAwait(false);
        }

        private SidecarSession? GetOrCreateSession(PluginDescriptor descriptor, IReadOnlyCollection<string>? grantedPermissions, out string error)
        {
            var manifest = descriptor.Manifest!;
            SidecarSession? stale = null;
            try
            {
                lock (_lock)
                {
                    if (_sessions.TryGetValue(manifest.Id, out var existing))
                    {
                        if (string.Equals(existing.ContentHash, descriptor.ContentHash, StringComparison.Ordinal) &&
                            string.Equals(existing.Descriptor.FolderPath, descriptor.FolderPath, StringComparison.Ordinal))
                        {
                            error = string.Empty;
                            return existing;
                        }
                        // The plugin's files changed: never keep talking to the old binary
                        stale = existing;
                        _sessions.Remove(manifest.Id);
                    }

                    if (!SidecarLaunchSpec.TryCreate(descriptor, _options.PluginDataRoot, _options.AppVersion,
                            _options.FileSystem, out var spec, out error, requireExeExtension: _options.RequireExeExtension))
                    {
                        return null;
                    }

                    var granted = (grantedPermissions ?? manifest.Permissions)
                        .Where(p => manifest.Permissions.Contains(p, StringComparer.Ordinal))
                        .Distinct(StringComparer.Ordinal)
                        .ToArray();
                    var defaults = _options.SessionDefaults;
                    var sessionOptions = new SidecarSessionOptions
                    {
                        StartupTimeout = defaults.StartupTimeout,
                        RequestTimeout = defaults.RequestTimeout,
                        IdleTimeout = defaults.IdleTimeout,
                        IdleCheckInterval = defaults.IdleCheckInterval,
                        ShutdownGrace = defaults.ShutdownGrace,
                        HostRequestTimeout = defaults.HostRequestTimeout,
                        ExitDrainTimeout = defaults.ExitDrainTimeout,
                        MaxLineBytes = defaults.MaxLineBytes,
                        MaxResponseBytes = defaults.MaxResponseBytes,
                        MaxOutputBytesPerWindow = defaults.MaxOutputBytesPerWindow,
                        StderrRingBytes = defaults.StderrRingBytes,
                        CrashLogLines = defaults.CrashLogLines,
                        MaxConcurrentHostRequests = defaults.MaxConcurrentHostRequests,
                        MaxFaults = defaults.MaxFaults,
                        FaultWindow = defaults.FaultWindow,
                        AppVersion = _options.AppVersion,
                        Locale = _options.Locale,
                        IsDark = _options.IsDark,
                        GrantedPermissions = granted
                    };
                    var session = new SidecarSession(descriptor, spec!, _launcher, sessionOptions, _handler, _clock, _log, _knownSecrets);
                    session.Faulted += OnSessionFaulted;
                    _sessions[manifest.Id] = session;
                    return session;
                }
            }
            finally
            {
                if (stale != null)
                {
                    stale.Faulted -= OnSessionFaulted;
                    stale.Dispose();
                }
            }
        }

        private void OnSessionFaulted(object? sender, SidecarFaultEventArgs e)
        {
            try
            {
                Faulted?.Invoke(this, e);
            }
            catch (Exception)
            {
                // Subscribers must not break the host
            }
        }

        private SidecarSession? Find(string pluginId)
        {
            lock (_lock)
            {
                return pluginId != null && _sessions.TryGetValue(pluginId, out var session) ? session : null;
            }
        }

        public SidecarSessionState GetState(string pluginId) => Find(pluginId)?.State ?? SidecarSessionState.NotStarted;

        /// <summary>The session for a plugin, if one was created (diagnostics and tests).</summary>
        public SidecarSession? GetSession(string pluginId) => Find(pluginId);

        public Task StopAsync(string pluginId, CancellationToken cancellationToken = default) =>
            Find(pluginId)?.StopAsync(cancellationToken) ?? Task.CompletedTask;

        public void Kill(string pluginId)
        {
            SidecarSession? session;
            lock (_lock)
            {
                if (pluginId == null || !_sessions.Remove(pluginId, out session)) return;
            }
            session.Faulted -= OnSessionFaulted;
            session.Dispose();
        }

        public void KillAll()
        {
            List<SidecarSession> sessions;
            lock (_lock)
            {
                sessions = _sessions.Values.ToList();
                _sessions.Clear();
            }
            foreach (var session in sessions)
            {
                session.Faulted -= OnSessionFaulted;
                session.Dispose();
            }
        }

        public void ResetFaults(string pluginId) => Find(pluginId)?.ResetFaults();

        public async Task<int> StopIdleAsync()
        {
            List<SidecarSession> sessions;
            lock (_lock)
            {
                sessions = _sessions.Values.ToList();
            }
            var stopped = 0;
            foreach (var session in sessions)
            {
                if (await session.CheckIdleAsync().ConfigureAwait(false)) stopped++;
            }
            return stopped;
        }

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) == 1) return;
            KillAll();
        }
    }

    /// <summary>
    /// Store-edition host (C10, T23): never starts a process, whatever <c>plugins-state.json</c> says.
    /// </summary>
    public sealed class DisabledSidecarHost : ISidecarHost
    {
        public DisabledSidecarHost(string? reason = null)
        {
            DisabledReason = string.IsNullOrWhiteSpace(reason) ? SidecarHostFactory.StoreEditionMessage : reason;
        }

        public bool IsEnabled => false;
        public string? DisabledReason { get; }
        public IReadOnlyList<string> RunningPluginIds => Array.Empty<string>();

        public event EventHandler<SidecarFaultEventArgs>? Faulted
        {
            add { }
            remove { }
        }

        public Task<SidecarCallResult> InvokeAsync(PluginDescriptor descriptor, string method, object? parameters,
            IReadOnlyCollection<string>? grantedPermissions = null, CancellationToken cancellationToken = default) =>
            Task.FromResult(SidecarCallResult.Fail(SidecarErrorCodes.Disabled, DisabledReason!));

        public SidecarSessionState GetState(string pluginId) => SidecarSessionState.NotStarted;
        public Task StopAsync(string pluginId, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public void Kill(string pluginId) { }
        public void KillAll() { }
        public void ResetFaults(string pluginId) { }
        public Task<int> StopIdleAsync() => Task.FromResult(0);
        public void Dispose() { }
    }

    /// <summary>
    /// Creates the sidecar host for the current edition (C10 defence in depth): packaged → a
    /// <see cref="DisabledSidecarHost"/>; standalone → a <see cref="SidecarHost"/> with the
    /// <see cref="SystemProcessLauncher"/> unless a launcher is injected.
    /// </summary>
    public static class SidecarHostFactory
    {
        public const string StoreEditionMessage = PluginTierPolicy.SidecarBlockedNotice;

        public static ISidecarHost Create(
            DistributionPolicy policy,
            SidecarHostOptions options,
            ISidecarRequestHandler? handler = null,
            IProcessLauncher? launcher = null,
            Func<DateTimeOffset>? clock = null,
            Action<string>? log = null,
            Func<IEnumerable<string>>? knownSecrets = null)
        {
            if (policy == null) throw new ArgumentNullException(nameof(policy));
            return Create(policy.AllowsSidecarPlugins, options, handler, launcher, clock, log, knownSecrets);
        }

        /// <summary>Same gate from the plugin tier policy (<see cref="PluginTierPolicy.AllowsSidecarPlugins"/>).</summary>
        public static ISidecarHost Create(
            PluginTierPolicy policy,
            SidecarHostOptions options,
            ISidecarRequestHandler? handler = null,
            IProcessLauncher? launcher = null,
            Func<DateTimeOffset>? clock = null,
            Action<string>? log = null,
            Func<IEnumerable<string>>? knownSecrets = null)
        {
            if (policy == null) throw new ArgumentNullException(nameof(policy));
            return Create(policy.AllowsSidecarPlugins, options, handler, launcher, clock, log, knownSecrets);
        }

        /// <summary>Same as the policy overload, from the raw flag (tests, tools).</summary>
        public static ISidecarHost Create(
            bool allowsSidecarPlugins,
            SidecarHostOptions options,
            ISidecarRequestHandler? handler = null,
            IProcessLauncher? launcher = null,
            Func<DateTimeOffset>? clock = null,
            Action<string>? log = null,
            Func<IEnumerable<string>>? knownSecrets = null)
        {
            if (!allowsSidecarPlugins) return new DisabledSidecarHost();
            return new SidecarHost(launcher ?? new SystemProcessLauncher(), options ?? new SidecarHostOptions(), handler, clock, log, knownSecrets);
        }
    }
}
