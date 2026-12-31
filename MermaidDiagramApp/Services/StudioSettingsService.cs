using System;
using MermaidDiagramApp.Models;

namespace MermaidDiagramApp.Services
{
    /// <summary>
    /// Remembers the Modern Diagram Studio state in the key/value settings store: the last tab
    /// (<c>Studio.LastTab</c>: <c>Templates</c>, <c>Icons</c> or <c>Snippets</c>; default
    /// <c>Templates</c>) and the last kind filter (<c>Studio.LastKind</c>: a
    /// <see cref="StudioDiagramKind"/> name, or <c>All</c> stored for null). Unknown values or
    /// wrong types read as the default. Never throws.
    /// </summary>
    public sealed class StudioSettingsService
    {
        public const string LastTabKey = "Studio.LastTab";
        public const string LastKindKey = "Studio.LastKind";

        public const string TemplatesTab = "Templates";
        public const string IconsTab = "Icons";
        public const string SnippetsTab = "Snippets";
        public const string DefaultTab = TemplatesTab;

        /// <summary>The stored value for "no kind filter".</summary>
        public const string AllKinds = "All";

        private static readonly string[] Tabs = { TemplatesTab, IconsTab, SnippetsTab };

        private readonly IKeyValueStore? _store;

        /// <summary>Uses the shared settings file in the local data folder.</summary>
        public StudioSettingsService()
            : this(TryGetDefaultStore())
        {
        }

        /// <summary>Uses an explicit store (tests pass an in-memory one); null keeps nothing between launches.</summary>
        internal StudioSettingsService(IKeyValueStore? store)
        {
            _store = store;
        }

        /// <summary>The last Studio tab (<c>Templates</c>, <c>Icons</c> or <c>Snippets</c>), case-insensitive on read.</summary>
        public string LoadLastTab()
        {
            if (Read(LastTabKey) is not string text) return DefaultTab;
            foreach (var tab in Tabs)
            {
                if (string.Equals(tab, text.Trim(), StringComparison.OrdinalIgnoreCase)) return tab;
            }
            return DefaultTab;
        }

        /// <summary>Saves the last tab; unknown names are ignored.</summary>
        public void SaveLastTab(string? tab)
        {
            if (tab == null) return;
            foreach (var known in Tabs)
            {
                if (string.Equals(known, tab.Trim(), StringComparison.OrdinalIgnoreCase))
                {
                    Write(LastTabKey, known);
                    return;
                }
            }
        }

        /// <summary>The last kind filter; null for <c>All</c>, a missing value or an unknown name.</summary>
        public StudioDiagramKind? LoadLastKind()
        {
            if (Read(LastKindKey) is not string text) return null;
            var name = text.Trim();
            if (name.Length == 0 || name.Equals(AllKinds, StringComparison.OrdinalIgnoreCase)) return null;
            foreach (var kind in ModernDiagramStudioService.Kinds)
            {
                if (string.Equals(kind.ToString(), name, StringComparison.OrdinalIgnoreCase)) return kind;
            }
            return null;
        }

        /// <summary>Saves the kind filter (null = <c>All</c>).</summary>
        public void SaveLastKind(StudioDiagramKind? kind)
        {
            if (kind.HasValue && !Enum.IsDefined(kind.Value)) return;
            Write(LastKindKey, kind?.ToString() ?? AllKinds);
        }

        private object? Read(string key)
        {
            if (_store == null) return null;
            try
            {
                return _store.TryGetValue(key, out var value) ? value : null;
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"Failed to read {key}: {ex.Message}");
                return null;
            }
        }

        private void Write(string key, object value)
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
                System.Diagnostics.Debug.WriteLine($"Studio settings unavailable: {ex.Message}");
                return null;
            }
        }
    }
}
