using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using MermaidDiagramApp.Models;

namespace MermaidDiagramApp.Services
{
    /// <summary>
    /// Saves and restores the open file tabs (<c>Data\session.json</c>). Capture, planning and
    /// merging with command-line files are pure static helpers; only <see cref="Load"/> and
    /// <see cref="Save"/> touch the disk. Never throws from Load: a missing file is an empty
    /// session, an unreadable one is moved aside to <c>session.json.corrupt</c>.
    /// </summary>
    public sealed class SessionService
    {
        public const string FileName = "session.json";

        /// <summary>Upper bound on restored tabs, so a damaged file can't open thousands of tabs.</summary>
        public const int MaxTabs = 100;

        private static readonly StringComparer PathComparer = StringComparer.OrdinalIgnoreCase;
        private readonly object _gate = new();

        /// <summary>Uses <c>session.json</c> in the app's local data folder.</summary>
        public SessionService()
            : this(Path.Combine(AppEnvironment.LocalDataPath, FileName))
        {
        }

        /// <summary>Uses an explicit file (tests point this at a temp folder).</summary>
        public SessionService(string filePath)
        {
            if (string.IsNullOrWhiteSpace(filePath)) throw new ArgumentException("A session file path is required.", nameof(filePath));
            FilePath = filePath;
        }

        public string FilePath { get; }

        #region Disk

        /// <summary>
        /// Reads the saved session. Missing file → empty. Invalid JSON → the file is renamed to
        /// <c>.corrupt</c> (replacing an older backup) and an empty session is returned.
        /// </summary>
        public SessionState Load()
        {
            lock (_gate)
            {
                string json;
                try
                {
                    if (!File.Exists(FilePath)) return SessionState.Empty;
                    json = File.ReadAllText(FilePath, Encoding.UTF8);
                }
                catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
                {
                    System.Diagnostics.Debug.WriteLine($"Session file unreadable: {ex.Message}");
                    return SessionState.Empty;
                }

                if (TryParse(json, out var state))
                {
                    return state;
                }

                BackUpCorruptFile();
                return SessionState.Empty;
            }
        }

        /// <summary>
        /// Writes the session atomically (temp file + move). Returns false if the write failed;
        /// the previous session file is left untouched in that case.
        /// </summary>
        public bool Save(SessionState state)
        {
            if (state == null) throw new ArgumentNullException(nameof(state));

            lock (_gate)
            {
                var tempPath = FilePath + ".tmp";
                try
                {
                    var directory = Path.GetDirectoryName(FilePath);
                    if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);

                    File.WriteAllText(tempPath, Serialize(state), new UTF8Encoding(false));
                    File.Move(tempPath, FilePath, overwrite: true);
                    return true;
                }
                catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
                {
                    System.Diagnostics.Debug.WriteLine($"Failed to save session: {ex.Message}");
                    try { if (File.Exists(tempPath)) File.Delete(tempPath); } catch { /* best effort */ }
                    return false;
                }
            }
        }

        private void BackUpCorruptFile()
        {
            try
            {
                File.Move(FilePath, FilePath + ".corrupt", overwrite: true);
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
            {
                System.Diagnostics.Debug.WriteLine($"Could not back up corrupt session file: {ex.Message}");
            }
        }

        #endregion

        #region JSON

        /// <summary>Serializes a session (indented, invariant numbers).</summary>
        public static string Serialize(SessionState state)
        {
            if (state == null) throw new ArgumentNullException(nameof(state));

            using var stream = new MemoryStream();
            using (var writer = new Utf8JsonWriter(stream, new JsonWriterOptions
            {
                Indented = true,
                // Paths stay readable (é, CJK, ...) instead of \uXXXX escapes; this is a data file, not HTML
                Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping
            }))
            {
                writer.WriteStartObject();
                writer.WriteNumber("version", SessionState.CurrentVersion);
                writer.WriteNumber("activeIndex", state.ActiveIndex);
                writer.WriteStartArray("tabs");
                foreach (var tab in state.Tabs)
                {
                    writer.WriteStartObject();
                    writer.WriteString("filePath", tab.FilePath);
                    writer.WriteNumber("previewScrollX", Finite(tab.PreviewScrollX));
                    writer.WriteNumber("previewScrollY", Finite(tab.PreviewScrollY));
                    writer.WriteNumber("editorFirstLine", System.Math.Max(0, tab.EditorFirstLine));
                    writer.WriteNumber("editorVerticalScroll", Finite(tab.EditorVerticalScroll));
                    writer.WriteEndObject();
                }
                writer.WriteEndArray();
                writer.WriteEndObject();
            }
            return Encoding.UTF8.GetString(stream.ToArray());
        }

        /// <summary>
        /// Parses session JSON. Unknown properties and newer versions are tolerated; tabs without
        /// a usable path are dropped; bad numbers become 0. Returns false only for text that isn't
        /// a JSON object with a tabs array.
        /// </summary>
        public static bool TryParse(string? json, out SessionState state)
        {
            state = SessionState.Empty;
            if (string.IsNullOrWhiteSpace(json)) return false;

            try
            {
                using var document = JsonDocument.Parse(json, new JsonDocumentOptions
                {
                    AllowTrailingCommas = true,
                    CommentHandling = JsonCommentHandling.Skip
                });
                var root = document.RootElement;
                if (root.ValueKind != JsonValueKind.Object) return false;
                if (!TryGetProperty(root, "tabs", out var tabsElement) || tabsElement.ValueKind != JsonValueKind.Array) return false;

                var version = TryGetProperty(root, "version", out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out var parsedVersion)
                    ? parsedVersion
                    : SessionState.CurrentVersion;
                var activeIndex = TryGetProperty(root, "activeIndex", out var a) && a.ValueKind == JsonValueKind.Number && a.TryGetInt32(out var parsedActive)
                    ? parsedActive
                    : 0;

                var tabs = new List<SessionTab>();
                foreach (var item in tabsElement.EnumerateArray())
                {
                    if (item.ValueKind != JsonValueKind.Object) continue;
                    if (!TryGetProperty(item, "filePath", out var pathElement) || pathElement.ValueKind != JsonValueKind.String) continue;

                    var path = pathElement.GetString();
                    if (string.IsNullOrWhiteSpace(path)) continue;

                    tabs.Add(new SessionTab(
                        path,
                        ReadDouble(item, "previewScrollX"),
                        ReadDouble(item, "previewScrollY"),
                        (int)System.Math.Clamp(ReadDouble(item, "editorFirstLine"), 0, int.MaxValue),
                        ReadDouble(item, "editorVerticalScroll")));
                }

                state = new SessionState(version, tabs, activeIndex);
                return true;
            }
            catch (JsonException)
            {
                return false;
            }
        }

        private static bool TryGetProperty(JsonElement element, string name, out JsonElement value)
        {
            foreach (var property in element.EnumerateObject())
            {
                if (string.Equals(property.Name, name, StringComparison.OrdinalIgnoreCase))
                {
                    value = property.Value;
                    return true;
                }
            }
            value = default;
            return false;
        }

        private static double ReadDouble(JsonElement element, string name)
        {
            if (!TryGetProperty(element, name, out var value)) return 0;
            double result = 0;
            if (value.ValueKind == JsonValueKind.Number)
            {
                value.TryGetDouble(out result);
            }
            else if (value.ValueKind == JsonValueKind.String)
            {
                double.TryParse(value.GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out result);
            }
            return System.Math.Max(0, Finite(result));
        }

        private static double Finite(double value) => double.IsFinite(value) ? value : 0;

        #endregion

        #region Pure helpers

        /// <summary>
        /// Snapshot of the open tabs for saving. Untitled tabs (no file path) are skipped and the
        /// active index is mapped into the filtered list; if the active tab is Untitled, the nearest
        /// file tab before it (else after it) becomes active.
        /// </summary>
        public static SessionState Capture(IReadOnlyList<TabState> tabs, Guid? activeTabId)
        {
            if (tabs == null) throw new ArgumentNullException(nameof(tabs));

            var result = new List<SessionTab>();
            var originalIndex = new List<int>();
            var seen = new HashSet<string>(PathComparer);
            var activeOriginal = -1;

            for (var i = 0; i < tabs.Count; i++)
            {
                var tab = tabs[i];
                if (activeTabId.HasValue && tab.Id == activeTabId.Value) activeOriginal = i;
                if (string.IsNullOrWhiteSpace(tab.FilePath) || !seen.Add(tab.FilePath)) continue;

                result.Add(new SessionTab(
                    tab.FilePath,
                    Finite(tab.ScrollLeft),
                    Finite(tab.ScrollTop),
                    System.Math.Max(0, tab.EditorFirstLine),
                    Finite(tab.EditorVerticalScroll)));
                originalIndex.Add(i);
            }

            var activeIndex = originalIndex.IndexOf(activeOriginal);
            if (activeIndex < 0 && result.Count > 0)
            {
                // Active tab is Untitled (or a duplicate): nearest file tab before it, else after it
                activeIndex = originalIndex.FindLastIndex(original => original < activeOriginal);
                if (activeIndex < 0) activeIndex = 0;
            }

            return new SessionState(SessionState.CurrentVersion, result, result.Count == 0 ? -1 : activeIndex);
        }

        /// <summary>
        /// Decides what to reopen: drops duplicate paths (case-insensitive, first wins) and files
        /// for which <paramref name="isFileUsable"/> returns false (deleted, moved, unreadable),
        /// and moves the active index to the nearest surviving tab (the next one, else the previous).
        /// </summary>
        public static SessionRestorePlan Plan(SessionState? state, Func<string, bool> isFileUsable)
        {
            if (isFileUsable == null) throw new ArgumentNullException(nameof(isFileUsable));
            if (state == null || state.Tabs.Count == 0) return SessionRestorePlan.Empty;

            var savedActive = state.ActiveIndex;
            var kept = new List<SessionTab>();
            var keptOriginalIndex = new List<int>();
            var missing = new List<string>();
            var seen = new HashSet<string>(PathComparer);

            for (var i = 0; i < state.Tabs.Count; i++)
            {
                var tab = state.Tabs[i];
                if (tab == null || string.IsNullOrWhiteSpace(tab.FilePath)) continue;
                if (!seen.Add(tab.FilePath)) continue; // duplicate

                bool usable;
                try { usable = isFileUsable(tab.FilePath); }
                catch { usable = false; }

                if (!usable)
                {
                    missing.Add(tab.FilePath);
                    continue;
                }

                if (kept.Count >= MaxTabs) continue;
                kept.Add(tab);
                keptOriginalIndex.Add(i);
            }

            if (kept.Count == 0) return new SessionRestorePlan(Array.Empty<SessionTab>(), -1, missing);

            // The saved active tab, else the first survivor after it, else the last survivor before it
            var active = keptOriginalIndex.FindIndex(original => original >= savedActive);
            if (active < 0) active = kept.Count - 1;
            if (savedActive < 0) active = 0;

            return new SessionRestorePlan(kept, active, missing);
        }

        /// <summary>
        /// Combines the restored session with files requested at launch (or forwarded from another
        /// instance): session tabs keep their order, requested files that are not open yet are
        /// appended, and the last requested file becomes active (already-open ones are just
        /// activated, never duplicated). Without requested files the session's active tab wins.
        /// </summary>
        public static StartupOpenPlan MergeWithRequestedFiles(SessionRestorePlan? session, IReadOnlyList<string>? requestedPaths)
        {
            var open = new List<string>();
            var seen = new HashSet<string>(PathComparer);

            if (session != null)
            {
                foreach (var tab in session.Tabs)
                {
                    if (seen.Add(tab.FilePath)) open.Add(tab.FilePath);
                }
            }

            string? active = session != null && session.ActiveIndex >= 0 && session.ActiveIndex < session.Tabs.Count
                ? session.Tabs[session.ActiveIndex].FilePath
                : null;

            if (requestedPaths != null)
            {
                foreach (var path in requestedPaths)
                {
                    if (string.IsNullOrWhiteSpace(path)) continue;
                    var existing = open.FirstOrDefault(p => PathComparer.Equals(p, path));
                    if (existing == null)
                    {
                        open.Add(path);
                        seen.Add(path);
                        existing = path;
                    }
                    active = existing;
                }
            }

            return new StartupOpenPlan(open, active);
        }

        /// <summary>Session-safe file check: exists and can be opened for reading.</summary>
        public static bool IsReadableFile(string path)
        {
            try
            {
                if (!File.Exists(path)) return false;
                using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                return true;
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is ArgumentException || ex is NotSupportedException)
            {
                return false;
            }
        }

        /// <summary>Status-bar note for skipped files, or null when nothing was skipped.</summary>
        public static string? DescribeMissing(IReadOnlyList<string> missingPaths)
        {
            if (missingPaths == null || missingPaths.Count == 0) return null;
            return missingPaths.Count == 1
                ? $"“{Path.GetFileName(missingPaths[0])}” from your last session was not found and was skipped"
                : $"{missingPaths.Count} files from your last session were not found and were skipped";
        }

        #endregion
    }
}
