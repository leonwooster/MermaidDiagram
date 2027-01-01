using System;
using System.Buffers;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace MermaidDiagramApp.Services
{
    /// <summary>
    /// Persistent plugin secret store (spec §0.1, §7, T16): <c>plugin-secrets.dat</c> = the 9-byte magic
    /// <c>MDPLGSEC1</c> followed by an <see cref="IAiDataProtector"/> (DPAPI, CurrentUser; the same
    /// <see cref="DpapiAiDataProtector"/> as the AI and publish stores) blob of the UTF-8 JSON
    /// <c>{"v":1,"secrets":{"acme.plantuml/api-token":"…"}}</c> with entropy <c>MermaidDiagramApp.PluginSecrets.v1</c>.
    /// Writes are atomic (<c>.tmp</c> + move); files over 64 KB are rejected; an unreadable file is renamed to
    /// <c>.unreadable</c> and treated as empty. Plaintext byte arrays are zeroed after use. Never throws. This is the
    /// only source file that names the plugin secrets file.
    /// </summary>
    public sealed class ProtectedFilePluginSecretStore : IPluginSecretStore
    {
        /// <summary>File name inside the app data folder.</summary>
        public const string DefaultFileName = "plugin-secrets.dat";

        /// <summary>File signature (ASCII).</summary>
        public const string MagicText = "MDPLGSEC1";

        /// <summary>DPAPI optional entropy (not secret; scopes the blob to this app and purpose).</summary>
        public const string EntropyText = "MermaidDiagramApp.PluginSecrets.v1";

        public const int MaxFileBytes = 64 * 1024;

        public const string UnreadableSuffix = ".unreadable";

        public const string UnreadableWarning = "Saved plugin secrets couldn't be read on this Windows account. Enter them again.";

        public const string SaveFailedMessage = "The secret couldn't be saved. Check that the app's data folder is writable.";

        public const string TooLargeMessage = "The secret couldn't be saved (the secrets file would be too large).";

        private const int FormatVersion = 1;

        private static readonly byte[] Magic = Encoding.ASCII.GetBytes(MagicText);

        private readonly object _gate = new();
        private readonly string _filePath;
        private readonly IAiDataProtector _protector;
        private readonly Dictionary<string, string> _keys = new(StringComparer.Ordinal);

        /// <summary>Loads <paramref name="filePath"/> right away (never throws).</summary>
        public ProtectedFilePluginSecretStore(string filePath, IAiDataProtector protector)
        {
            if (string.IsNullOrWhiteSpace(filePath)) throw new ArgumentException("A file path is required.", nameof(filePath));
            _filePath = filePath;
            _protector = protector ?? throw new ArgumentNullException(nameof(protector));
            Load();
        }

        public bool IsPersistent => true;

        public string FilePath => _filePath;

        /// <summary>Set when the saved file couldn't be read at load time (shown in the Plugin Manager).</summary>
        public string? LastLoadWarning { get; private set; }

        public event EventHandler? Changed;

        /// <summary>A fresh copy of the entropy bytes.</summary>
        public static byte[] GetEntropy() => Encoding.UTF8.GetBytes(EntropyText);

        public bool HasSecret(string pluginId, string secretName)
        {
            var key = PluginSecretKeys.Build(pluginId, secretName);
            if (key == null) return false;
            lock (_gate) return _keys.ContainsKey(key);
        }

        public string? GetSecret(string pluginId, string secretName)
        {
            var key = PluginSecretKeys.Build(pluginId, secretName);
            if (key == null) return null;
            lock (_gate) return _keys.TryGetValue(key, out var value) ? value : null;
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

            lock (_gate)
            {
                var updated = new Dictionary<string, string>(_keys, StringComparer.Ordinal) { [key] = normalized };
                if (!TryPersist(updated, out error)) return false;
                _keys[key] = normalized;
            }

            RaiseChanged();
            return true;
        }

        public bool RemoveSecret(string pluginId, string secretName)
        {
            var key = PluginSecretKeys.Build(pluginId, secretName);
            if (key == null) return false;
            lock (_gate)
            {
                if (!_keys.ContainsKey(key)) return false;
                var updated = new Dictionary<string, string>(_keys, StringComparer.Ordinal);
                updated.Remove(key);
                if (!TryPersist(updated, out _)) return false;
                _keys.Remove(key);
            }

            RaiseChanged();
            return true;
        }

        public int RemoveAllForPlugin(string pluginId)
        {
            if (!PluginSecretKeys.IsValidPluginId(pluginId)) return 0;
            var prefix = PluginSecretKeys.Prefix(pluginId);
            int removed;
            lock (_gate)
            {
                var doomed = _keys.Keys.Where(k => k.StartsWith(prefix, StringComparison.Ordinal)).ToList();
                if (doomed.Count == 0) return 0;
                var updated = new Dictionary<string, string>(_keys, StringComparer.Ordinal);
                foreach (var key in doomed) updated.Remove(key);
                if (!TryPersist(updated, out _)) return 0;
                foreach (var key in doomed) _keys.Remove(key);
                removed = doomed.Count;
            }

            RaiseChanged();
            return removed;
        }

        public IReadOnlyList<string> GetSecretNames(string pluginId)
        {
            if (!PluginSecretKeys.IsValidPluginId(pluginId)) return Array.Empty<string>();
            var prefix = PluginSecretKeys.Prefix(pluginId);
            lock (_gate)
            {
                return _keys.Keys.Where(k => k.StartsWith(prefix, StringComparison.Ordinal))
                    .Select(k => k.Substring(prefix.Length)).OrderBy(n => n, StringComparer.Ordinal).ToList();
            }
        }

        public IReadOnlyList<string> GetSecretValuesForRedaction(string pluginId)
        {
            if (!PluginSecretKeys.IsValidPluginId(pluginId)) return Array.Empty<string>();
            var prefix = PluginSecretKeys.Prefix(pluginId);
            lock (_gate)
            {
                return _keys.Where(p => p.Key.StartsWith(prefix, StringComparison.Ordinal)).Select(p => p.Value).ToList();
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

        #region Load

        private void Load()
        {
            try
            {
                if (!File.Exists(_filePath)) return;

                var info = new FileInfo(_filePath);
                if (info.Length > MaxFileBytes || info.Length < Magic.Length)
                {
                    SetAside();
                    return;
                }

                var bytes = File.ReadAllBytes(_filePath);
                if (bytes.Length > MaxFileBytes || !bytes.AsSpan().StartsWith(Magic))
                {
                    SetAside();
                    return;
                }

                byte[]? plaintext = null;
                try
                {
                    plaintext = _protector.Unprotect(bytes.AsSpan(Magic.Length).ToArray(), GetEntropy());
                    if (!TryParse(plaintext, _keys))
                    {
                        _keys.Clear();
                        SetAside();
                    }
                }
                catch (CryptographicException)
                {
                    _keys.Clear();
                    SetAside();
                }
                finally
                {
                    if (plaintext != null) CryptographicOperations.ZeroMemory(plaintext);
                }
            }
            catch (Exception ex)
            {
                // I/O or platform failure: keep the file untouched and start empty for this session.
                _keys.Clear();
                System.Diagnostics.Debug.WriteLine($"Saved plugin secrets couldn't be loaded ({ex.GetType().Name}).");
            }
        }

        private static bool TryParse(byte[] plaintext, Dictionary<string, string> target)
        {
            try
            {
                using var document = JsonDocument.Parse(plaintext);
                var root = document.RootElement;
                if (root.ValueKind != JsonValueKind.Object) return false;
                if (!root.TryGetProperty("v", out var version) || version.ValueKind != JsonValueKind.Number) return false;
                if (!root.TryGetProperty("secrets", out var secrets) || secrets.ValueKind != JsonValueKind.Object) return false;

                foreach (var property in secrets.EnumerateObject())
                {
                    if (property.Value.ValueKind != JsonValueKind.String) continue;
                    if (!PluginSecretKeys.TrySplit(property.Name, out _, out _)) continue;
                    if (!AiSecretValidation.TryNormalize(property.Value.GetString(), out var value, out _)) continue;
                    target[property.Name] = value;
                }
                return true;
            }
            catch (JsonException)
            {
                return false;
            }
        }

        /// <summary>Renames the unreadable file to <c>.unreadable</c> (overwrite) and records the warning. Logs no content.</summary>
        private void SetAside()
        {
            LastLoadWarning = UnreadableWarning;
            try
            {
                File.Move(_filePath, _filePath + UnreadableSuffix, overwrite: true);
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"Unreadable plugin secret file couldn't be renamed ({ex.GetType().Name}).");
            }
            System.Diagnostics.Debug.WriteLine("Saved plugin secrets couldn't be read; the file was set aside.");
        }

        #endregion

        #region Save

        private bool TryPersist(Dictionary<string, string> keys, out string? error)
        {
            error = null;
            byte[]? plaintext = null;
            var tmp = _filePath + ".tmp";
            try
            {
                plaintext = Serialize(keys);
                var blob = _protector.Protect(plaintext, GetEntropy());
                if (blob.Length + Magic.Length > MaxFileBytes)
                {
                    error = TooLargeMessage;
                    return false;
                }

                var directory = Path.GetDirectoryName(Path.GetFullPath(_filePath));
                if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);

                using (var stream = new FileStream(tmp, FileMode.Create, FileAccess.Write, FileShare.None))
                {
                    stream.Write(Magic, 0, Magic.Length);
                    stream.Write(blob, 0, blob.Length);
                    stream.Flush(flushToDisk: true);
                }
                File.Move(tmp, _filePath, overwrite: true);
                LastLoadWarning = null;
                return true;
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"Plugin secrets couldn't be saved ({ex.GetType().Name}).");
                TryDelete(tmp);
                error = SaveFailedMessage;
                return false;
            }
            finally
            {
                if (plaintext != null) CryptographicOperations.ZeroMemory(plaintext);
            }
        }

        private static byte[] Serialize(Dictionary<string, string> keys)
        {
            var buffer = new ArrayBufferWriter<byte>(4096);
            try
            {
                using (var writer = new Utf8JsonWriter(buffer))
                {
                    writer.WriteStartObject();
                    writer.WriteNumber("v", FormatVersion);
                    writer.WriteStartObject("secrets");
                    foreach (var pair in keys.OrderBy(p => p.Key, StringComparer.Ordinal))
                    {
                        writer.WriteString(pair.Key, pair.Value);
                    }
                    writer.WriteEndObject();
                    writer.WriteEndObject();
                }
                return buffer.WrittenSpan.ToArray();
            }
            finally
            {
                buffer.Clear(); // zeroes the written plaintext
            }
        }

        private static void TryDelete(string path)
        {
            try
            {
                if (File.Exists(path)) File.Delete(path);
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"Temporary plugin secret file couldn't be deleted ({ex.GetType().Name}).");
            }
        }

        #endregion
    }
}
