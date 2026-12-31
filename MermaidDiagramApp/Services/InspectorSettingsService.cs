using System;
using System.Globalization;

namespace MermaidDiagramApp.Services
{
    /// <summary>
    /// Remembers View &gt; Click to Inspect Diagram Elements (<c>Preview.ClickToInspect</c>, on by
    /// default) in the key/value settings store. Off restores the v1.4 click behaviour (jump +
    /// lightbox). Values are read leniently (bool, "true"/"false" text, numbers); never throws.
    /// </summary>
    public sealed class InspectorSettingsService
    {
        public const string ClickToInspectKey = "Preview.ClickToInspect";
        public const bool DefaultClickToInspect = true;

        private readonly IKeyValueStore? _store;

        /// <summary>Uses the shared settings file in the local data folder.</summary>
        public InspectorSettingsService()
            : this(TryGetDefaultStore())
        {
        }

        /// <summary>Uses an explicit store (tests pass an in-memory one); null keeps nothing between launches.</summary>
        internal InspectorSettingsService(IKeyValueStore? store)
        {
            _store = store;
        }

        public bool LoadClickToInspect()
        {
            if (_store == null) return DefaultClickToInspect;
            try
            {
                return _store.TryGetValue(ClickToInspectKey, out var value) ? ReadBool(value, DefaultClickToInspect) : DefaultClickToInspect;
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"Failed to read {ClickToInspectKey}: {ex.Message}");
                return DefaultClickToInspect;
            }
        }

        public void SaveClickToInspect(bool enabled)
        {
            if (_store == null) return;
            try
            {
                _store.Set(ClickToInspectKey, enabled);
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"Failed to save {ClickToInspectKey}: {ex.Message}");
            }
        }

        /// <summary>bool, "true"/"false" (any case), or a number (non-zero = true); anything else gives <paramref name="fallback"/>.</summary>
        internal static bool ReadBool(object? value, bool fallback) => value switch
        {
            bool b => b,
            string s when bool.TryParse(s.Trim(), out var parsed) => parsed,
            string s when double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out var number) && double.IsFinite(number) => number != 0,
            double d when double.IsFinite(d) => d != 0,
            float f when float.IsFinite(f) => f != 0,
            int i => i != 0,
            long l => l != 0,
            _ => fallback
        };

        private static IKeyValueStore? TryGetDefaultStore()
        {
            try
            {
                return PortableKeyValueStore.Instance;
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"Inspector settings unavailable: {ex.Message}");
                return null;
            }
        }
    }
}
