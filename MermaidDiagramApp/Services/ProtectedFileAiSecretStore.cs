using System;
using System.Buffers;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using MermaidDiagramApp.Models;

namespace MermaidDiagramApp.Services
{
    /// <summary>
    /// Persistent API key store (spec §3.1.4): <c>ai-secrets.dat</c> = the 8-byte magic
    /// <c>MDAISEC1</c> followed by an <see cref="IAiDataProtector"/> (DPAPI, CurrentUser) blob of the
    /// UTF-8 JSON <c>{"v":1,"keys":{"OpenAI":"…"}}</c>. Writes are atomic (<c>.tmp</c> + move);
    /// files over 64 KB are rejected; an unreadable file is renamed to <c>.unreadable</c> and treated
    /// as empty. Plaintext byte arrays are zeroed after use. Never throws.
    /// </summary>
    public sealed class ProtectedFileAiSecretStore : IAiSecretStore
    {
        /// <summary>File name inside the app data folder.</summary>
        public const string DefaultFileName = "ai-secrets.dat";

        /// <summary>File signature (ASCII).</summary>
        public const string MagicText = "MDAISEC1";

        /// <summary>DPAPI optional entropy (not secret; scopes the blob to this app).</summary>
        public const string EntropyText = "MermaidDiagramApp.AiSecrets.v1";

        public const int MaxFileBytes = 64 * 1024;

        public const string UnreadableSuffix = ".unreadable";

        public const string UnreadableWarning = "Saved AI keys couldn't be read on this Windows account. Enter them again.";

        public const string SaveFailedMessage = "The key couldn't be saved. Check that the app's data folder is writable.";

        public const string TooLargeMessage = "The key couldn't be saved (the key file would be too large).";

        private const int FormatVersion = 1;

        private static readonly byte[] Magic = Encoding.ASCII.GetBytes(MagicText);

        private readonly object _gate = new();
        private readonly string _filePath;
        private readonly IAiDataProtector _protector;
        private readonly Dictionary<AiProviderKind, string> _keys = new();

        /// <summary>Loads <paramref name="filePath"/> right away (never throws).</summary>
        public ProtectedFileAiSecretStore(string filePath, IAiDataProtector protector)
        {
            if (string.IsNullOrWhiteSpace(filePath)) throw new ArgumentException("A file path is required.", nameof(filePath));
            _filePath = filePath;
            _protector = protector ?? throw new ArgumentNullException(nameof(protector));
            Load();
        }

        public bool IsPersistent => true;

        public string FilePath => _filePath;

        /// <summary>Set when the saved file couldn't be read at load time (shown in the settings flyout).</summary>
        public string? LastLoadWarning { get; private set; }

        public event EventHandler? Changed;

        /// <summary>A fresh copy of the entropy bytes.</summary>
        public static byte[] GetEntropy() => Encoding.UTF8.GetBytes(EntropyText);

        public bool HasSecret(AiProviderKind kind)
        {
            lock (_gate) return _keys.ContainsKey(kind);
        }

        public string? GetSecret(AiProviderKind kind)
        {
            lock (_gate) return _keys.TryGetValue(kind, out var value) ? value : null;
        }

        public bool TrySetSecret(AiProviderKind kind, string secret, out string? error)
        {
            if (!Enum.IsDefined(kind))
            {
                error = "Unknown AI provider.";
                return false;
            }
            if (!AiSecretValidation.TryNormalize(secret, out var normalized, out error)) return false;

            lock (_gate)
            {
                var updated = new Dictionary<AiProviderKind, string>(_keys) { [kind] = normalized };
                if (!TryPersist(updated, out error)) return false;
                _keys[kind] = normalized;
            }

            RaiseChanged();
            return true;
        }

        public bool RemoveSecret(AiProviderKind kind)
        {
            lock (_gate)
            {
                if (!_keys.ContainsKey(kind)) return false;
                var updated = new Dictionary<AiProviderKind, string>(_keys);
                updated.Remove(kind);
                if (!TryPersist(updated, out _)) return false;
                _keys.Remove(kind);
            }

            RaiseChanged();
            return true;
        }

        private void RaiseChanged()
        {
            try
            {
                Changed?.Invoke(this, EventArgs.Empty);
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"AI key store Changed handler failed ({ex.GetType().Name}).");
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
                System.Diagnostics.Debug.WriteLine($"Saved AI keys couldn't be loaded ({ex.GetType().Name}).");
            }
        }

        private static bool TryParse(byte[] plaintext, Dictionary<AiProviderKind, string> target)
        {
            try
            {
                using var document = JsonDocument.Parse(plaintext);
                var root = document.RootElement;
                if (root.ValueKind != JsonValueKind.Object) return false;
                if (!root.TryGetProperty("v", out var version) || version.ValueKind != JsonValueKind.Number) return false;
                if (!root.TryGetProperty("keys", out var keys) || keys.ValueKind != JsonValueKind.Object) return false;

                foreach (var property in keys.EnumerateObject())
                {
                    if (property.Value.ValueKind != JsonValueKind.String) continue;
                    var name = property.Name;
                    if (name.Length == 0 || !char.IsLetter(name[0])) continue;
                    if (!Enum.TryParse<AiProviderKind>(name, ignoreCase: true, out var kind) || !Enum.IsDefined(kind)) continue;
                    if (!AiSecretValidation.TryNormalize(property.Value.GetString(), out var value, out _)) continue;
                    target[kind] = value;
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
                System.Diagnostics.Debug.WriteLine($"Unreadable AI key file couldn't be renamed ({ex.GetType().Name}).");
            }
            System.Diagnostics.Debug.WriteLine("Saved AI keys couldn't be read; the file was set aside.");
        }

        #endregion

        #region Save

        private bool TryPersist(Dictionary<AiProviderKind, string> keys, out string? error)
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
                System.Diagnostics.Debug.WriteLine($"AI keys couldn't be saved ({ex.GetType().Name}).");
                TryDelete(tmp);
                error = SaveFailedMessage;
                return false;
            }
            finally
            {
                if (plaintext != null) CryptographicOperations.ZeroMemory(plaintext);
            }
        }

        private static byte[] Serialize(Dictionary<AiProviderKind, string> keys)
        {
            var buffer = new ArrayBufferWriter<byte>(4096);
            try
            {
                using (var writer = new Utf8JsonWriter(buffer))
                {
                    writer.WriteStartObject();
                    writer.WriteNumber("v", FormatVersion);
                    writer.WriteStartObject("keys");
                    foreach (var pair in keys.OrderBy(p => (int)p.Key))
                    {
                        writer.WriteString(pair.Key.ToString(), pair.Value);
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
                System.Diagnostics.Debug.WriteLine($"Temporary AI key file couldn't be deleted ({ex.GetType().Name}).");
            }
        }

        #endregion
    }
}
