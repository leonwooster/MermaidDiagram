using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;
using MermaidDiagramApp.Models;

namespace MermaidDiagramApp.Services
{
    /// <summary>
    /// Remembers the Icons tab state (spec §3.3.7): <c>IconPacks.Folders</c> (a JSON array of absolute
    /// folder paths stored as a string; ≤ 20 entries, each ≤ 1024 characters; invalid JSON reads as
    /// empty), <c>IconPacks.LastFilter</c> (<c>all</c>, <c>custom</c> or a pack id) and
    /// <c>IconPacks.LastInsertMode</c> (an <see cref="IconInsertMode"/> name). Lenient reads, never throws.
    /// </summary>
    public sealed class IconPackSettingsService
    {
        public const string FoldersKey = "IconPacks.Folders";
        public const string LastFilterKey = "IconPacks.LastFilter";
        public const string LastInsertModeKey = "IconPacks.LastInsertMode";

        public const int MaxFolders = 20;
        public const int MaxFolderLength = 1024;
        public const string DefaultFilter = IconPackCatalogService.AllFilter;
        public const IconInsertMode DefaultInsertMode = IconInsertMode.NodeWithIcon;

        private static readonly Regex FilterPattern = new(@"^[a-z0-9][a-z0-9-]{0,31}$", RegexOptions.Compiled | RegexOptions.CultureInvariant);

        private readonly IKeyValueStore? _store;
        private readonly StringComparison _pathComparison;

        /// <summary>Uses the shared settings file in the local data folder.</summary>
        public IconPackSettingsService()
            : this(TryGetDefaultStore())
        {
        }

        /// <summary>Uses an explicit store (tests pass an in-memory one); null keeps nothing between launches.</summary>
        internal IconPackSettingsService(IKeyValueStore? store, StringComparison? pathComparison = null)
        {
            _store = store;
            _pathComparison = pathComparison ?? (OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);
        }

        /// <summary>The remembered pack folders (valid, de-duplicated, at most <see cref="MaxFolders"/>).</summary>
        public IReadOnlyList<string> LoadFolders()
        {
            if (Read(FoldersKey) is not string json || json.Trim().Length == 0) return Array.Empty<string>();
            try
            {
                using var document = JsonDocument.Parse(json, new JsonDocumentOptions { MaxDepth = 4 });
                if (document.RootElement.ValueKind != JsonValueKind.Array) return Array.Empty<string>();
                return Clean(document.RootElement.EnumerateArray()
                    .Where(e => e.ValueKind == JsonValueKind.String)
                    .Select(e => e.GetString()));
            }
            catch (JsonException)
            {
                return Array.Empty<string>();
            }
        }

        /// <summary>Saves the folder list (invalid entries dropped, duplicates removed, first <see cref="MaxFolders"/> kept).</summary>
        public void SaveFolders(IEnumerable<string?>? folders)
        {
            var cleaned = Clean(folders ?? Array.Empty<string?>());
            Write(FoldersKey, JsonSerializer.Serialize(cleaned));
        }

        /// <summary>Adds a folder; false when it is invalid, already present or the list is full.</summary>
        public bool AddFolder(string? folder)
        {
            if (!IsValidFolder(folder)) return false;
            var current = LoadFolders().ToList();
            var trimmed = folder!.Trim();
            if (current.Count >= MaxFolders || current.Any(f => string.Equals(f, trimmed, _pathComparison))) return false;
            current.Add(trimmed);
            SaveFolders(current);
            return true;
        }

        /// <summary>Removes a folder; false when it was not in the list.</summary>
        public bool RemoveFolder(string? folder)
        {
            if (string.IsNullOrWhiteSpace(folder)) return false;
            var current = LoadFolders().ToList();
            var removed = current.RemoveAll(f => string.Equals(f, folder.Trim(), _pathComparison));
            if (removed == 0) return false;
            SaveFolders(current);
            return true;
        }

        /// <summary>The last pack filter (<c>all</c> by default).</summary>
        public string LoadLastFilter()
        {
            if (Read(LastFilterKey) is not string text) return DefaultFilter;
            var value = text.Trim().ToLowerInvariant();
            return FilterPattern.IsMatch(value) ? value : DefaultFilter;
        }

        /// <summary>Saves the pack filter; invalid values are ignored (null saves <c>all</c>).</summary>
        public void SaveLastFilter(string? filter)
        {
            var value = string.IsNullOrWhiteSpace(filter) ? DefaultFilter : filter.Trim().ToLowerInvariant();
            if (!FilterPattern.IsMatch(value)) return;
            Write(LastFilterKey, value);
        }

        /// <summary>The last insert mode (<see cref="IconInsertMode.NodeWithIcon"/> by default).</summary>
        public IconInsertMode LoadLastInsertMode()
        {
            if (Read(LastInsertModeKey) is not string text) return DefaultInsertMode;
            foreach (var mode in Enum.GetValues<IconInsertMode>())
            {
                if (string.Equals(mode.ToString(), text.Trim(), StringComparison.OrdinalIgnoreCase)) return mode;
            }
            return DefaultInsertMode;
        }

        /// <summary>Saves the insert mode; undefined values are ignored.</summary>
        public void SaveLastInsertMode(IconInsertMode mode)
        {
            if (!Enum.IsDefined(mode)) return;
            Write(LastInsertModeKey, mode.ToString());
        }

        private IReadOnlyList<string> Clean(IEnumerable<string?> folders)
        {
            var result = new List<string>();
            foreach (var folder in folders)
            {
                if (!IsValidFolder(folder)) continue;
                var trimmed = folder!.Trim();
                if (result.Any(f => string.Equals(f, trimmed, _pathComparison))) continue;
                result.Add(trimmed);
                if (result.Count >= MaxFolders) break;
            }
            return result.AsReadOnly();
        }

        /// <summary>Non-empty, ≤ 1024 characters, no control characters, rooted (absolute).</summary>
        private static bool IsValidFolder(string? folder)
        {
            if (string.IsNullOrWhiteSpace(folder)) return false;
            var trimmed = folder.Trim();
            if (trimmed.Length > MaxFolderLength || trimmed.Any(char.IsControl)) return false;
            try
            {
                return System.IO.Path.IsPathRooted(trimmed) || LooksLikeWindowsDrivePath(trimmed);
            }
            catch (ArgumentException)
            {
                return false;
            }
        }

        /// <summary><c>C:\…</c> paths stay valid when a settings file moves between machines (and in Linux tests).</summary>
        private static bool LooksLikeWindowsDrivePath(string path) =>
            path.Length >= 3 && char.IsAsciiLetter(path[0]) && path[1] == ':' && (path[2] == '\\' || path[2] == '/');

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
                System.Diagnostics.Debug.WriteLine($"Settings store unavailable: {ex.Message}");
                return null;
            }
        }
    }
}
