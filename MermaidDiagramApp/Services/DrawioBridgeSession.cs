using System;
using System.IO;
using System.Text;

namespace MermaidDiagramApp.Services
{
    /// <summary>State of the "Open in draw.io" bridge (spec §5.2).</summary>
    internal enum DrawioBridgeState
    {
        /// <summary>No bridge (never started, stopped or ended by closing the tab).</summary>
        Inactive,
        /// <summary>The temp file is open in draw.io; no save seen yet.</summary>
        Active,
        /// <summary>draw.io saved the file (debounced); the user may re-import.</summary>
        Changed
    }

    /// <summary>What re-import should do (see <see cref="DrawioBridgeSession.DecideReimport"/>).</summary>
    internal enum DrawioReimportDecision
    {
        /// <summary>No bridge is active.</summary>
        NotActive,
        /// <summary>Replace the captured block in the original tab (one undoable edit).</summary>
        ReplaceBlock,
        /// <summary>The block changed in the editor since the bridge started: offer "Import as new tab".</summary>
        BlockChangedOfferNewTab,
        /// <summary>The original tab is gone: import into a new tab.</summary>
        TabClosedImportAsNewTab
    }

    /// <summary>
    /// Pure state of one draw.io Desktop bridge: the tab and diagram it came from, the diagram block
    /// text captured at start (what <c>MatchesExpected</c> compares against), the temp file path, and
    /// the "draw.io saved" flag with an 800 ms debounce. It never touches the file system or the
    /// editor; <c>MainWindow.Drawio.cs</c> (Pass 2) drives it from the file watcher and the InfoBar.
    /// Re-import never auto-applies: <see cref="State"/> only moves to <see cref="DrawioBridgeState.Changed"/>.
    /// </summary>
    internal sealed class DrawioBridgeSession
    {
        public const string BridgeFolderName = "drawio-bridge";

        public static readonly TimeSpan Debounce = TimeSpan.FromMilliseconds(800);

        public const string BlockChangedMessage = "The diagram changed in the editor since you opened it in draw.io. Import as a new tab instead?";

        public const string SavedMessage = "draw.io saved changes. Re-import?";

        private DateTime? _pendingChangeUtc;

        public DrawioBridgeState State { get; private set; } = DrawioBridgeState.Inactive;

        public bool IsActive => State != DrawioBridgeState.Inactive;

        public bool HasChanges => State == DrawioBridgeState.Changed;

        public string? TabId { get; private set; }

        public int DiagramIndex { get; private set; }

        /// <summary>The diagram block text (content lines) at bridge start.</summary>
        public string? CapturedBlockText { get; private set; }

        public string? TempFilePath { get; private set; }

        /// <summary>The display stem (<c>architecture</c>), used in the InfoBar text.</summary>
        public string? Stem { get; private set; }

        /// <summary>Number of re-imports applied in this session.</summary>
        public int ReimportCount { get; private set; }

        /// <summary>Starts (or restarts) the bridge. Throws on missing arguments.</summary>
        public void Start(string tabId, int diagramIndex, string capturedBlockText, string tempFilePath, string? stem)
        {
            if (string.IsNullOrWhiteSpace(tabId)) throw new ArgumentException("A tab id is required.", nameof(tabId));
            if (diagramIndex < 0) throw new ArgumentOutOfRangeException(nameof(diagramIndex));
            if (capturedBlockText == null) throw new ArgumentNullException(nameof(capturedBlockText));
            if (string.IsNullOrWhiteSpace(tempFilePath)) throw new ArgumentException("A temp file path is required.", nameof(tempFilePath));

            TabId = tabId;
            DiagramIndex = diagramIndex;
            CapturedBlockText = capturedBlockText;
            TempFilePath = tempFilePath;
            Stem = string.IsNullOrWhiteSpace(stem) ? "diagram" : stem.Trim();
            ReimportCount = 0;
            _pendingChangeUtc = null;
            State = DrawioBridgeState.Active;
        }

        /// <summary>Records a file-change event from the watcher (debounced; see <see cref="ShouldNotify"/>).</summary>
        public void OnFileChanged(DateTime utcNow)
        {
            if (!IsActive) return;
            _pendingChangeUtc = utcNow;
        }

        /// <summary>
        /// True once, when a change is pending and <see cref="Debounce"/> passed since the last event;
        /// the state then becomes <see cref="DrawioBridgeState.Changed"/>.
        /// </summary>
        public bool ShouldNotify(DateTime utcNow)
        {
            if (!IsActive || _pendingChangeUtc == null) return false;
            if (utcNow - _pendingChangeUtc.Value < Debounce) return false;
            _pendingChangeUtc = null;
            State = DrawioBridgeState.Changed;
            return true;
        }

        /// <summary>The bridge InfoBar message for the current state (null when inactive).</summary>
        public string? StatusMessage => State switch
        {
            DrawioBridgeState.Active => $"Editing '{Stem}' in draw.io. Save in draw.io, then Re-import.",
            DrawioBridgeState.Changed => SavedMessage,
            _ => null
        };

        /// <summary>
        /// Decides how a re-import is applied. <paramref name="tabStillOpen"/> is whether the original tab exists;
        /// <paramref name="currentBlockText"/> is its current block text (null when the block can't be found).
        /// Comparison ignores line-ending differences only.
        /// </summary>
        public DrawioReimportDecision DecideReimport(bool tabStillOpen, string? currentBlockText)
        {
            if (!IsActive) return DrawioReimportDecision.NotActive;
            if (!tabStillOpen) return DrawioReimportDecision.TabClosedImportAsNewTab;
            if (currentBlockText == null) return DrawioReimportDecision.BlockChangedOfferNewTab;
            return NormalizeNewlines(currentBlockText) == NormalizeNewlines(CapturedBlockText ?? string.Empty)
                ? DrawioReimportDecision.ReplaceBlock
                : DrawioReimportDecision.BlockChangedOfferNewTab;
        }

        /// <summary>
        /// After a successful in-place re-import: the block text now is <paramref name="newBlockText"/>
        /// (so a second save + re-import matches again) and the changed flag clears.
        /// </summary>
        public void OnReimported(string newBlockText)
        {
            if (!IsActive) return;
            CapturedBlockText = newBlockText ?? string.Empty;
            ReimportCount++;
            _pendingChangeUtc = null;
            State = DrawioBridgeState.Active;
        }

        /// <summary>True when the bridge belongs to <paramref name="tabId"/> (closing that tab ends it).</summary>
        public bool BelongsTo(string? tabId) => IsActive && tabId != null && string.Equals(TabId, tabId, StringComparison.Ordinal);

        /// <summary>Ends the bridge; returns the temp file path the caller must delete (null when inactive).</summary>
        public string? Stop()
        {
            if (!IsActive) return null;
            var path = TempFilePath;
            State = DrawioBridgeState.Inactive;
            TabId = null;
            CapturedBlockText = null;
            TempFilePath = null;
            Stem = null;
            _pendingChangeUtc = null;
            return path;
        }

        /// <summary>
        /// <c>&lt;tempFolder&gt;/drawio-bridge/&lt;tabId&gt;-&lt;stem&gt;.drawio</c>, with the tab id and the stem
        /// reduced to <c>[A-Za-z0-9._-]</c> (≤ 64 chars each) so nothing can escape the bridge folder.
        /// Throws when <paramref name="tempFolder"/> is not absolute.
        /// </summary>
        public static string BuildTempPath(string tempFolder, string tabId, string? stem)
        {
            if (string.IsNullOrWhiteSpace(tempFolder)) throw new ArgumentException("A temp folder is required.", nameof(tempFolder));
            if (!Path.IsPathFullyQualified(tempFolder)) throw new ArgumentException("The temp folder must be an absolute path.", nameof(tempFolder));

            var folder = Path.Combine(Path.GetFullPath(tempFolder), BridgeFolderName);
            var name = SafeSegment(tabId, "tab") + "-" + SafeSegment(StripDrawioExtension(stem), "diagram") + ".drawio";
            var full = Path.GetFullPath(Path.Combine(folder, name));
            var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
            if (!CrossFileLinkResolverService.IsInsideRoot(full, folder, comparison) || string.Equals(full, folder, comparison))
            {
                throw new InvalidOperationException("The bridge file would leave the bridge folder.");
            }
            return full;
        }

        /// <summary>Default file stem for exports: the document's file stem, else <c>diagram</c>, plus <c>-n</c> for diagram index n &gt; 0.</summary>
        public static string DefaultExportStem(string? documentFileName, int diagramIndex)
        {
            var stem = string.IsNullOrWhiteSpace(documentFileName) ? "diagram" : Path.GetFileNameWithoutExtension(documentFileName.Replace('\\', '/').Split('/')[^1]);
            stem = SafeSegment(stem, "diagram");
            return diagramIndex > 0 ? stem + "-" + (diagramIndex + 1) : stem;
        }

        private static string StripDrawioExtension(string? stem)
        {
            if (string.IsNullOrWhiteSpace(stem)) return string.Empty;
            var value = stem.Trim();
            foreach (var extension in new[] { ".drawio.svg", ".drawio.xml", ".drawio" })
            {
                if (value.EndsWith(extension, StringComparison.OrdinalIgnoreCase)) return value.Substring(0, value.Length - extension.Length);
            }
            return value;
        }

        private static string SafeSegment(string? value, string fallback)
        {
            var builder = new StringBuilder();
            foreach (var c in value ?? string.Empty)
            {
                if (builder.Length >= 64) break;
                builder.Append(char.IsAsciiLetterOrDigit(c) || c == '-' || c == '_' ? c : c == '.' ? '.' : '_');
            }
            var result = builder.ToString().Trim('.', '_');
            while (result.Contains("..", StringComparison.Ordinal)) result = result.Replace("..", ".", StringComparison.Ordinal);
            return result.Length == 0 ? fallback : result;
        }

        private static string NormalizeNewlines(string text) => text.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n');
    }
}
