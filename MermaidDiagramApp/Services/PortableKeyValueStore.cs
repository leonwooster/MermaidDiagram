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

        /// <summary>Sets a value by key and persists the store to disk.</summary>
        public void Set(string key, object value)
        {
            lock (_gate)
            {
                var json = JsonSerializer.SerializeToElement(value);
                _values[key] = json;
                Save();
            }
        }

        private void Save()
        {
            try
            {
                var json = JsonSerializer.Serialize(_values, new JsonSerializerOptions { WriteIndented = true });
                File.WriteAllText(_filePath, json);
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"PortableKeyValueStore save failed: {ex.Message}");
            }
        }

        private static Dictionary<string, JsonElement> Load(string filePath)
        {
            try
            {
                if (File.Exists(filePath))
                {
                    var json = File.ReadAllText(filePath);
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

            return new Dictionary<string, JsonElement>();
        }
    }
}
