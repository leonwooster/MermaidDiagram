using System.Collections.Generic;

namespace MermaidDiagramApp.Services
{
    /// <summary>
    /// Minimal persisted key/value settings store (implemented by <see cref="PortableKeyValueStore"/>).
    /// </summary>
    public interface IKeyValueStore
    {
        /// <summary>Attempts to read a value by key. Returns false if the key is absent.</summary>
        bool TryGetValue(string key, out object? value);

        /// <summary>Sets a value by key and persists it.</summary>
        void Set(string key, object value);

        /// <summary>
        /// Sets several values. Stores that persist to disk override this to write only once.
        /// </summary>
        void SetMany(IEnumerable<KeyValuePair<string, object>> values)
        {
            foreach (var pair in values)
            {
                Set(pair.Key, pair.Value);
            }
        }
    }
}
