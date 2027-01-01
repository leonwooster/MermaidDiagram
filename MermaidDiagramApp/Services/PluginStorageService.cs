using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;

namespace MermaidDiagramApp.Services
{
    /// <summary>Outcome of a plugin storage call. <see cref="ValueJson"/> is raw JSON (<c>null</c> text when the key is absent).</summary>
    public sealed record PluginStorageResult(bool Ok, string? ValueJson, string? ErrorCode, string? ErrorMessage)
    {
        public static PluginStorageResult Success(string? valueJson = null) => new(true, valueJson, null, null);

        public static PluginStorageResult Fail(string code, string message) => new(false, null, code, message);
    }

    /// <summary>
    /// Per-plugin key/value storage (permission <c>storage</c>, spec §3.2.3, §7): <c>&lt;PluginDataFolder&gt;\&lt;id&gt;\storage.json</c>
    /// = <c>{"schemaVersion":1,"values":{"key": &lt;json&gt;}}</c>. Keys 1–100 characters (no control characters), each value's
    /// JSON ≤ 16 KB, whole file ≤ 256 KB; writes are atomic (<c>.tmp</c> + move). A malformed or oversized file is reset
    /// with a warning (<see cref="LastWarning"/>). Also owns the plugin's data and temp folders (reset data / uninstall).
    /// Plugin ids are checked with the manifest id shape so no id can name a path outside the data folder. Thread-safe.
    /// Never throws.
    /// </summary>
    public sealed class PluginStorageService
    {
        public const string StorageFileName = "storage.json";
        public const string TempFolderName = "temp";
        public const int SchemaVersion = 1;
        public const int MaxKeyLength = PluginHostRequestValidator.MaxStorageKeyLength;
        public const int MaxValueBytes = PluginHostRequestValidator.MaxStorageValueBytes;
        public const int MaxTotalBytes = 256 * 1024;

        public const string ResetWarning = "The plugin's stored data couldn't be read and was reset.";

        private readonly object _gate = new();
        private readonly string _dataFolder;

        /// <param name="pluginDataFolder">The storage paths' <c>PluginDataFolder</c> (<c>plugin-data</c>).</param>
        public PluginStorageService(string pluginDataFolder)
        {
            if (string.IsNullOrWhiteSpace(pluginDataFolder)) throw new ArgumentException("A data folder is required.", nameof(pluginDataFolder));
            _dataFolder = Path.GetFullPath(pluginDataFolder);
        }

        public string DataFolder => _dataFolder;

        /// <summary>The last reset warning (malformed file), or null.</summary>
        public string? LastWarning { get; private set; }

        /// <summary><c>plugin-data\&lt;id&gt;</c>, or null for an invalid id.</summary>
        public string? GetPluginFolder(string? pluginId)
        {
            if (!PluginSecretKeys.IsValidPluginId(pluginId) || PluginPathSafety.IsDeviceName(pluginId!)) return null;
            return PluginPathSafety.ResolveInside(_dataFolder, new[] { pluginId! });
        }

        /// <summary><c>plugin-data\&lt;id&gt;\temp</c>, or null for an invalid id (not created).</summary>
        public string? GetTempFolder(string? pluginId)
        {
            var folder = GetPluginFolder(pluginId);
            return folder == null ? null : Path.Combine(folder, TempFolderName);
        }

        public PluginStorageResult Get(string? pluginId, string? key)
        {
            if (!CheckKey(key, out var keyError)) return keyError!;
            var folder = GetPluginFolder(pluginId);
            if (folder == null) return InvalidPlugin();
            lock (_gate)
            {
                var values = Load(folder);
                return PluginStorageResult.Success(values.TryGetValue(key!, out var raw) ? raw : "null");
            }
        }

        public PluginStorageResult Set(string? pluginId, string? key, string? valueJson)
        {
            if (!CheckKey(key, out var keyError)) return keyError!;
            var folder = GetPluginFolder(pluginId);
            if (folder == null) return InvalidPlugin();
            if (string.IsNullOrEmpty(valueJson)) return PluginStorageResult.Fail(PluginHostErrorCodes.InvalidParams, "'value' is required.");
            if (Encoding.UTF8.GetByteCount(valueJson) > MaxValueBytes)
            {
                return PluginStorageResult.Fail(PluginHostErrorCodes.TooLarge, "Stored values are limited to 16 KB.");
            }

            string normalized;
            try
            {
                using var document = JsonDocument.Parse(valueJson, new JsonDocumentOptions { MaxDepth = 32 });
                normalized = document.RootElement.GetRawText();
            }
            catch (Exception)
            {
                return PluginStorageResult.Fail(PluginHostErrorCodes.InvalidParams, "'value' must be JSON.");
            }

            lock (_gate)
            {
                var values = Load(folder);
                values[key!] = normalized;
                var bytes = Serialize(values);
                if (bytes.Length > MaxTotalBytes)
                {
                    return PluginStorageResult.Fail(PluginHostErrorCodes.TooLarge, "This plugin's storage is full (256 KB).");
                }
                return TryWrite(folder, bytes)
                    ? PluginStorageResult.Success()
                    : PluginStorageResult.Fail(PluginHostErrorCodes.HostError, "The value couldn't be saved.");
            }
        }

        public PluginStorageResult Delete(string? pluginId, string? key)
        {
            if (!CheckKey(key, out var keyError)) return keyError!;
            var folder = GetPluginFolder(pluginId);
            if (folder == null) return InvalidPlugin();
            lock (_gate)
            {
                var values = Load(folder);
                if (!values.Remove(key!)) return PluginStorageResult.Success();
                return TryWrite(folder, Serialize(values))
                    ? PluginStorageResult.Success()
                    : PluginStorageResult.Fail(PluginHostErrorCodes.HostError, "The value couldn't be deleted.");
            }
        }

        /// <summary>All keys stored for a plugin (ordinal order).</summary>
        public IReadOnlyList<string> GetKeys(string? pluginId)
        {
            var folder = GetPluginFolder(pluginId);
            if (folder == null) return Array.Empty<string>();
            lock (_gate) return Load(folder).Keys.OrderBy(k => k, StringComparer.Ordinal).ToList();
        }

        /// <summary>
        /// Deletes <c>plugin-data\&lt;id&gt;</c> (storage, temp) — "Reset data…" and uninstall with "Also delete its data".
        /// Refuses a data folder that is a link. True when nothing is left.
        /// </summary>
        public bool DeleteData(string? pluginId)
        {
            var folder = GetPluginFolder(pluginId);
            if (folder == null) return false;
            lock (_gate)
            {
                try
                {
                    var info = new DirectoryInfo(folder);
                    if (!info.Exists) return true;
                    if (PluginPathSafety.IsReparsePoint(info))
                    {
                        // Remove the link itself, never what it points to.
                        info.Delete();
                        return true;
                    }
                    info.Delete(recursive: true);
                    return true;
                }
                catch (Exception ex)
                {
                    System.Diagnostics.Debug.WriteLine($"Plugin data couldn't be deleted ({ex.GetType().Name}).");
                    return false;
                }
            }
        }

        private static bool CheckKey(string? key, out PluginStorageResult? error)
        {
            error = null;
            if (string.IsNullOrEmpty(key))
            {
                error = PluginStorageResult.Fail(PluginHostErrorCodes.InvalidParams, "'key' is required.");
                return false;
            }
            if (key.Length > MaxKeyLength)
            {
                error = PluginStorageResult.Fail(PluginHostErrorCodes.TooLarge, "Storage keys are limited to 100 characters.");
                return false;
            }
            if (key.Any(char.IsControl))
            {
                error = PluginStorageResult.Fail(PluginHostErrorCodes.InvalidParams, "Storage keys can't contain control characters.");
                return false;
            }
            return true;
        }

        private static PluginStorageResult InvalidPlugin() =>
            PluginStorageResult.Fail(PluginHostErrorCodes.InvalidParams, "Unknown plugin.");

        private Dictionary<string, string> Load(string folder)
        {
            var values = new Dictionary<string, string>(StringComparer.Ordinal);
            var path = Path.Combine(folder, StorageFileName);
            try
            {
                var info = new FileInfo(path);
                if (!info.Exists) return values;
                if (PluginPathSafety.IsReparsePoint(info) || info.Length > MaxTotalBytes)
                {
                    Reset(path);
                    return values;
                }

                using var document = JsonDocument.Parse(File.ReadAllBytes(path), new JsonDocumentOptions { MaxDepth = 40 });
                var root = document.RootElement;
                if (root.ValueKind != JsonValueKind.Object
                    || !root.TryGetProperty("values", out var stored) || stored.ValueKind != JsonValueKind.Object)
                {
                    Reset(path);
                    return values;
                }
                foreach (var property in stored.EnumerateObject())
                {
                    if (property.Name.Length == 0 || property.Name.Length > MaxKeyLength || property.Name.Any(char.IsControl)) continue;
                    values[property.Name] = property.Value.GetRawText();
                }
                return values;
            }
            catch (Exception)
            {
                Reset(path);
                return new Dictionary<string, string>(StringComparer.Ordinal);
            }
        }

        private void Reset(string path)
        {
            LastWarning = ResetWarning;
            try
            {
                if (File.Exists(path)) File.Delete(path);
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"Malformed plugin storage couldn't be removed ({ex.GetType().Name}).");
            }
        }

        private static byte[] Serialize(Dictionary<string, string> values)
        {
            using var stream = new MemoryStream();
            using (var writer = new Utf8JsonWriter(stream))
            {
                writer.WriteStartObject();
                writer.WriteNumber("schemaVersion", SchemaVersion);
                writer.WriteStartObject("values");
                foreach (var pair in values.OrderBy(p => p.Key, StringComparer.Ordinal))
                {
                    writer.WritePropertyName(pair.Key);
                    writer.WriteRawValue(pair.Value, skipInputValidation: false);
                }
                writer.WriteEndObject();
                writer.WriteEndObject();
            }
            return stream.ToArray();
        }

        private static bool TryWrite(string folder, byte[] bytes)
        {
            var path = Path.Combine(folder, StorageFileName);
            var tmp = path + ".tmp";
            try
            {
                var info = new DirectoryInfo(folder);
                if (info.Exists && PluginPathSafety.IsReparsePoint(info)) return false;
                Directory.CreateDirectory(folder);
                using (var stream = new FileStream(tmp, FileMode.Create, FileAccess.Write, FileShare.None))
                {
                    stream.Write(bytes, 0, bytes.Length);
                    stream.Flush(flushToDisk: true);
                }
                File.Move(tmp, path, overwrite: true);
                return true;
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"Plugin storage couldn't be saved ({ex.GetType().Name}).");
                try { if (File.Exists(tmp)) File.Delete(tmp); } catch (Exception) { }
                return false;
            }
        }
    }
}
