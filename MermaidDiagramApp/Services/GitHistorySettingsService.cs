using System;
using System.Globalization;

namespace MermaidDiagramApp.Services
{
    /// <summary>
    /// Diagram History preferences in the key/value settings store: how many commits the timeline
    /// loads (<c>GitHistory.MaxCommits</c>, 50, clamped 1..500) and the page's "Dim unchanged"
    /// checkbox (<c>GitHistory.DimUnchanged</c>, on). Values are read leniently (ints that come
    /// back as double/long, numeric strings, "true"/"false"); never throws.
    /// </summary>
    public sealed class GitHistorySettingsService
    {
        public const string MaxCommitsKey = "GitHistory.MaxCommits";
        public const string DimUnchangedKey = "GitHistory.DimUnchanged";
        public const int DefaultMaxCommits = GitDiagramHistoryService.DefaultMaxCommits;
        public const int MinMaxCommits = 1;
        public const int MaxMaxCommits = GitDiagramHistoryService.MaxCommitsLimit;
        public const bool DefaultDimUnchanged = true;

        private readonly IKeyValueStore? _store;

        /// <summary>Uses the shared settings file in the local data folder.</summary>
        public GitHistorySettingsService()
            : this(TryGetDefaultStore())
        {
        }

        /// <summary>Uses an explicit store (tests pass an in-memory one); null keeps nothing between launches.</summary>
        internal GitHistorySettingsService(IKeyValueStore? store)
        {
            _store = store;
        }

        public int LoadMaxCommits()
        {
            if (_store == null) return DefaultMaxCommits;
            try
            {
                return _store.TryGetValue(MaxCommitsKey, out var value) ? ReadMaxCommits(value) : DefaultMaxCommits;
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"Failed to read {MaxCommitsKey}: {ex.Message}");
                return DefaultMaxCommits;
            }
        }

        public void SaveMaxCommits(int maxCommits) => Save(MaxCommitsKey, ClampMaxCommits(maxCommits));

        public bool LoadDimUnchanged()
        {
            if (_store == null) return DefaultDimUnchanged;
            try
            {
                return _store.TryGetValue(DimUnchangedKey, out var value)
                    ? InspectorSettingsService.ReadBool(value, DefaultDimUnchanged)
                    : DefaultDimUnchanged;
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"Failed to read {DimUnchangedKey}: {ex.Message}");
                return DefaultDimUnchanged;
            }
        }

        public void SaveDimUnchanged(bool dim) => Save(DimUnchangedKey, dim);

        public static int ClampMaxCommits(int maxCommits) => System.Math.Clamp(maxCommits, MinMaxCommits, MaxMaxCommits);

        /// <summary>int/long/double/decimal or a numeric string, rounded and clamped; anything else gives the default.</summary>
        internal static int ReadMaxCommits(object? value)
        {
            double number;
            switch (value)
            {
                case int i: return ClampMaxCommits(i);
                case long l: return (int)System.Math.Clamp(l, MinMaxCommits, MaxMaxCommits);
                case double d: number = d; break;
                case float f: number = f; break;
                case decimal m: number = (double)m; break;
                case short s: number = s; break;
                case string text when double.TryParse(text.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed): number = parsed; break;
                default: return DefaultMaxCommits;
            }

            if (!double.IsFinite(number)) return DefaultMaxCommits;
            return (int)System.Math.Clamp(System.Math.Round(number), MinMaxCommits, MaxMaxCommits);
        }

        private void Save(string key, object value)
        {
            if (_store == null) return;
            try
            {
                _store.Set(key, value);
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"Failed to save {key}: {ex.Message}");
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
                System.Diagnostics.Debug.WriteLine($"Git history settings unavailable: {ex.Message}");
                return null;
            }
        }
    }
}
