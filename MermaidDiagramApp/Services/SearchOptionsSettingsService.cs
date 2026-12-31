using System;
using System.Collections.Generic;
using System.Globalization;

namespace MermaidDiagramApp.Services
{
    /// <summary>The Search view's option toggles.</summary>
    public sealed record SearchOptionsSettings(bool MatchCase, bool WholeWord, bool Regex)
    {
        public static SearchOptionsSettings Default { get; } = new(false, false, false);
    }

    /// <summary>
    /// Remembers the Search view toggles (Match case, Whole word, Regex) in the app's key/value
    /// settings store. Values are read leniently (booleans, "true"/"false" strings, numbers as
    /// non-zero = on) and never throw: anything unreadable is off.
    /// </summary>
    public sealed class SearchOptionsSettingsService
    {
        public const string MatchCaseKey = "Search.MatchCase";
        public const string WholeWordKey = "Search.WholeWord";
        public const string RegexKey = "Search.Regex";

        private readonly IKeyValueStore? _store;

        /// <summary>Uses the shared settings file in the local data folder.</summary>
        public SearchOptionsSettingsService()
            : this(TryGetDefaultStore())
        {
        }

        /// <summary>Uses an explicit store (tests pass an isolated one). A null store keeps nothing.</summary>
        internal SearchOptionsSettingsService(IKeyValueStore? store)
        {
            _store = store;
        }

        public SearchOptionsSettings Load() => new(ReadBool(MatchCaseKey), ReadBool(WholeWordKey), ReadBool(RegexKey));

        /// <summary>Writes all three toggles in one store update.</summary>
        public void Save(SearchOptionsSettings settings)
        {
            if (settings == null) throw new ArgumentNullException(nameof(settings));
            if (_store == null) return;
            try
            {
                _store.SetMany(new[]
                {
                    new KeyValuePair<string, object>(MatchCaseKey, settings.MatchCase),
                    new KeyValuePair<string, object>(WholeWordKey, settings.WholeWord),
                    new KeyValuePair<string, object>(RegexKey, settings.Regex)
                });
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"Failed to save search options: {ex.Message}");
            }
        }

        /// <summary>Lenient boolean: bool, "true"/"false" (any case), or a number (non-zero = true).</summary>
        internal static bool ToBool(object? value) => value switch
        {
            bool b => b,
            string s when bool.TryParse(s.Trim(), out var parsed) => parsed,
            string s when double.TryParse(s.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var number) => number != 0 && double.IsFinite(number),
            double d => d != 0 && double.IsFinite(d),
            int i => i != 0,
            long l => l != 0,
            _ => false
        };

        private bool ReadBool(string key)
        {
            if (_store == null) return false;
            try
            {
                return _store.TryGetValue(key, out var value) && ToBool(value);
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"Failed to read search option {key}: {ex.Message}");
                return false;
            }
        }

        private static IKeyValueStore? TryGetDefaultStore()
        {
            try
            {
                return PortableKeyValueStore.Instance;
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"Search settings unavailable: {ex.Message}");
                return null;
            }
        }
    }
}
