using System;
using System.IO;

namespace MermaidDiagramApp.Services
{
    /// <summary>
    /// Remembers the workspace folder (File > Open Folder…) in the app's key/value settings
    /// store (<c>settings.json</c> in the Data folder) so it is reopened on the next launch.
    /// Never throws: a missing store, an unreadable value or a folder that no longer exists all
    /// mean "no workspace".
    /// </summary>
    public sealed class WorkspaceSettingsService
    {
        public const string LastFolderKey = "Workspace.LastFolder";
        public const string SidebarViewKey = "Workspace.SidebarView";

        public const string FilesView = "Files";
        public const string OutlineView = "Outline";

        private readonly IKeyValueStore? _store;
        private readonly Func<string, bool> _directoryExists;

        /// <summary>Uses the shared settings file in the local data folder.</summary>
        public WorkspaceSettingsService()
            : this(TryGetDefaultStore(), Directory.Exists)
        {
        }

        /// <summary>
        /// Uses an explicit store and directory check (tests pass isolated ones). A null store keeps
        /// nothing between launches.
        /// </summary>
        internal WorkspaceSettingsService(IKeyValueStore? store, Func<string, bool>? directoryExists = null)
        {
            _store = store;
            _directoryExists = directoryExists ?? Directory.Exists;
        }

        /// <summary>
        /// The saved workspace folder, or null when none was saved or it no longer exists.
        /// </summary>
        public string? LoadLastFolder()
        {
            var value = Read(LastFolderKey);
            if (string.IsNullOrWhiteSpace(value)) return null;

            try
            {
                return _directoryExists(value) ? value : null;
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"Workspace folder check failed: {ex.Message}");
                return null;
            }
        }

        /// <summary>Saves the open workspace folder; null or empty clears it (File > Close Folder).</summary>
        public void SaveLastFolder(string? folderPath) => Write(LastFolderKey, folderPath?.Trim() ?? string.Empty);

        /// <summary>Which sidebar view (Files or Outline) was shown last; Outline by default.</summary>
        public string LoadSidebarView()
        {
            var value = Read(SidebarViewKey);
            return string.Equals(value, FilesView, StringComparison.OrdinalIgnoreCase) ? FilesView : OutlineView;
        }

        public void SaveSidebarView(string view) =>
            Write(SidebarViewKey, string.Equals(view, FilesView, StringComparison.OrdinalIgnoreCase) ? FilesView : OutlineView);

        private string? Read(string key)
        {
            if (_store == null) return null;
            try
            {
                return _store.TryGetValue(key, out var value) ? value as string : null;
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"Failed to read workspace setting {key}: {ex.Message}");
                return null;
            }
        }

        private void Write(string key, string value)
        {
            if (_store == null) return;
            try
            {
                _store.Set(key, value);
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"Failed to save workspace setting {key}: {ex.Message}");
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
                System.Diagnostics.Debug.WriteLine($"Workspace settings unavailable: {ex.Message}");
                return null;
            }
        }
    }
}
