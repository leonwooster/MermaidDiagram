using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace MermaidDiagramApp.Services
{
    /// <summary>
    /// Stores secrets the user entered for Tier 2 (sidecar) plugins, keyed <c>&lt;pluginId&gt;/&lt;secretName&gt;</c>
    /// (spec §0.1, §3.7.2 <c>host/getSecret</c>, T16). Secrets never go to settings.json, plugins-state.json, logs or
    /// UI text. Values follow <see cref="AiSecretValidation.TryNormalize"/> (trim, 8–512 printable ASCII).
    /// Implementations never throw.
    /// </summary>
    public interface IPluginSecretStore
    {
        /// <summary>False for a session-only (in-memory) store.</summary>
        bool IsPersistent { get; }

        bool HasSecret(string pluginId, string secretName);

        /// <summary>The value, or null when none is saved or the key is invalid.</summary>
        string? GetSecret(string pluginId, string secretName);

        /// <summary>Validates and stores the value. <paramref name="error"/> is user-facing and never echoes the value.</summary>
        bool TrySetSecret(string pluginId, string secretName, string secret, out string? error);

        /// <summary>Removes one secret; true when one was removed.</summary>
        bool RemoveSecret(string pluginId, string secretName);

        /// <summary>Removes every secret of <paramref name="pluginId"/> (uninstall / reset data); returns how many were removed.</summary>
        int RemoveAllForPlugin(string pluginId);

        /// <summary>Names of the secrets saved for <paramref name="pluginId"/> (ordinal order). Values are not returned.</summary>
        IReadOnlyList<string> GetSecretNames(string pluginId);

        /// <summary>Every saved value of <paramref name="pluginId"/>, for log redaction only.</summary>
        IReadOnlyList<string> GetSecretValuesForRedaction(string pluginId);

        /// <summary>Raised after a secret was added, replaced or removed.</summary>
        event EventHandler? Changed;
    }

    /// <summary>Key rules and messages shared by the plugin secret stores.</summary>
    public static class PluginSecretKeys
    {
        public const int MaxPluginIdLength = 64;

        public const string InvalidKeyMessage = "Unknown plugin secret.";

        /// <summary>Manifest id shape (<see cref="PluginIdRules.IsValidIdFormat"/>, 3–64 characters, lowercase reverse-DNS).</summary>
        public static bool IsValidPluginId(string? pluginId) =>
            !string.IsNullOrEmpty(pluginId) && pluginId.Length <= MaxPluginIdLength && PluginIdRules.IsValidIdFormat(pluginId);

        /// <summary>Manifest secret name shape (<see cref="PluginIdRules.IsValidSecretName"/>).</summary>
        public static bool IsValidSecretName(string? secretName) => PluginIdRules.IsValidSecretName(secretName);

        /// <summary><c>pluginId/secretName</c> when both parts are valid; null otherwise.</summary>
        public static string? Build(string? pluginId, string? secretName) =>
            IsValidPluginId(pluginId) && IsValidSecretName(secretName) ? pluginId + "/" + secretName : null;

        /// <summary>Splits a stored key; false for anything that isn't exactly <c>validId/validName</c>.</summary>
        public static bool TrySplit(string? key, out string pluginId, out string secretName)
        {
            pluginId = secretName = string.Empty;
            if (string.IsNullOrEmpty(key)) return false;
            var slash = key.IndexOf('/');
            if (slash <= 0 || slash != key.LastIndexOf('/')) return false;
            var id = key.Substring(0, slash);
            var name = key.Substring(slash + 1);
            if (!IsValidPluginId(id) || !IsValidSecretName(name)) return false;
            pluginId = id;
            secretName = name;
            return true;
        }

        internal static string Prefix(string pluginId) => pluginId + "/";
    }

    /// <summary>Session-only plugin secret store (non-Windows hosts, tests, or DPAPI unavailable).</summary>
    public sealed class InMemoryPluginSecretStore : IPluginSecretStore
    {
        private readonly object _gate = new();
        private readonly Dictionary<string, string> _secrets = new(StringComparer.Ordinal);

        public bool IsPersistent => false;

        public event EventHandler? Changed;

        public bool HasSecret(string pluginId, string secretName)
        {
            var key = PluginSecretKeys.Build(pluginId, secretName);
            if (key == null) return false;
            lock (_gate) return _secrets.ContainsKey(key);
        }

        public string? GetSecret(string pluginId, string secretName)
        {
            var key = PluginSecretKeys.Build(pluginId, secretName);
            if (key == null) return null;
            lock (_gate) return _secrets.TryGetValue(key, out var value) ? value : null;
        }

        public bool TrySetSecret(string pluginId, string secretName, string secret, out string? error)
        {
            var key = PluginSecretKeys.Build(pluginId, secretName);
            if (key == null)
            {
                error = PluginSecretKeys.InvalidKeyMessage;
                return false;
            }
            if (!AiSecretValidation.TryNormalize(secret, out var normalized, out error)) return false;
            lock (_gate) _secrets[key] = normalized;
            RaiseChanged();
            return true;
        }

        public bool RemoveSecret(string pluginId, string secretName)
        {
            var key = PluginSecretKeys.Build(pluginId, secretName);
            if (key == null) return false;
            bool removed;
            lock (_gate) removed = _secrets.Remove(key);
            if (removed) RaiseChanged();
            return removed;
        }

        public int RemoveAllForPlugin(string pluginId)
        {
            if (!PluginSecretKeys.IsValidPluginId(pluginId)) return 0;
            var prefix = PluginSecretKeys.Prefix(pluginId);
            int removed;
            lock (_gate)
            {
                var keys = _secrets.Keys.Where(k => k.StartsWith(prefix, StringComparison.Ordinal)).ToList();
                foreach (var key in keys) _secrets.Remove(key);
                removed = keys.Count;
            }
            if (removed > 0) RaiseChanged();
            return removed;
        }

        public IReadOnlyList<string> GetSecretNames(string pluginId)
        {
            if (!PluginSecretKeys.IsValidPluginId(pluginId)) return Array.Empty<string>();
            var prefix = PluginSecretKeys.Prefix(pluginId);
            lock (_gate)
            {
                return _secrets.Keys.Where(k => k.StartsWith(prefix, StringComparison.Ordinal))
                    .Select(k => k.Substring(prefix.Length)).OrderBy(n => n, StringComparer.Ordinal).ToList();
            }
        }

        public IReadOnlyList<string> GetSecretValuesForRedaction(string pluginId)
        {
            if (!PluginSecretKeys.IsValidPluginId(pluginId)) return Array.Empty<string>();
            var prefix = PluginSecretKeys.Prefix(pluginId);
            lock (_gate)
            {
                return _secrets.Where(p => p.Key.StartsWith(prefix, StringComparison.Ordinal)).Select(p => p.Value).ToList();
            }
        }

        private void RaiseChanged()
        {
            try
            {
                Changed?.Invoke(this, EventArgs.Empty);
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"Plugin secret store Changed handler failed ({ex.GetType().Name}).");
            }
        }
    }

    /// <summary>Creates the app's <see cref="IPluginSecretStore"/> (mirrors <see cref="PublishSecretStoreFactory"/>).</summary>
    public static class PluginSecretStoreFactory
    {
        /// <summary>The file name inside the data folder (defined once, on <see cref="ProtectedFilePluginSecretStore"/>).</summary>
        public const string FileName = ProtectedFilePluginSecretStore.DefaultFileName;

        /// <summary>
        /// Windows: <see cref="ProtectedFilePluginSecretStore"/> over <see cref="DpapiAiDataProtector"/> at
        /// <paramref name="filePath"/> (the storage paths' plugin secrets file). Any failure, or another OS:
        /// <see cref="InMemoryPluginSecretStore"/>. Never throws.
        /// </summary>
        public static IPluginSecretStore CreateDefault(string filePath)
        {
            if (!OperatingSystem.IsWindows() || string.IsNullOrWhiteSpace(filePath)) return new InMemoryPluginSecretStore();
            try
            {
                return CreateWithFallback(filePath, new DpapiAiDataProtector());
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"Plugin secret storage unavailable ({ex.GetType().Name}); secrets are kept for this session only.");
                return new InMemoryPluginSecretStore();
            }
        }

        /// <summary>A file store after a protect/unprotect self-test; in-memory when anything throws. Never throws.</summary>
        public static IPluginSecretStore CreateWithFallback(string filePath, IAiDataProtector protector)
        {
            try
            {
                var probe = Encoding.UTF8.GetBytes("probe");
                var entropy = ProtectedFilePluginSecretStore.GetEntropy();
                var roundTrip = protector.Unprotect(protector.Protect(probe, entropy), entropy);
                if (!roundTrip.AsSpan().SequenceEqual(probe)) throw new InvalidOperationException("Protector self-test failed.");
                return new ProtectedFilePluginSecretStore(filePath, protector);
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"Plugin secret storage unavailable ({ex.GetType().Name}); secrets are kept for this session only.");
                return new InMemoryPluginSecretStore();
            }
        }
    }
}
