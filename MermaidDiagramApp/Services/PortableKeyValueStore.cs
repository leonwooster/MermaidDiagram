using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;

namespace MermaidDiagramApp.Services
{
    /// <summary>
    /// A simple JSON-file-backed key/value store used as a replacement for
    /// <c>ApplicationData.Current.LocalSettings</c> when the app runs unpackaged (portable).
    /// Values are persisted to <c>settings.json</c> under <see cref="AppEnvironment.LocalDataPath"/>.
    /// Thread-safe for the simple read/write patterns used by the settings services.
    /// </summary>
    public sealed class PortableKeyValueStore : IKeyValueStore
    {
        private static readonly Lazy<PortableKeyValueStore> _instance = new(() => new PortableKeyValueStore());

        /// <summary>Shared instance backed by <c>settings.json</c> in the local data folder.</summary>
        public static PortableKeyValueStore Instance => _instance.Value;

        private readonly object _gate = new();
        private readonly string _filePath;
        private Dictionary<string, JsonElement> _values;

        private PortableKeyValueStore()
            : this(Path.Combine(AppEnvironment.LocalDataPath, "settings.json"))
        {
        }

        /// <summary>Creates a store backed by an explicit file (used by tests).</summary>
        internal PortableKeyValueStore(string filePath)
        {
            _filePath = filePath;
            _values = Load(_filePath);
        }

        /// <summary>Attempts to read a value by key. Returns false if the key is absent.</summary>
        public bool TryGetValue(string key, out object? value)
        {
            lock (_gate)
            {
                if (_values.TryGetValue(key, out var element))
                {
                    value = element.ValueKind switch
                    {
                        JsonValueKind.True or JsonValueKind.False => element.GetBoolean(),
                        JsonValueKind.Number => element.TryGetInt64(out var l) ? l : element.GetDouble(),
                        JsonValueKind.String => element.GetString(),
                        _ => element.ToString()
                    };
                    return true;
                }
            }

            value = null;
            return false;
        }

        /// <summary>Sets a value by key and persists the store to disk (skipped if unchanged).</summary>
        public void Set(string key, object value)
        {
            lock (_gate)
            {
                if (SetInMemory(key, value))
                {
                    Save();
                }
            }
        }

        /// <summary>Sets several values and persists the store with a single write.</summary>
        public void SetMany(IEnumerable<KeyValuePair<string, object>> values)
        {
            lock (_gate)
            {
                var changed = false;
                foreach (var pair in values)
                {
                    changed |= SetInMemory(pair.Key, pair.Value);
                }

                if (changed)
                {
                    Save();
                }
            }
        }

        /// <summary>Updates the cached value; returns false when it already had that value.</summary>
        private bool SetInMemory(string key, object value)
        {
            var json = JsonSerializer.SerializeToElement(value);
            if (_values.TryGetValue(key, out var existing)
                && existing.ValueKind == json.ValueKind
                && existing.GetRawText() == json.GetRawText())
            {
                return false;
            }

            _values[key] = json;
            return true;
        }

        /// <summary>
        /// Writes the whole store atomically: the JSON goes to a temp file first, which then replaces
        /// the settings file, so a crash or power loss mid-write never leaves a truncated file.
        /// </summary>
        private void Save()
        {
            var tempPath = _filePath + ".tmp";
            try
            {
                var directory = Path.GetDirectoryName(_filePath);
                if (!string.IsNullOrEmpty(directory))
                {
                    Directory.CreateDirectory(directory);
                }

                var json = JsonSerializer.Serialize(_values, new JsonSerializerOptions { WriteIndented = true });
                File.WriteAllText(tempPath, json);
                File.Move(tempPath, _filePath, overwrite: true);
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"PortableKeyValueStore save failed: {ex.Message}");
                try
                {
                    File.Delete(tempPath);
                }
                catch
                {
                    // Best effort
                }
            }
        }

        private static Dictionary<string, JsonElement> Load(string filePath)
        {
            try
            {
                if (File.Exists(filePath))
                {
                    var json = File.ReadAllText(filePath);
                    if (string.IsNullOrWhiteSpace(json))
                    {
                        return new Dictionary<string, JsonElement>();
                    }

                    var parsed = JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(json);
                    if (parsed != null)
                    {
                        return parsed;
                    }
                }
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"PortableKeyValueStore load failed: {ex.Message}");
            }

            // Unreadable or corrupt: keep a copy before the next save replaces it, so the user's
            // other settings can still be recovered by hand.
            BackUpCorruptFile(filePath);
            return new Dictionary<string, JsonElement>();
        }

        private static void BackUpCorruptFile(string filePath)
        {
            try
            {
                if (File.Exists(filePath))
                {
                    File.Copy(filePath, filePath + ".corrupt", overwrite: true);
                }
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"PortableKeyValueStore backup failed: {ex.Message}");
            }
        }
    }
}
