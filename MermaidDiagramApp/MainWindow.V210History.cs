// MainWindow.V210History.cs
// v2.1 Visual Git Diff & Diagram History (spec §2.8): extends the v1.6 History bar (MainWindow.DiagramHistory.cs)
// with Local Versions (LocalVersionStore under IAppStoragePaths data: Data\diagram-versions standalone,
// LocalState\diagram-versions in the Store edition), a branch/tag picker (GitRepositoryService over
// IGitCommandRunner, read-only commands), the Side-by-Side | Overlay switch and filters (window.setDiagramDiffMode /
// setDiagramDiffFilter, payload from VisualDiffPayloadBuilder), the Insights Dock Changes tab (StructuralDiffEngine)
// and Export PR Review (PrReviewExportBuilder Markdown + JSON + one PNG per changed diagram from
// window.getDiagramDiffExportSvg). Nothing is stored in session.json; the mode and the local-versions switch live in
// InsightsSettingsService. This partial never starts processes or launches URIs.

using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using MermaidDiagramApp.Converters;
using MermaidDiagramApp.Services;
using MermaidDiagramApp.Services.Logging;
using MermaidDiagramApp.ViewModels;

namespace MermaidDiagramApp
{
    public sealed partial class MainWindow
    {
        #region v2.1 History: services

        private const int DiagramHistoryMaxRefs = 200;
        private const int LocalVersionPruneEvery = 20;

        private LocalVersionStore? _localVersionStore;
        private GitRepositoryService? _gitRepositoryService;
        private int _localVersionCapturesSincePrune;
        private IReadOnlyList<LocalVersionEntry> _diagramHistoryLocalVersions = Array.Empty<LocalVersionEntry>();
        private readonly List<string> _diagramHistoryRefTags = new();
        private bool _isPopulatingDiagramHistoryRefs;
        private string? _diagramDiffMode;
        private VisualDiffFilter _diagramDiffFilter = VisualDiffFilter.All;
        private StructuralDiagramDiff? _diagramHistoryStructural;
        private readonly ObservableCollection<DiffChangeItem> _diffChangeItems = new();
        private List<DiffChangeItem> _diffChangeAll = new();
        private string? _diffExportFolder;
        private string? _diffExportMarkdown;

        /// <summary>Local versions: <c>paths.EnsureFolder(paths.GetDataFile("diagram-versions"))</c> (MSIX and standalone).</summary>
        private LocalVersionStore LocalVersions
        {
            get
            {
                if (_localVersionStore != null) return _localVersionStore;
                _localVersionStore = ResolveAppService<LocalVersionStore>();
                if (_localVersionStore == null)
                {
                    var paths = ResolveAppService<IAppStoragePaths>() ?? AppStoragePaths.Current;
                    _localVersionStore = new LocalVersionStore(paths.EnsureFolder(paths.GetDataFile(LocalVersionStore.FolderName)));
                }
                return _localVersionStore;
            }
        }

        private GitRepositoryService GitRepository =>
            _gitRepositoryService ??= ResolveAppService<GitRepositoryService>() ?? new GitRepositoryService(new ProcessGitCommandRunner());

        private string DiagramDiffMode => _diagramDiffMode ??= InsightsSettings.LoadDiffMode();

        #endregion

        #region v2.1 History: local versions

        /// <summary>
        /// Captures a local version off the UI thread (deduplicated by the store: the same text as the newest version
        /// is skipped). Honours <c>History.LocalVersionsEnabled</c>. Called after every successful save (Save), before
        /// lint auto-fixes (BeforeAutoFix), History restores (BeforeRestore) and wiki pulls (BeforeWikiPull).
        /// </summary>
        internal void CaptureLocalVersion(string fullPath, string text, LocalVersionReason reason, string? label = null)
        {
            if (string.IsNullOrEmpty(fullPath) || text == null) return;
            try
            {
                if (reason != LocalVersionReason.Manual && !InsightsSettings.LoadLocalVersionsEnabled()) return;
                var store = LocalVersions;
                var prune = ++_localVersionCapturesSincePrune >= LocalVersionPruneEvery;
                if (prune) _localVersionCapturesSincePrune = 0;
                _ = Task.Run(() =>
                {
                    try
                    {
                        store.Capture(fullPath, text, reason, label);
                        if (prune) store.Prune();
                    }
                    catch (Exception ex)
                    {
                        _logger.LogDebug($"Local version not captured: {ex.GetType().Name}");
                    }
                });
            }
            catch (Exception ex)
            {
                _logger.LogDebug($"Local version not captured: {ex.GetType().Name}");
            }
        }

        /// <summary>Tools > Save Local Version (palette <c>Tools.SaveLocalVersion</c>) and the History bar button.</summary>
        internal async Task SaveLocalVersionNowAsync()
        {
            var path = _tabService.ActiveTab?.FilePath;
            if (string.IsNullOrEmpty(path))
            {
                ShowToast("Save the file first to keep local versions of it");
                return;
            }
            try
            {
                var text = CodeEditor.Text ?? string.Empty;
                var store = LocalVersions;
                var entry = await Task.Run(() => store.Capture(path, text, LocalVersionReason.Manual));
                ShowToast(entry == null ? "No changes since the last local version" : "Local version saved");
                if (_isDiagramHistoryOpen && string.Equals(_diagramHistoryFilePath, path, StringComparison.OrdinalIgnoreCase))
                {
                    await ReloadDiagramHistoryLocalVersionsAsync();
                }
            }
            catch (Exception ex)
            {
                _logger.LogWarning($"Local version not saved: {ex.GetType().Name}");
                ShowToast("The local version couldn't be saved");
            }
        }

        private void SaveLocalVersion_Click(object sender, RoutedEventArgs e) => _ = SaveLocalVersionNowAsync();

        private void DiagramHistorySaveVersion_Click(object sender, RoutedEventArgs e) => _ = SaveLocalVersionNowAsync();

        private void DiagramHistoryClearVersions_Click(object sender, RoutedEventArgs e)
        {
            if (string.IsNullOrEmpty(_diagramHistoryFilePath)) return;
            FlyoutBase.ShowAttachedFlyout(DiagramHistorySaveVersionButton);
        }

        private void DiagramHistoryClearVersionsCancel_Click(object sender, RoutedEventArgs e) => DiagramHistoryClearVersionsConfirmFlyout.Hide();

        private async void DiagramHistoryClearVersionsConfirm_Click(object sender, RoutedEventArgs e)
        {
            DiagramHistoryClearVersionsConfirmFlyout.Hide();
            var path = _diagramHistoryFilePath;
            if (string.IsNullOrEmpty(path)) return;
            try
            {
                var store = LocalVersions;
                var removed = await Task.Run(() => store.Clear(path));
                ShowToast(removed == 1 ? "1 local version deleted" : $"{removed} local versions deleted");
                await ReloadDiagramHistoryLocalVersionsAsync();
            }
            catch (Exception ex)
            {
                _logger.LogWarning($"Local versions not cleared: {ex.GetType().Name}");
                ShowToast("The local versions couldn't be deleted");
            }
        }

        private async Task ReloadDiagramHistoryLocalVersionsAsync()
        {
            var path = _diagramHistoryFilePath;
            if (!_isDiagramHistoryOpen || string.IsNullOrEmpty(path)) return;
            var store = LocalVersions;
            _diagramHistoryLocalVersions = await Task.Run(() => store.List(path));
            RefreshDiagramHistoryTimelineExtras(null);
            var before = SelectedComboTag(DiagramHistoryBeforeComboBox);
            var after = SelectedComboTag(DiagramHistoryAfterComboBox) ?? DiagramHistoryWorking;
            PopulateDiagramHistoryCombos(before, after, includeDiskInBefore: _tabService.ActiveTab?.IsDirty == true || _diagramHistoryCommits.Count == 0);
        }

        /// <summary>Timeline: picking a local version makes it the Before side.</summary>
        private void DiagramHistoryLocalVersionsList_ItemClick(object sender, ItemClickEventArgs e)
        {
            if (e.ClickedItem is not LocalVersionItem item || item.Entry == null) return;
            SelectComboTag(DiagramHistoryBeforeComboBox, DiagramVersionSource.LocalPrefix + item.Entry.Id);
            DiagramHistoryTimelineButton.Flyout?.Hide();
        }

        /// <summary>The newest local version whose text differs from the editor; disk when dirty; else null.</summary>
        private string? FindDefaultLocalVersionTag()
        {
            var path = _diagramHistoryFilePath;
            var working = NormalizeNewlines(CodeEditor.Text ?? string.Empty);
            if (!string.IsNullOrEmpty(path))
            {
                foreach (var entry in _diagramHistoryLocalVersions.Take(10))
                {
                    var text = LocalVersions.Read(path, entry.Id);
                    if (text != null && !string.Equals(NormalizeNewlines(text), working, StringComparison.Ordinal))
                    {
                        return DiagramVersionSource.LocalPrefix + entry.Id;
                    }
                }
            }
            if (_tabService.ActiveTab?.IsDirty == true) return DiagramHistoryAfterDisk;
            return _diagramHistoryLocalVersions.Count > 0 ? DiagramVersionSource.LocalPrefix + _diagramHistoryLocalVersions[0].Id : null;
        }

        #endregion

        #region v2.1 History: open state, refs, combos

        /// <summary>
        /// Called by OpenDiagramHistoryAsync after the commits are read: local versions, the branch/tag list (only in
        /// a repository), the empty / non-git explanation and the mode switch state.
        /// </summary>
        private async Task LoadDiagramHistoryV210StateAsync(string filePath, GitFileLocation? location, CancellationToken ct)
        {
            try
            {
                var store = LocalVersions;
                _diagramHistoryLocalVersions = await Task.Run(() => store.List(filePath), ct);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _diagramHistoryLocalVersions = Array.Empty<LocalVersionEntry>();
                _logger.LogDebug($"Local versions not listed: {ex.GetType().Name}");
            }

            string? emptyText = null;
            if (location == null)
            {
                var gitMissing = await IsGitMissingAsync(Path.GetDirectoryName(filePath) ?? filePath, ct);
                emptyText = gitMissing
                    ? "Git wasn't found. Install Git for Windows to compare commits."
                    : "Not in a git repository: showing local versions saved by MermaidDiagram.";
            }
            if (_diagramHistoryCommits.Count == 0 && _diagramHistoryLocalVersions.Count == 0)
            {
                emptyText = (emptyText != null ? emptyText + " " : string.Empty) + "No earlier versions yet. Versions are saved each time you save.";
            }

            _diagramHistoryRefTags.Clear();
            var refItems = new List<ComboBoxItem> { new() { Content = "All history", Tag = string.Empty } };
            if (location is { IsTracked: true })
            {
                try
                {
                    var refs = await GitRepository.ListRefsAsync(location.RepositoryRoot, DiagramHistoryMaxRefs, ct);
                    foreach (var r in refs)
                    {
                        var kind = r.Kind switch { GitRefKind.Tag => "tag", GitRefKind.RemoteBranch => "remote", _ => "branch" };
                        refItems.Add(new ComboBoxItem { Content = $"{r.Name} ({kind})", Tag = DiagramVersionSource.RefPrefix + r.Name });
                    }
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    _logger.LogDebug($"Git refs not listed: {ex.GetType().Name}");
                }
            }

            _isPopulatingDiagramHistoryRefs = true;
            try
            {
                DiagramHistoryRefComboBox.Items.Clear();
                foreach (var item in refItems) DiagramHistoryRefComboBox.Items.Add(item);
                DiagramHistoryRefComboBox.SelectedIndex = 0;
                DiagramHistoryRefComboBox.Visibility = refItems.Count > 1 ? Visibility.Visible : Visibility.Collapsed;
            }
            finally
            {
                _isPopulatingDiagramHistoryRefs = false;
            }

            RefreshDiagramHistoryTimelineExtras(emptyText);
            UpdateDiagramDiffModeButtons();
        }

        /// <summary>True when <c>git --version</c> doesn't run (through IGitCommandRunner; no process code here).</summary>
        private static async Task<bool> IsGitMissingAsync(string directory, CancellationToken ct)
        {
            try
            {
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
                timeout.CancelAfter(TimeSpan.FromSeconds(5));
                var result = await new ProcessGitCommandRunner().RunAsync(Directory.Exists(directory) ? directory : Environment.CurrentDirectory, timeout.Token, "--version");
                return result is not { ExitCode: 0 };
            }
            catch (Exception)
            {
                return true;
            }
        }

        private string? _diagramHistoryEmptyText;

        /// <summary>The timeline flyout's local-versions list and the empty / non-git text.</summary>
        private void RefreshDiagramHistoryTimelineExtras(string? emptyText)
        {
            if (emptyText != null) _diagramHistoryEmptyText = emptyText;
            if (_diagramHistoryCommits.Count > 0 || _diagramHistoryLocalVersions.Count > 0)
            {
                if (emptyText == null && _diagramHistoryEmptyText != null && _diagramHistoryEmptyText.StartsWith("No earlier", StringComparison.Ordinal))
                {
                    _diagramHistoryEmptyText = null;
                }
            }

            var now = DateTimeOffset.Now;
            var items = _diagramHistoryLocalVersions
                .Select(v => new LocalVersionItem(new DiagramVersionRef(DiagramVersionKind.LocalVersion, v.Id, V210Display.LocalVersionReasonText(v.Reason)),
                    v.SavedUtc, v.Label ?? string.Empty, now, v))
                .ToList();
            DiagramHistoryLocalVersionsList.ItemsSource = items;
            DiagramHistoryLocalVersionsList.Visibility = items.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
            DiagramHistoryLocalVersionsHeader.Visibility = items.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
            DiagramHistoryTimelineList.Visibility = _diagramHistoryCommits.Count > 0 ? Visibility.Visible : Visibility.Collapsed;

            var showEmpty = !string.IsNullOrEmpty(_diagramHistoryEmptyText);
            DiagramHistoryEmptyText.Text = _diagramHistoryEmptyText ?? string.Empty;
            DiagramHistoryEmptyText.Visibility = showEmpty ? Visibility.Visible : Visibility.Collapsed;
            DiagramHistorySaveVersionLink.Visibility = _diagramHistoryCommits.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        }

        /// <summary>Adds local versions (and, for Before, the chosen branch/tag tips) to a History combo.</summary>
        private void AppendV210HistoryComboItems(ComboBox combo, bool includeRef)
        {
            if (includeRef && _diagramHistoryWikiText != null)
            {
                combo.Items.Add(new ComboBoxItem { Content = _diagramHistoryWikiLabel, Tag = DiagramHistoryWikiTag });
            }
            if (includeRef)
            {
                foreach (var tag in _diagramHistoryRefTags)
                {
                    combo.Items.Add(new ComboBoxItem { Content = "Tip of " + tag.Substring(DiagramVersionSource.RefPrefix.Length), Tag = tag });
                }
            }
            var now = DateTimeOffset.Now;
            foreach (var v in _diagramHistoryLocalVersions)
            {
                var label = V210Display.LocalVersionReasonText(v.Reason) + " · " + V210Display.RelativeTime(v.SavedUtc, now)
                    + (string.IsNullOrEmpty(v.Label) ? string.Empty : " · " + v.Label);
                combo.Items.Add(new ComboBoxItem { Content = label, Tag = DiagramVersionSource.LocalPrefix + v.Id });
            }
        }

        private static bool IsV210HistoryTag(string? tag) =>
            tag != null && (tag == DiagramHistoryWikiTag || tag.StartsWith(DiagramVersionSource.LocalPrefix, StringComparison.Ordinal)
                || tag.StartsWith(DiagramVersionSource.RefPrefix, StringComparison.Ordinal));

        /// <summary>The text of a <c>local:&lt;id&gt;</c> or <c>ref:&lt;name&gt;</c> side.</summary>
        private async Task<string?> GetV210HistoryTextAsync(string tag, CancellationToken ct)
        {
            if (tag == DiagramHistoryWikiTag) return _diagramHistoryWikiText;
            var path = _diagramHistoryFilePath;
            if (string.IsNullOrEmpty(path)) return null;
            if (tag.StartsWith(DiagramVersionSource.LocalPrefix, StringComparison.Ordinal))
            {
                var id = tag.Substring(DiagramVersionSource.LocalPrefix.Length);
                var store = LocalVersions;
                return await Task.Run(() => store.Read(path, id), ct);
            }
            var location = _diagramHistoryLocation;
            if (location == null) return null;
            var name = tag.Substring(DiagramVersionSource.RefPrefix.Length);
            return await GitRepository.GetFileAtRefAsync(location.RepositoryRoot, name, location.RelativePath, ct);
        }

        private string DescribeV210HistorySide(string tag)
        {
            if (tag == DiagramHistoryWikiTag) return _diagramHistoryWikiLabel;
            if (tag.StartsWith(DiagramVersionSource.RefPrefix, StringComparison.Ordinal)) return tag.Substring(DiagramVersionSource.RefPrefix.Length);
            var id = tag.Substring(DiagramVersionSource.LocalPrefix.Length);
            var entry = _diagramHistoryLocalVersions.FirstOrDefault(v => v.Id == id);
            return entry == null
                ? "Local version"
                : "Local version " + entry.SavedUtc.ToLocalTime().ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);
        }

        private static string V210HistoryFileNamePart(string? tag)
        {
            if (tag == DiagramHistoryWikiTag) return "wiki";
            if (tag != null && tag.StartsWith(DiagramVersionSource.LocalPrefix, StringComparison.Ordinal)) return "local";
            if (tag != null && tag.StartsWith(DiagramVersionSource.RefPrefix, StringComparison.Ordinal))
            {
                var name = tag.Substring(DiagramVersionSource.RefPrefix.Length);
                var clean = new string(name.Select(c => char.IsLetterOrDigit(c) || c == '-' || c == '.' ? c : '-').ToArray());
                return clean.Length == 0 ? "ref" : clean;
            }
            return "commit";
        }

        /// <summary>"All history" / a branch or tag: the ref's tip becomes the Before side ("what changed since main").</summary>
        private void DiagramHistoryRefComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (!_isWindowInitialized) return;
            if (_isPopulatingDiagramHistoryRefs || !_isDiagramHistoryOpen) return;
            if ((DiagramHistoryRefComboBox.SelectedItem as ComboBoxItem)?.Tag is not string tag || tag.Length == 0) return;
            if (!_diagramHistoryRefTags.Contains(tag, StringComparer.Ordinal)) _diagramHistoryRefTags.Add(tag);
            var after = SelectedComboTag(DiagramHistoryAfterComboBox) ?? DiagramHistoryWorking;
            PopulateDiagramHistoryCombos(tag, after, includeDiskInBefore: _tabService.ActiveTab?.IsDirty == true);
            _ = RecomputeDiagramHistoryFromUiAsync();
        }

        private async Task RecomputeDiagramHistoryFromUiAsync()
        {
            try
            {
                SetDiagramHistoryBusy(true);
                await RecomputeDiagramHistoryAsync(selectFirstChanged: false, enter: false);
            }
            catch (Exception ex)
            {
                _logger.LogError($"Diagram History update failed: {ex.Message}", ex);
            }
            finally
            {
                SetDiagramHistoryBusy(false);
            }
        }

        #endregion

        #region v2.1 History: visual diff payload, mode and filters

        /// <summary>
        /// The v2.1 page payload (VisualDiffPayloadBuilder: every v1.6 key + mode, filter, overlay, changes), or null to
        /// fall back to the v1.6 payload when the structural diff fails.
        /// </summary>
        private string? BuildV210DiffPayload(StructuralDiagramDiff? structural, string title, string beforeLabel, string afterLabel)
        {
            if (structural == null) return null;
            try
            {
                VisualDiffPayloadBuilder.TryParseMode(DiagramDiffMode, out var mode);
                return VisualDiffPayloadBuilder.Build(structural, mode, _diagramDiffFilter, title, beforeLabel, afterLabel,
                    _gitHistorySettings.LoadDimUnchanged());
            }
            catch (Exception ex)
            {
                _logger.LogDebug($"v2.1 diff payload not built: {ex.GetType().Name}");
                return null;
            }
        }

        private void DiagramDiffSideBySideButton_Click(object sender, RoutedEventArgs e) => _ = ApplyDiagramDiffModeAsync("side");

        private void DiagramDiffOverlayButton_Click(object sender, RoutedEventArgs e) => _ = ApplyDiagramDiffModeAsync("overlay");

        /// <summary>Palette View.DiffSideBySide / View.DiffOverlay: opens History if closed, then applies the mode.</summary>
        internal void ToggleDiagramHistoryWithMode(string mode)
        {
            if (!VisualDiffPayloadBuilder.TryParseMode(mode, out _)) return;
            if (!_isDiagramHistoryOpen)
            {
                _diagramDiffMode = mode;
                InsightsSettings.SaveDiffMode(mode);
                _ = OpenDiagramHistoryAsync(DiagramHistoryWorking);
                return;
            }
            _ = ApplyDiagramDiffModeAsync(mode);
        }

        private async Task ApplyDiagramDiffModeAsync(string mode)
        {
            _diagramDiffMode = mode;
            InsightsSettings.SaveDiffMode(mode);
            UpdateDiagramDiffModeButtons();
            if (!_isDiagramHistoryOpen || !_isWebViewReady || PreviewBrowser?.CoreWebView2 == null) return;
            try
            {
                await PreviewBrowser.ExecuteScriptAsync($"window.setDiagramDiffMode && window.setDiagramDiffMode({JsonSerializer.Serialize(mode)})");
            }
            catch (Exception ex)
            {
                _logger.LogDebug($"Diff mode not applied: {ex.Message}");
            }
        }

        private void UpdateDiagramDiffModeButtons()
        {
            var overlay = DiagramDiffMode == "overlay";
            DiagramDiffSideBySideButton.IsChecked = !overlay;
            DiagramDiffOverlayButton.IsChecked = overlay;
        }

        /// <summary>Page → host <c>diagramDiffModeChanged {mode}</c> (S / O keys, the page's segmented switch).</summary>
        internal void OnDiagramDiffModeChanged(DiagramDiffModeMessage m)
        {
            if (m == null || !VisualDiffPayloadBuilder.TryParseMode(m.Mode, out _)) return;
            _diagramDiffMode = m.Mode;
            InsightsSettings.SaveDiffMode(m.Mode);
            UpdateDiagramDiffModeButtons();
        }

        /// <summary>Page → host <c>diagramDiffFilterChanged {filter}</c> (read with the raw-JSON reader).</summary>
        internal void OnDiagramDiffFilterChanged(DiagramDiffFilterMessage m)
        {
            if (m == null) return;
            _diagramDiffFilter = new VisualDiffFilter(m.Added, m.Removed, m.Modified, m.Unchanged);
        }

        /// <summary>Page → host <c>diagramDiffElementClick {key, side, line}</c>: selects the Changes row and jumps to the line.</summary>
        internal void OnDiagramDiffElementClick(DiagramDiffElementClickMessage m)
        {
            if (m == null || !_isDiagramHistoryOpen) return;
            var row = _diffChangeItems.FirstOrDefault(i => string.Equals(i.Change.Key, m.Key, StringComparison.Ordinal));
            if (row != null) DiffChangesList.SelectedItem = row;
            var line = m.Line ?? row?.Line;
            if (line is int l && !string.Equals(m.Side, "before", StringComparison.Ordinal)) RevealDiffLineInEditor(l);
        }

        /// <summary>A 1-based line of the selected pair's After code → the editor line (only when After is the editor text).</summary>
        private void RevealDiffLineInEditor(int codeLine)
        {
            try
            {
                if (SelectedComboTag(DiagramHistoryAfterComboBox) is not (null or DiagramHistoryWorking)) return;
                var pair = SelectedDiagramHistoryPair;
                if (pair == null || pair.AfterCode == null) return;
                var text = string.Join("\n", CodeEditor.Lines);
                var block = MermaidElementLocator.EnumerateBlocks(text, IsMarkdownContent(_currentContentType)).FirstOrDefault(b => b.Index == pair.Index);
                if (block == null) return;
                RevealAndHighlightEditorLine(block.ContentStartLine + codeLine - 1);
            }
            catch (Exception ex)
            {
                _logger.LogDebug($"Diff line not revealed: {ex.Message}");
            }
        }

        #endregion

        #region v2.1 History: Insights Dock Changes tab

        /// <summary>Structural diff of the selected pair → the Changes tab; returns it for the page payload.</summary>
        private StructuralDiagramDiff? UpdateDiagramDiffChanges(DiagramPair? pair)
        {
            StructuralDiagramDiff? structural = null;
            try
            {
                if (pair != null) structural = StructuralDiffEngine.CompareDiagram(pair.BeforeCode, pair.AfterCode, pair.Index, pair.Title);
            }
            catch (Exception ex)
            {
                _logger.LogDebug($"Structural diff failed: {ex.GetType().Name}");
            }
            _diagramHistoryStructural = structural;
            _diffChangeAll = structural == null
                ? new List<DiffChangeItem>()
                : structural.Changes.Where(c => c.Change != DiagramChangeKind.Unchanged).Select(c => new DiffChangeItem(c, structural.PairIndex)).ToList();

            DiffChangesSummaryText.Text = structural == null
                ? string.Empty
                : structural.IsStructural
                    ? V210Display.DiffSummaryText(structural.Metrics) + " · matched by " + structural.PairedBy.ToString().ToLowerInvariant()
                    : "Text diff (structural diff supports flowchart, sequence, class, state, ER) · " + V210Display.DiffSummaryText(structural.Metrics);
            ApplyDiffChangesFilter();
            return structural;
        }

        private void ApplyDiffChangesFilter()
        {
            DiagramChangeKind? only = DiffChangesFilterCombo.SelectedIndex switch
            {
                1 => DiagramChangeKind.Added,
                2 => DiagramChangeKind.Removed,
                3 => DiagramChangeKind.Modified,
                _ => null,
            };
            _diffChangeItems.Clear();
            foreach (var item in _diffChangeAll.Where(i => only == null || i.ChangeKind == only)) _diffChangeItems.Add(item);
            if (!ReferenceEquals(DiffChangesList.ItemsSource, _diffChangeItems)) DiffChangesList.ItemsSource = _diffChangeItems;
            DiffChangesEmptyText.Text = _isDiagramHistoryOpen
                ? (_diffChangeAll.Count == 0 ? "No structural changes in this diagram." : "No changes match the filter.")
                : "Open History (Ctrl+Shift+G) to compare versions.";
            DiffChangesEmptyText.Visibility = _diffChangeItems.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            SetInsightsTabCount("Changes", _diffChangeAll.Count);
        }

        private void ClearDiagramDiffChanges()
        {
            _diagramHistoryWikiText = null;
            _diagramHistoryStructural = null;
            _diffChangeAll = new List<DiffChangeItem>();
            DiffChangesSummaryText.Text = string.Empty;
            ApplyDiffChangesFilter();
        }

        private void DiffChangesFilterCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (!_isWindowInitialized) return;
            ApplyDiffChangesFilter();
        }

        /// <summary>A Changes row: pulse the element in the visual diff and move the caret to its line.</summary>
        private async void DiffChangesList_ItemClick(object sender, ItemClickEventArgs e)
        {
            if (e.ClickedItem is not DiffChangeItem item) return;
            if (item.Line is int line && item.ChangeKind != DiagramChangeKind.Removed) RevealDiffLineInEditor(line);
            if (!_isDiagramHistoryOpen || !_isWebViewReady || PreviewBrowser?.CoreWebView2 == null) return;
            try
            {
                await PreviewBrowser.ExecuteScriptAsync($"window.focusDiagramDiffElement && window.focusDiagramDiffElement({JsonSerializer.Serialize(item.Change.Key)})");
            }
            catch (Exception ex)
            {
                _logger.LogDebug($"Diff element not focused: {ex.Message}");
            }
        }

        private void DiffChangesExport_Click(object sender, RoutedEventArgs e) => _ = ExportPrReviewAsync();

        #endregion

        #region v2.1 History: Export PR Review

        private void ExportPrReview_Click(object sender, RoutedEventArgs e) => _ = ExportPrReviewAsync();

        /// <summary>
        /// Export PR Review (Markdown + PNG): the History bar's Before / After of the whole document →
        /// <c>&lt;doc folder&gt;/&lt;stem&gt;.review/</c> (review.md, review.json, diagram-&lt;n&gt;-diff.png). Falls back to a
        /// folder picker when the document folder isn't writable. Writes are atomic; a failure leaves a partial note.
        /// </summary>
        internal async Task ExportPrReviewAsync()
        {
            if (!_isDiagramHistoryOpen || string.IsNullOrEmpty(_diagramHistoryFilePath))
            {
                ShowToast("Open History (Ctrl+Shift+G) and pick the versions to compare first");
                if (!_isDiagramHistoryOpen) ToggleDiagramHistory();
                return;
            }

            var filePath = _diagramHistoryFilePath;
            var written = new List<string>();
            try
            {
                var ct = _diagramHistoryCts?.Token ?? CancellationToken.None;
                var beforeTag = SelectedComboTag(DiagramHistoryBeforeComboBox);
                var afterTag = SelectedComboTag(DiagramHistoryAfterComboBox) ?? DiagramHistoryWorking;
                var before = await GetDiagramHistoryTextAsync(beforeTag, ct);
                var after = await GetDiagramHistoryTextAsync(afterTag, ct);
                var beforeLabel = DescribeDiagramHistorySide(beforeTag);
                var afterLabel = DescribeDiagramHistorySide(afterTag);
                var isMarkdown = IsMarkdownContent(_currentContentType);
                var diff = await Task.Run(() => StructuralDiffEngine.CompareDocuments(
                    before == null ? null : NormalizeNewlines(before), after == null ? null : NormalizeNewlines(after), isMarkdown), ct);

                var folder = Path.Combine(Path.GetDirectoryName(filePath) ?? string.Empty, PrReviewExportBuilder.SuggestFolderName(filePath));
                try
                {
                    Directory.CreateDirectory(folder);
                }
                catch (Exception ex) when (ex is UnauthorizedAccessException or IOException)
                {
                    var picked = await PickBatchFolderAsync("ExportPrReview");
                    if (picked == null) return;
                    folder = Path.Combine(picked, PrReviewExportBuilder.SuggestFolderName(filePath));
                    Directory.CreateDirectory(folder);
                }

                // One PNG per changed diagram, rendered by the page from that diagram's payload
                var changed = diff.Diagrams.Where(d => d.Metrics.HasChanges || d.BeforeCode == null || d.AfterCode == null).ToList();
                var pngCount = 0;
                if (_isWebViewReady && PreviewBrowser?.CoreWebView2 != null)
                {
                    VisualDiffPayloadBuilder.TryParseMode(DiagramDiffMode, out var mode);
                    foreach (var d in changed)
                    {
                        ct.ThrowIfCancellationRequested();
                        var payload = VisualDiffPayloadBuilder.Build(d, mode, VisualDiffFilter.All, d.Title ?? $"Diagram {d.PairIndex + 1}", beforeLabel, afterLabel);
                        await PreviewBrowser.ExecuteScriptAsync($"window.updateDiagramDiff && window.updateDiagramDiff({payload})");
                        await Task.Delay(400, ct);
                        var svg = await GetDiagramDiffExportSvgAsync(DiagramDiffMode, ct);
                        if (string.IsNullOrWhiteSpace(svg)) continue;
                        var png = await _diagramExportService.RasterizeSvgToPngAsync(svg, 2.0f, "#FFFFFF");
                        if (png.Length == 0) continue;
                        var pngPath = Path.Combine(folder, $"diagram-{(d.PairIndex + 1).ToString(CultureInfo.InvariantCulture)}-diff.png");
                        await WriteFileAtomicAsync(pngPath, png, ct);
                        written.Add(pngPath);
                        pngCount++;
                    }
                    // Put the selected pair back on screen
                    await PushDiagramHistoryPairAsync(beforeTag, afterTag, enter: false);
                }

                var options = new PrReviewOptions(Path.GetFileName(filePath), beforeLabel, afterLabel,
                    pngCount > 0 ? "diagram-{n}-diff.png" : null, AppVersionInfo.GetInstalledVersion(), DateTimeOffset.UtcNow);
                var markdown = PrReviewExportBuilder.BuildMarkdown(diff, options);
                var json = PrReviewExportBuilder.BuildJson(diff, options);
                var mdPath = Path.Combine(folder, "review.md");
                await WriteFileAtomicAsync(mdPath, new UTF8Encoding(false).GetBytes(markdown), ct);
                written.Add(mdPath);
                await WriteFileAtomicAsync(Path.Combine(folder, "review.json"), new UTF8Encoding(false).GetBytes(json), ct);

                _diffExportFolder = folder;
                _diffExportMarkdown = markdown;
                DiffExportInfoBar.Severity = InfoBarSeverity.Success;
                DiffExportInfoBar.Title = "PR review exported";
                DiffExportInfoBar.Message = $"review.md, review.json and {pngCount} PNG in {Path.GetFileName(folder)} ({changed.Count} changed {(changed.Count == 1 ? "diagram" : "diagrams")}).";
                DiffExportOpenFolderButton.Visibility = Visibility.Visible;
                DiffExportCopyMarkdownButton.Visibility = Visibility.Visible;
                DiffExportInfoBar.IsOpen = true;
                _logger.LogInformation($"PR review exported ({changed.Count} changed diagram(s), {pngCount} PNG)");
            }
            catch (OperationCanceledException)
            {
                ShowDiffExportFailure($"Export cancelled after {written.Count} file(s).");
            }
            catch (Exception ex)
            {
                _logger.LogError($"PR review export failed: {ex.GetType().Name}", ex);
                ShowDiffExportFailure(written.Count == 0
                    ? "The PR review couldn't be exported."
                    : $"The PR review export stopped after {written.Count} file(s); the folder holds a partial export.");
            }
        }

        private void ShowDiffExportFailure(string message)
        {
            _diffExportMarkdown = null;
            DiffExportInfoBar.Severity = InfoBarSeverity.Error;
            DiffExportInfoBar.Title = "PR review";
            DiffExportInfoBar.Message = message;
            DiffExportOpenFolderButton.Visibility = _diffExportFolder != null ? Visibility.Visible : Visibility.Collapsed;
            DiffExportCopyMarkdownButton.Visibility = Visibility.Collapsed;
            DiffExportInfoBar.IsOpen = true;
        }

        /// <summary>
        /// window.getDiagramDiffExportSvg(mode) returns a Promise, which ExecuteScriptAsync can't await: the result is
        /// parked on a page variable and polled (the Promise-retry pattern of GetWalkthroughFrameJsonAsync).
        /// </summary>
        private async Task<string?> GetDiagramDiffExportSvgAsync(string mode, CancellationToken ct)
        {
            var start = "(function(){window.__mddDiffExport=undefined;if(!window.getDiagramDiffExportSvg){window.__mddDiffExport=null;return;}"
                + $"Promise.resolve(window.getDiagramDiffExportSvg({JsonSerializer.Serialize(mode)})).then(function(s){{window.__mddDiffExport=s||null;}},function(){{window.__mddDiffExport=null;}});}})()";
            await PreviewBrowser.CoreWebView2.ExecuteScriptAsync(start);
            for (var attempt = 0; attempt < 100; attempt++)
            {
                ct.ThrowIfCancellationRequested();
                var json = await PreviewBrowser.CoreWebView2.ExecuteScriptAsync("window.__mddDiffExport === undefined ? '__pending__' : window.__mddDiffExport");
                if (json == "null") return null;
                if (!string.IsNullOrEmpty(json) && json.StartsWith("\"", StringComparison.Ordinal))
                {
                    var value = JsonSerializer.Deserialize<string>(json);
                    if (value != "__pending__") return value;
                }
                await Task.Delay(100, ct);
            }
            return null;
        }

        private void DiffExportOpenFolder_Click(object sender, RoutedEventArgs e)
        {
            var folder = _diffExportFolder;
            if (string.IsNullOrEmpty(folder)) return;
            // The status-bar note owns the folder-open helper; this partial launches nothing itself
            ShowStatusNote("PR review exported", folderToOpen: folder);
            StatusNoteOpenFolderButton_Click(sender, e);
        }

        private async void DiffExportCopyMarkdown_Click(object sender, RoutedEventArgs e)
        {
            var markdown = _diffExportMarkdown;
            if (string.IsNullOrEmpty(markdown)) return;
            ShowToast(await _clipboardService.CopyTextToClipboardAsync(markdown) ? "Review Markdown copied" : "The Markdown could not be copied");
        }

        #endregion
    }
}
