using System;

namespace MermaidDiagramApp.Services
{
    /// <summary>
    /// Workspace Explorer switches in the key/value settings store: respect <c>.gitignore</c>
    /// (<c>Workspace.ExplorerRespectGitIgnore</c>), show diagram-count badges
    /// (<c>Workspace.ExplorerShowDiagramCounts</c>) and whether the Broken Links strip is expanded
    /// (<c>Workspace.BrokenLinksExpanded</c>). All default to true. Reads are lenient (bool,
    /// "true"/"false" text or a number, non-zero = true); never throws.
    /// </summary>
    public sealed class WorkspaceExplorerSettingsService
    {
        public const string RespectGitIgnoreKey = "Workspace.ExplorerRespectGitIgnore";
        public const string ShowDiagramCountsKey = "Workspace.ExplorerShowDiagramCounts";
        public const string BrokenLinksExpandedKey = "Workspace.BrokenLinksExpanded";

        public const bool DefaultRespectGitIgnore = true;
        public const bool DefaultShowDiagramCounts = true;
        public const bool DefaultBrokenLinksExpanded = true;

        private readonly IKeyValueStore? _store;

        /// <summary>Uses the shared settings file in the local data folder.</summary>
        public WorkspaceExplorerSettingsService()
            : this(TryGetDefaultStore())
        {
        }

        /// <summary>Uses an explicit store (tests pass an in-memory one); null keeps nothing between launches.</summary>
        internal WorkspaceExplorerSettingsService(IKeyValueStore? store)
        {
            _store = store;
        }

        public bool LoadRespectGitIgnore() => InspectorSettingsService.ReadBool(Read(RespectGitIgnoreKey), DefaultRespectGitIgnore);

        public void SaveRespectGitIgnore(bool value) => Write(RespectGitIgnoreKey, value);

        public bool LoadShowDiagramCounts() => InspectorSettingsService.ReadBool(Read(ShowDiagramCountsKey), DefaultShowDiagramCounts);

        public void SaveShowDiagramCounts(bool value) => Write(ShowDiagramCountsKey, value);

        public bool LoadBrokenLinksExpanded() => InspectorSettingsService.ReadBool(Read(BrokenLinksExpandedKey), DefaultBrokenLinksExpanded);

        public void SaveBrokenLinksExpanded(bool value) => Write(BrokenLinksExpandedKey, value);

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
                System.Diagnostics.Debug.WriteLine($"Workspace Explorer settings unavailable: {ex.Message}");
                return null;
            }
        }
    }
}
