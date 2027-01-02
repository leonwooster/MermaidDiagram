// MainWindow.DiagramHistory.cs
// Partial class for MainWindow containing the v1.6 Git Diagram Diff & Timeline (Tools menu,
// Ctrl+Shift+G): a bar above the preview (DiagramHistoryBar, its own Auto row) picks a Before and an
// After version of the active file — commits from `git log --follow` (GitDiagramHistoryService:
// ArgumentList, validated hashes, `--` before paths, no shell), the saved file on disk or the
// unsaved editor text — and the preview shows both diagrams side by side with added / removed /
// modified nodes and edges highlighted (MermaidDiagramDiffService → window.enterDiagramDiff).
// Restore replaces one diagram (or the whole file) in the editor as one undo step; it never writes
// to disk. Export Diff HTML writes a script-free report (DiagramDiffReportBuilder). Closes on Esc,
// the X button, Ctrl+Shift+G and tab switches. Nothing is stored in session.json.

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Windows.Storage.Pickers;
using MermaidDiagramApp.Converters;
using MermaidDiagramApp.Services;
using MermaidDiagramApp.Services.Logging;
using MermaidDiagramApp.ViewModels;

namespace MermaidDiagramApp
{
    public sealed partial class MainWindow
    {
        #region Git Diagram Diff & Timeline

        /// <summary>ComboBox tag of the unsaved editor text.</summary>
        private const string DiagramHistoryWorking = "working";

        /// <summary>ComboBox tag of the saved file on disk.</summary>
        private const string DiagramHistoryAfterDisk = "disk";

        private static readonly TimeSpan DiagramHistoryLiveUpdateDelay = TimeSpan.FromMilliseconds(600);

        /// <summary>How many commits to read when looking for the newest one that differs from the working tree.</summary>
        private const int DiagramHistoryDefaultSearchDepth = 5;

        private readonly GitHistorySettingsService _gitHistorySettings = ResolveAppService<GitHistorySettingsService>() ?? new GitHistorySettingsService();
        private GitDiagramHistoryService? _gitDiagramHistoryService;

        private GitDiagramHistoryService GitDiagramHistory =>
            _gitDiagramHistoryService ??= ResolveAppService<GitDiagramHistoryService>() ?? new GitDiagramHistoryService();

        private bool _isDiagramHistoryOpen;
        private Guid _diagramHistoryTabId;
        private string? _diagramHistoryFilePath;
        private GitFileLocation? _diagramHistoryLocation;
        private List<GitCommitItem> _diagramHistoryCommits = new();
        private readonly Dictionary<string, string?> _diagramHistoryTextCache = new(StringComparer.Ordinal);
        private IReadOnlyList<DiagramPair> _diagramHistoryPairs = Array.Empty<DiagramPair>();
        private DiagramDiffResult? _diagramHistoryDiff;
        private bool _isPopulatingDiagramHistory;
        private bool _diagramHistoryRestoreWholeFile;
        private CancellationTokenSource? _diagramHistoryCts;
        private DispatcherTimer? _diagramHistoryLiveTimer;

        private bool IsDiagramHistoryOpen => _isDiagramHistoryOpen;

        private void GitDiagramHistory_Click(object sender, RoutedEventArgs e)
        {
            ToggleDiagramHistory();
        }

        /// <summary>Ctrl+Shift+G (window and preview) and Tools > Git Diagram Diff &amp; Timeline.</summary>
        private void ToggleDiagramHistory()
        {
            if (_isDiagramHistoryOpen)
            {
                CloseDiagramHistory();
                return;
            }
            _ = OpenDiagramHistoryAsync(DiagramHistoryWorking);
        }

        /// <summary>
        /// Opens Diagram History for the active tab. <paramref name="afterTag"/> "working" compares a
        /// commit with the editor text; "disk" (InfoBar Compare → Visual diff) compares the saved file
        /// with the editor text, which needs no repository.
        /// </summary>
        private async Task OpenDiagramHistoryAsync(string afterTag)
        {
            var tab = _tabService.ActiveTab;
            var filePath = tab?.FilePath;
            if (tab == null || string.IsNullOrEmpty(filePath))
            {
                ShowToast("Save the file to see its Git history");
                return;
            }

            var diskCompare = afterTag == DiagramHistoryAfterDisk;
            _diagramHistoryCts?.Cancel();
            var cts = new CancellationTokenSource();
            _diagramHistoryCts = cts;

            try
            {
                var location = await GitDiagramHistory.LocateAsync(filePath, cts.Token);
                if (!diskCompare)
                {
                    // v2.1: without Git history the bar compares local versions (MainWindow.V210History.cs)
                    if (location == null)
                    {
                        ShowToast("This file isn't in a Git repository: showing local versions");
                    }
                    else if (!location.IsTracked)
                    {
                        ShowToast("This file has no commits yet: showing local versions");
                    }
                }

                // Presentation Mode hides the preview chrome; Split Compare may stay open
                if (_presentation.IsActive) StopPresentation();
                if (_walkthrough.IsActive) StopWalkthrough();

                SyncEditorToActiveTab();
                _isDiagramHistoryOpen = true;
                _diagramHistoryTabId = tab.Id;
                _diagramHistoryFilePath = filePath;
                _diagramHistoryLocation = location;
                _diagramHistoryTextCache.Clear();
                _diagramHistoryCommits = new List<GitCommitItem>();
                _diagramHistoryPairs = Array.Empty<DiagramPair>();
                _diagramHistoryDiff = null;
                DiagramHistoryBar.Visibility = Visibility.Visible;
                SetDiagramHistoryBusy(true);

                if (location is { IsTracked: true })
                {
                    var maxCommits = _gitHistorySettings.LoadMaxCommits();
                    var commits = await GitDiagramHistory.GetFileHistoryAsync(filePath, maxCommits, cts.Token);
                    var now = DateTimeOffset.Now;
                    _diagramHistoryCommits = commits.Select(c => GitCommitItem.FromCommit(c, now)).ToList();
                }
                if (cts.IsCancellationRequested || !_isDiagramHistoryOpen) return;

                await LoadDiagramHistoryV210StateAsync(filePath, location, cts.Token);
                if (cts.IsCancellationRequested || !_isDiagramHistoryOpen) return;

                DiagramHistoryTimelineList.ItemsSource = _diagramHistoryCommits;
                var beforeTag = diskCompare ? DiagramHistoryAfterDisk : await FindDefaultBeforeTagAsync(cts.Token);
                if (cts.IsCancellationRequested || !_isDiagramHistoryOpen) return;

                PopulateDiagramHistoryCombos(beforeTag, DiagramHistoryWorking, includeDiskInBefore: diskCompare || tab.IsDirty);
                await RecomputeDiagramHistoryAsync(selectFirstChanged: true, enter: true);
                _logger.LogInformation($"Diagram History opened for '{tab.FileName}' ({_diagramHistoryCommits.Count} commit(s))");
            }
            catch (OperationCanceledException)
            {
                // Closed or reopened while loading
            }
            catch (Exception ex)
            {
                _logger.LogError($"Diagram History failed: {ex.Message}", ex);
                ShowToast("Diagram History could not be opened");
                CloseDiagramHistory();
            }
            finally
            {
                if (ReferenceEquals(_diagramHistoryCts, cts)) SetDiagramHistoryBusy(false);
            }
        }

        /// <summary>The newest commit whose content differs from the working tree (usually HEAD).</summary>
        private async Task<string?> FindDefaultBeforeTagAsync(CancellationToken ct)
        {
            if (_diagramHistoryCommits.Count == 0) return FindDefaultLocalVersionTag();
            var working = CodeEditor.Text ?? string.Empty;
            foreach (var commit in _diagramHistoryCommits.Take(DiagramHistoryDefaultSearchDepth))
            {
                var text = await GetDiagramHistoryTextAsync(commit.Hash, ct);
                if (text != null && !string.Equals(NormalizeNewlines(text), NormalizeNewlines(working), StringComparison.Ordinal))
                {
                    return commit.Hash;
                }
            }
            return _diagramHistoryCommits[0].Hash;
        }

        private static string NormalizeNewlines(string text) => text.Replace("\r\n", "\n", StringComparison.Ordinal);

        private void PopulateDiagramHistoryCombos(string? beforeTag, string afterTag, bool includeDiskInBefore)
        {
            _isPopulatingDiagramHistory = true;
            try
            {
                var dirty = _tabService.ActiveTab?.IsDirty == true;

                DiagramHistoryAfterComboBox.Items.Clear();
                DiagramHistoryAfterComboBox.Items.Add(new ComboBoxItem { Content = "Working tree (unsaved editor)", Tag = DiagramHistoryWorking });
                if (dirty) DiagramHistoryAfterComboBox.Items.Add(new ComboBoxItem { Content = "Saved file on disk", Tag = DiagramHistoryAfterDisk });
                foreach (var commit in _diagramHistoryCommits)
                {
                    DiagramHistoryAfterComboBox.Items.Add(new ComboBoxItem { Content = commit.PickerText, Tag = commit.Hash });
                }
                AppendV210HistoryComboItems(DiagramHistoryAfterComboBox, includeRef: false);

                DiagramHistoryBeforeComboBox.Items.Clear();
                if (includeDiskInBefore) DiagramHistoryBeforeComboBox.Items.Add(new ComboBoxItem { Content = "Saved file on disk", Tag = DiagramHistoryAfterDisk });
                foreach (var commit in _diagramHistoryCommits)
                {
                    DiagramHistoryBeforeComboBox.Items.Add(new ComboBoxItem { Content = commit.PickerText, Tag = commit.Hash });
                }
                AppendV210HistoryComboItems(DiagramHistoryBeforeComboBox, includeRef: true);

                SelectComboTag(DiagramHistoryAfterComboBox, afterTag);
                SelectComboTag(DiagramHistoryBeforeComboBox, beforeTag);
            }
            finally
            {
                _isPopulatingDiagramHistory = false;
            }
        }

        private static void SelectComboTag(ComboBox combo, string? tag)
        {
            var item = combo.Items.OfType<ComboBoxItem>().FirstOrDefault(i => string.Equals(i.Tag as string, tag, StringComparison.Ordinal))
                ?? combo.Items.OfType<ComboBoxItem>().FirstOrDefault();
            combo.SelectedItem = item;
        }

        private static string? SelectedComboTag(ComboBox combo) => (combo.SelectedItem as ComboBoxItem)?.Tag as string;

        /// <summary>The text of a side: the editor, the saved file or a commit (cached per hash).</summary>
        private async Task<string?> GetDiagramHistoryTextAsync(string? tag, CancellationToken ct)
        {
            if (string.IsNullOrEmpty(tag)) return null;
            if (tag == DiagramHistoryWorking) return CodeEditor.Text ?? string.Empty;
            if (tag == DiagramHistoryAfterDisk)
            {
                return string.IsNullOrEmpty(_diagramHistoryFilePath) ? null : await ReadFileWithRetryAsync(_diagramHistoryFilePath);
            }

            if (_diagramHistoryTextCache.TryGetValue(tag, out var cached)) return cached;
            if (IsV210HistoryTag(tag))
            {
                var versionText = await GetV210HistoryTextAsync(tag, ct);
                _diagramHistoryTextCache[tag] = versionText;
                return versionText;
            }
            var commit = _diagramHistoryCommits.FirstOrDefault(c => c.Hash == tag);
            if (commit == null || _diagramHistoryLocation == null) return null;
            var text = await GitDiagramHistory.GetFileAtCommitAsync(_diagramHistoryLocation.RepositoryRoot, commit.Hash, commit.PathAtCommit, ct);
            _diagramHistoryTextCache[tag] = text;
            return text;
        }

        private string DescribeDiagramHistorySide(string? tag)
        {
            if (tag == DiagramHistoryWorking) return "Working tree";
            if (tag == DiagramHistoryAfterDisk) return "Saved file";
            if (IsV210HistoryTag(tag)) return DescribeV210HistorySide(tag!);
            return _diagramHistoryCommits.FirstOrDefault(c => c.Hash == tag)?.ShortLabel ?? "(none)";
        }

        /// <summary>
        /// Pairs the diagrams of both sides, computes the selected pair's diff, updates the badges and
        /// pushes both diagrams with their highlights to the page.
        /// </summary>
        private async Task RecomputeDiagramHistoryAsync(bool selectFirstChanged, bool enter)
        {
            if (!_isDiagramHistoryOpen) return;
            var ct = _diagramHistoryCts?.Token ?? CancellationToken.None;
            var beforeTag = SelectedComboTag(DiagramHistoryBeforeComboBox);
            var afterTag = SelectedComboTag(DiagramHistoryAfterComboBox) ?? DiagramHistoryWorking;

            var before = await GetDiagramHistoryTextAsync(beforeTag, ct);
            var after = await GetDiagramHistoryTextAsync(afterTag, ct);
            if (!_isDiagramHistoryOpen || ct.IsCancellationRequested) return;

            var isMarkdown = IsMarkdownContent(_currentContentType);
            _diagramHistoryPairs = MermaidDiagramDiffService.PairDiagrams(before, after, isMarkdown);

            var previousIndex = DiagramHistoryDiagramComboBox.SelectedIndex;
            _isPopulatingDiagramHistory = true;
            try
            {
                DiagramHistoryDiagramComboBox.Items.Clear();
                foreach (var pair in _diagramHistoryPairs)
                {
                    var suffix = pair.BeforeCode == null ? " (added)" : pair.AfterCode == null ? " (removed)" : string.Empty;
                    DiagramHistoryDiagramComboBox.Items.Add(new ComboBoxItem { Content = pair.Title + suffix, Tag = pair.Index });
                }
                DiagramHistoryDiagramComboBox.Visibility = _diagramHistoryPairs.Count > 1 ? Visibility.Visible : Visibility.Collapsed;

                var index = previousIndex >= 0 && previousIndex < _diagramHistoryPairs.Count ? previousIndex : 0;
                if (selectFirstChanged && _diagramHistoryPairs.Count > 1)
                {
                    var changed = _diagramHistoryPairs.FirstOrDefault(p =>
                        p.BeforeCode == null || p.AfterCode == null || MermaidDiagramDiffService.Compare(p.BeforeCode, p.AfterCode).Summary.HasChanges
                        || (!MermaidDiagramDiffService.Compare(p.BeforeCode, p.AfterCode).IsStructural
                            && !string.Equals(p.BeforeCode, p.AfterCode, StringComparison.Ordinal)));
                    index = changed?.Index ?? CaretDiagramIndex();
                }
                if (_diagramHistoryPairs.Count > 0) DiagramHistoryDiagramComboBox.SelectedIndex = System.Math.Clamp(index, 0, _diagramHistoryPairs.Count - 1);
            }
            finally
            {
                _isPopulatingDiagramHistory = false;
            }

            await PushDiagramHistoryPairAsync(beforeTag, afterTag, enter);
        }

        /// <summary>The diagram (block index) containing the editor caret; 0 when none.</summary>
        private int CaretDiagramIndex()
        {
            try
            {
                var line = CodeEditor.CurrentLineIndex + 1;
                var blocks = MermaidElementLocator.EnumerateBlocks(string.Join("\n", CodeEditor.Lines), IsMarkdownContent(_currentContentType));
                return blocks.FirstOrDefault(b => line >= b.FenceLine && line <= (b.CloseFenceLine ?? b.ContentEndLine))?.Index ?? 0;
            }
            catch (Exception)
            {
                return 0;
            }
        }

        private DiagramPair? SelectedDiagramHistoryPair =>
            DiagramHistoryDiagramComboBox.SelectedIndex >= 0 && DiagramHistoryDiagramComboBox.SelectedIndex < _diagramHistoryPairs.Count
                ? _diagramHistoryPairs[DiagramHistoryDiagramComboBox.SelectedIndex]
                : _diagramHistoryPairs.FirstOrDefault();

        private async Task PushDiagramHistoryPairAsync(string? beforeTag, string afterTag, bool enter)
        {
            var pair = SelectedDiagramHistoryPair;
            var diff = MermaidDiagramDiffService.Compare(pair?.BeforeCode, pair?.AfterCode);
            _diagramHistoryDiff = diff;
            UpdateDiagramHistoryBadges(diff, pair);

            // Restore needs a Before side that isn't the working tree
            var canRestore = beforeTag != null && beforeTag != DiagramHistoryWorking;
            DiagramHistoryRestoreButton.IsEnabled = canRestore;
            DiagramHistoryRestoreDiagramMenuItem.IsEnabled = canRestore && pair?.BeforeCode != null;
            DiagramHistoryExportButton.IsEnabled = pair != null;
            DiagramHistoryPrSummaryButton.IsEnabled = pair != null;

            if (!_isWebViewReady || PreviewBrowser?.CoreWebView2 == null) return;

            var title = pair?.Title ?? "Diagram";
            var structural = UpdateDiagramDiffChanges(pair);
            var payload = BuildV210DiffPayload(structural, title, DescribeDiagramHistorySide(beforeTag), DescribeDiagramHistorySide(afterTag)) ?? "{" +
                $"\"title\":{JsonSerializer.Serialize(title)}," +
                $"\"before\":{{\"code\":{JsonSerializer.Serialize(pair?.BeforeCode)},\"label\":{JsonSerializer.Serialize(DescribeDiagramHistorySide(beforeTag))}}}," +
                $"\"after\":{{\"code\":{JsonSerializer.Serialize(pair?.AfterCode)},\"label\":{JsonSerializer.Serialize(DescribeDiagramHistorySide(afterTag))}}}," +
                $"\"highlights\":{MermaidDiagramDiffService.BuildHighlightPayload(diff)}," +
                $"\"structural\":{(diff.IsStructural ? "true" : "false")}," +
                $"\"diagramType\":{JsonSerializer.Serialize(diff.DiagramType)}," +
                $"\"dimUnchanged\":{(_gitHistorySettings.LoadDimUnchanged() ? "true" : "false")}" +
                "}";

            try
            {
                var fn = enter ? "enterDiagramDiff" : "updateDiagramDiff";
                await PreviewBrowser.ExecuteScriptAsync($"window.{fn} && window.{fn}({payload})");
            }
            catch (Exception ex)
            {
                _logger.LogDebug($"Diagram diff not pushed to the preview: {ex.Message}");
            }
        }

        private void UpdateDiagramHistoryBadges(DiagramDiffResult diff, DiagramPair? pair)
        {
            if (pair != null && (pair.BeforeCode == null || pair.AfterCode == null))
            {
                // A whole diagram added / removed
                DiagramHistoryAddedText.Text = pair.BeforeCode == null ? "+ Diagram added" : string.Empty;
                DiagramHistoryRemovedText.Text = pair.AfterCode == null ? V160Display.Minus + " Diagram removed" : string.Empty;
                DiagramHistoryModifiedText.Text = string.Empty;
                DiagramHistoryAddedBadge.Visibility = V160Display.VisibleIf(pair.BeforeCode == null);
                DiagramHistoryRemovedBadge.Visibility = V160Display.VisibleIf(pair.AfterCode == null);
                DiagramHistoryModifiedBadge.Visibility = Visibility.Collapsed;
                return;
            }

            if (!diff.IsStructural)
            {
                var textChanges = diff.TextDiff?.Summary;
                DiagramHistoryAddedText.Text = textChanges is { HasChanges: true }
                    ? $"+{textChanges.AddedLines} lines"
                    : V160Display.NoDiagramChangesText;
                DiagramHistoryRemovedText.Text = textChanges is { RemovedLines: > 0 } ? $"{V160Display.Minus}{textChanges.RemovedLines} lines" : string.Empty;
                DiagramHistoryModifiedText.Text = string.Empty;
                DiagramHistoryAddedBadge.Visibility = Visibility.Visible;
                DiagramHistoryRemovedBadge.Visibility = V160Display.VisibleIf(textChanges is { RemovedLines: > 0 });
                DiagramHistoryModifiedBadge.Visibility = Visibility.Collapsed;
                return;
            }

            var summary = diff.Summary;
            DiagramHistoryAddedText.Text = V160Display.AddedOrNoChangesText(summary);
            DiagramHistoryRemovedText.Text = V160Display.RemovedBadgeText(summary);
            DiagramHistoryModifiedText.Text = V160Display.ModifiedBadgeText(summary);
            DiagramHistoryAddedBadge.Visibility = V160Display.AddedBadgeVisibility(summary);
            DiagramHistoryRemovedBadge.Visibility = V160Display.RemovedBadgeVisibility(summary);
            DiagramHistoryModifiedBadge.Visibility = V160Display.ModifiedBadgeVisibility(summary);
        }

        private void SetDiagramHistoryBusy(bool busy)
        {
            DiagramHistoryProgressRing.IsActive = busy;
            DiagramHistoryProgressRing.Visibility = busy ? Visibility.Visible : Visibility.Collapsed;
        }

        private async void DiagramHistorySide_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (!_isWindowInitialized) return;
            if (_isPopulatingDiagramHistory || !_isDiagramHistoryOpen) return;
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

        private async void DiagramHistoryDiagram_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (!_isWindowInitialized) return;
            if (_isPopulatingDiagramHistory || !_isDiagramHistoryOpen) return;
            try
            {
                await PushDiagramHistoryPairAsync(SelectedComboTag(DiagramHistoryBeforeComboBox),
                    SelectedComboTag(DiagramHistoryAfterComboBox) ?? DiagramHistoryWorking, enter: false);
            }
            catch (Exception ex)
            {
                _logger.LogError($"Diagram History diagram switch failed: {ex.Message}", ex);
            }
        }

        /// <summary>Timeline: picking a commit makes it the Before side.</summary>
        private void DiagramHistoryTimelineList_ItemClick(object sender, ItemClickEventArgs e)
        {
            if (e.ClickedItem is not GitCommitItem commit) return;
            SelectComboTag(DiagramHistoryBeforeComboBox, commit.Hash);
            DiagramHistoryTimelineButton.Flyout?.Hide();
        }

        /// <summary>"Dim unchanged" checkbox in the page.</summary>
        private void HandleDiagramDiffPreferences(WebMessage message)
        {
            var prefs = CanvasWebMessages.ReadDiagramDiffPreferences(message);
            if (prefs != null) _gitHistorySettings.SaveDimUnchanged(prefs.DimUnchanged);
        }

        /// <summary>Editor edits while After = working tree re-render the diff after 600 ms.</summary>
        private void OnEditorTextChangedForDiagramHistory()
        {
            if (!_isDiagramHistoryOpen || SelectedComboTag(DiagramHistoryAfterComboBox) != DiagramHistoryWorking) return;
            if (_diagramHistoryLiveTimer == null)
            {
                _diagramHistoryLiveTimer = new DispatcherTimer { Interval = DiagramHistoryLiveUpdateDelay };
                _diagramHistoryLiveTimer.Tick += DiagramHistoryLiveTimer_Tick;
            }
            _diagramHistoryLiveTimer.Stop();
            _diagramHistoryLiveTimer.Start();
        }

        private async void DiagramHistoryLiveTimer_Tick(object? sender, object e)
        {
            _diagramHistoryLiveTimer?.Stop();
            try
            {
                await RecomputeDiagramHistoryAsync(selectFirstChanged: false, enter: false);
            }
            catch (Exception ex)
            {
                _logger.LogDebug($"Diagram History live update failed: {ex.Message}");
            }
        }

        #region Restore

        /// <summary>The split button's main part: "Restore this diagram".</summary>
        private void DiagramHistoryRestoreButton_Click(SplitButton sender, SplitButtonClickEventArgs args)
        {
            ConfirmDiagramHistoryRestore(wholeFile: false);
        }

        private void DiagramHistoryRestore_Click(object sender, RoutedEventArgs e)
        {
            ConfirmDiagramHistoryRestore(wholeFile: false);
        }

        private void DiagramHistoryRestoreFile_Click(object sender, RoutedEventArgs e)
        {
            ConfirmDiagramHistoryRestore(wholeFile: true);
        }

        private void ConfirmDiagramHistoryRestore(bool wholeFile)
        {
            var beforeTag = SelectedComboTag(DiagramHistoryBeforeComboBox);
            if (beforeTag == null || beforeTag == DiagramHistoryWorking) return;
            var pair = SelectedDiagramHistoryPair;
            if (!wholeFile && pair?.BeforeCode == null)
            {
                ShowToast("This diagram doesn't exist in the Before version");
                return;
            }

            _diagramHistoryRestoreWholeFile = wholeFile;
            var version = beforeTag == DiagramHistoryAfterDisk ? "the saved file"
                : IsV210HistoryTag(beforeTag) ? DescribeDiagramHistorySide(beforeTag)
                : _diagramHistoryCommits.FirstOrDefault(c => c.Hash == beforeTag)?.ShortHash ?? beforeTag;
            DiagramHistoryRestoreConfirmText.Text = wholeFile
                ? $"Replace the whole editor text with the version from {version}? You can undo with Ctrl+Z."
                : $"Replace diagram {(pair!.Index + 1)} in the editor with the version from {version}? You can undo with Ctrl+Z.";
            FlyoutBase.ShowAttachedFlyout(DiagramHistoryRestoreButton);
        }

        private void DiagramHistoryRestoreCancel_Click(object sender, RoutedEventArgs e)
        {
            DiagramHistoryRestoreConfirmFlyout.Hide();
        }

        private async void DiagramHistoryRestoreConfirm_Click(object sender, RoutedEventArgs e)
        {
            DiagramHistoryRestoreConfirmFlyout.Hide();
            try
            {
                var beforeTag = SelectedComboTag(DiagramHistoryBeforeComboBox);
                // v2.1: a local version of the current text first, so a restore can always be undone from History
                if (!string.IsNullOrEmpty(_diagramHistoryFilePath))
                {
                    CaptureLocalVersion(_diagramHistoryFilePath, CodeEditor.Text ?? string.Empty, LocalVersionReason.BeforeRestore);
                }
                if (_diagramHistoryRestoreWholeFile)
                {
                    var text = await GetDiagramHistoryTextAsync(beforeTag, CancellationToken.None);
                    if (text == null)
                    {
                        ShowToast("That version could not be read");
                        return;
                    }
                    RestoreWholeEditorText(text);
                    ShowToast($"Restored the file from {DescribeDiagramHistorySide(beforeTag)}. Press Ctrl+Z to undo.");
                }
                else if (SelectedDiagramHistoryPair is { BeforeCode: { } code } pair)
                {
                    if (RestoreDiagramInEditor(pair.Index, code))
                    {
                        ShowToast($"Restored diagram {pair.Index + 1} from {DescribeDiagramHistorySide(beforeTag)}. Press Ctrl+Z to undo.");
                    }
                }
            }
            catch (Exception ex)
            {
                _logger.LogError($"Diagram History restore failed: {ex.Message}", ex);
                ShowToast("The restore could not be applied");
            }
            ScheduleLint();
        }

        /// <summary>Replaces the whole editor text as one selection replacement (one undo step). Never saves.</summary>
        private void RestoreWholeEditorText(string text)
        {
            var current = string.Join("\n", CodeEditor.Lines);
            CodeEditor.SetSelection(0, current.Length);
            CodeEditor.SelectedText = NormalizeNewlines(text);
        }

        /// <summary>Replaces diagram <paramref name="index"/>'s content lines with <paramref name="code"/> (one undo step).</summary>
        private bool RestoreDiagramInEditor(int index, string code)
        {
            var text = string.Join("\n", CodeEditor.Lines);
            var lines = CodeEditor.Lines.ToList();
            var block = MermaidElementLocator.EnumerateBlocks(text, IsMarkdownContent(_currentContentType)).FirstOrDefault(b => b.Index == index);
            if (block == null)
            {
                ShowToast("That diagram is no longer in the editor");
                return false;
            }

            var newLines = NormalizeNewlines(code).TrimEnd('\n').Split('\n');
            var start = block.ContentStartLine;
            var count = System.Math.Max(0, block.ContentEndLine - block.ContentStartLine + 1);
            var expected = lines.Skip(start - 1).Take(count).ToList();
            var edit = new SourceEdit(start, count, newLines, expected);
            if (!TryApplySourceEdit(edit, out var error))
            {
                ShowToast(error ?? "The source changed. Try again.");
                return false;
            }
            return true;
        }

        #endregion

        /// <summary>Export Diff HTML: a self-contained report with no script.</summary>
        private async void DiagramHistoryExport_Click(object sender, RoutedEventArgs e)
        {
            var diff = _diagramHistoryDiff;
            var pair = SelectedDiagramHistoryPair;
            if (diff == null || pair == null) return;

            try
            {
                var beforeTag = SelectedComboTag(DiagramHistoryBeforeComboBox);
                var afterTag = SelectedComboTag(DiagramHistoryAfterComboBox) ?? DiagramHistoryWorking;
                var stem = Path.GetFileNameWithoutExtension(_diagramHistoryFilePath) ?? "diagram";

                var picker = new FileSavePicker
                {
                    SettingsIdentifier = "ExportDiagramDiff",
                    SuggestedStartLocation = PickerLocationId.DocumentsLibrary,
                    SuggestedFileName = $"{stem}.diagram-diff-{DiffFileNamePart(beforeTag)}-{DiffFileNamePart(afterTag)}"
                };
                WinRT_InterOp.InitializeWithWindow(picker, this);
                picker.FileTypeChoices.Add("HTML page", new List<string> { ".html" });
                var file = await picker.PickSaveFileAsync();
                if (file == null) return;

                string? beforeSvg = null, afterSvg = null;
                if (_isWebViewReady && PreviewBrowser?.CoreWebView2 != null)
                {
                    var json = await PreviewBrowser.CoreWebView2.ExecuteScriptAsync(
                        "JSON.stringify(window.getDiagramDiffSvgs ? window.getDiagramDiffSvgs() : {})");
                    var inner = JsonSerializer.Deserialize<string>(json);
                    if (!string.IsNullOrEmpty(inner))
                    {
                        using var doc = JsonDocument.Parse(inner);
                        if (doc.RootElement.TryGetProperty("before", out var b) && b.ValueKind == JsonValueKind.String) beforeSvg = b.GetString();
                        if (doc.RootElement.TryGetProperty("after", out var a) && a.ValueKind == JsonValueKind.String) afterSvg = a.GetString();
                    }
                }

                var html = DiagramDiffReportBuilder.Build(new DiagramDiffReportInput(
                    Path.GetFileName(_diagramHistoryFilePath) ?? stem,
                    DescribeDiagramHistorySide(beforeTag),
                    DescribeDiagramHistorySide(afterTag),
                    diff,
                    beforeSvg,
                    afterSvg,
                    DarkTheme: false,
                    GeneratedAt: DateTimeOffset.Now));
                await File.WriteAllTextAsync(file.Path, html, new UTF8Encoding(false));
                _logger.LogInformation($"Diagram diff exported to {file.Path}");
                ShowStatusNote("Diff exported", folderToOpen: Path.GetDirectoryName(file.Path));
            }
            catch (Exception ex)
            {
                _logger.LogError($"Diagram diff export failed: {ex.Message}", ex);
                ShowToast("The diff could not be exported");
            }
        }

        #region PR Summary (v1.7)

        /// <summary>PR Summary (default action): copies the PR Markdown of the selected Before / After.</summary>
        private void DiagramHistoryPrSummaryButton_Click(SplitButton sender, SplitButtonClickEventArgs args) => _ = CopyDiagramHistoryPrSummaryAsync();

        private void DiagramHistoryPrCopy_Click(object sender, RoutedEventArgs e) => _ = CopyDiagramHistoryPrSummaryAsync();

        /// <summary>
        /// A one-file PR report from the history's loaded Before / After texts (no git re-run), the
        /// same Markdown as <c>--diff-pr</c>. Null when no history is open.
        /// </summary>
        private async Task<PrDiffReport?> BuildDiagramHistoryPrReportAsync()
        {
            if (!_isDiagramHistoryOpen || _diagramHistoryLocation == null) return null;
            var ct = _diagramHistoryCts?.Token ?? CancellationToken.None;
            var beforeTag = SelectedComboTag(DiagramHistoryBeforeComboBox);
            var afterTag = SelectedComboTag(DiagramHistoryAfterComboBox) ?? DiagramHistoryWorking;
            var before = await GetDiagramHistoryTextAsync(beforeTag, ct);
            var after = await GetDiagramHistoryTextAsync(afterTag, ct);

            string? HashOf(string? tag) => _diagramHistoryCommits.FirstOrDefault(c => c.Hash == tag)?.Hash;
            var afterIsCommit = HashOf(afterTag) != null;
            return BuildSingleFilePrReport(
                _diagramHistoryLocation.RepositoryRoot,
                _diagramHistoryLocation.RelativePath,
                DescribeDiagramHistorySide(beforeTag),
                HashOf(beforeTag),
                afterIsCommit ? DescribeDiagramHistorySide(afterTag) : null,
                HashOf(afterTag),
                before == null ? null : NormalizeNewlines(before),
                after == null ? null : NormalizeNewlines(after));
        }

        private async Task CopyDiagramHistoryPrSummaryAsync()
        {
            try
            {
                var report = await BuildDiagramHistoryPrReportAsync();
                if (report == null) return;
                var markdown = PrDiffReportBuilder.BuildMarkdown(report);
                if (!await _clipboardService.CopyTextToClipboardAsync(markdown))
                {
                    ShowToast("The PR summary could not be copied");
                    return;
                }
                var changed = report.Totals.DiagramsChanged;
                ShowToast(changed == 0
                    ? "PR summary copied (no diagram changes)"
                    : $"PR summary copied ({changed} {(changed == 1 ? "diagram" : "diagrams")} changed)");
            }
            catch (Exception ex)
            {
                _logger.LogError($"PR summary failed: {ex.Message}", ex);
                ShowToast("The PR summary could not be created");
            }
        }

        /// <summary>
        /// Save Markdown + SVG…: pr-diagram-diff.md in a chosen folder, with the diff overlay's
        /// before / after SVGs of the selected diagram (window.getDiagramDiffSvgs) in diagrams/.
        /// </summary>
        private async void DiagramHistoryPrSave_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                var report = await BuildDiagramHistoryPrReportAsync();
                var pair = SelectedDiagramHistoryPair;
                if (report == null) return;

                var folder = await PickBatchFolderAsync("DiagramHistoryPrSummary");
                if (folder == null) return;

                var svgPaths = new Dictionary<string, string>(StringComparer.Ordinal);
                var file = report.Files.FirstOrDefault();
                if (file != null && pair != null && file.Diagrams.Any(d => d.Index == pair.Index)
                    && _isWebViewReady && PreviewBrowser?.CoreWebView2 != null)
                {
                    var json = await PreviewBrowser.CoreWebView2.ExecuteScriptAsync(
                        "JSON.stringify(window.getDiagramDiffSvgs ? window.getDiagramDiffSvgs() : {})");
                    var inner = JsonSerializer.Deserialize<string>(json);
                    if (!string.IsNullOrEmpty(inner))
                    {
                        using var doc = JsonDocument.Parse(inner);
                        foreach (var (name, side) in new[] { ("before", PrDiffSide.Before), ("after", PrDiffSide.After) })
                        {
                            if (!doc.RootElement.TryGetProperty(name, out var value) || value.ValueKind != JsonValueKind.String) continue;
                            var svg = value.GetString();
                            if (string.IsNullOrWhiteSpace(svg)) continue;
                            var relative = PrDiffReportBuilder.SvgFileName(file.Path, pair.Index, side);
                            var target = Path.Combine(folder, relative.Replace('/', Path.DirectorySeparatorChar));
                            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                            await File.WriteAllTextAsync(target, svg, new UTF8Encoding(false));
                            svgPaths[PrDiffReportBuilder.SvgKey(file.Path, pair.Index, side)] = relative;
                        }
                    }
                }

                var markdown = PrDiffReportBuilder.BuildMarkdown(report, new PrDiffReportOptions { SvgPaths = svgPaths.Count > 0 ? svgPaths : null });
                var markdownPath = Path.Combine(folder, PrDiffReportBuilder.MarkdownFileName);
                await File.WriteAllTextAsync(markdownPath, markdown, new UTF8Encoding(false));
                _logger.LogInformation($"PR summary saved to {markdownPath} ({svgPaths.Count} SVG)");
                ShowStatusNote("PR summary saved", folderToOpen: folder);
            }
            catch (Exception ex)
            {
                _logger.LogError($"PR summary save failed: {ex.Message}", ex);
                ShowToast("The PR summary could not be saved");
            }
        }

        #endregion

        private string DiffFileNamePart(string? tag) => tag switch
        {
            null => "none",
            DiagramHistoryWorking => "working",
            DiagramHistoryAfterDisk => "saved",
            _ => _diagramHistoryCommits.FirstOrDefault(c => c.Hash == tag)?.ShortHash ?? V210HistoryFileNamePart(tag)
        };

        private void DiagramHistoryClose_Click(object sender, RoutedEventArgs e)
        {
            CloseDiagramHistory();
        }

        /// <summary>Esc priority step 7 (after Presentation Mode, before Focus Mode).</summary>
        private bool TryExitDiagramHistoryOnEscape()
        {
            if (!_isDiagramHistoryOpen) return false;
            CloseDiagramHistory();
            return true;
        }

        /// <summary>Called on every tab activation: Diagram History belongs to the tab it was opened for.</summary>
        private void CloseDiagramHistoryForTabSwitch(Guid newActiveTabId)
        {
            if (!_isDiagramHistoryOpen || newActiveTabId == _diagramHistoryTabId) return;
            CloseDiagramHistory();
            ShowStatusNote("Diagram History closed (switched tabs)");
        }

        private async void CloseDiagramHistory()
        {
            if (!_isDiagramHistoryOpen) return;
            _isDiagramHistoryOpen = false;
            _diagramHistoryCts?.Cancel();
            _diagramHistoryCts = null;
            _diagramHistoryLiveTimer?.Stop();
            DiagramHistoryBar.Visibility = Visibility.Collapsed;
            DiagramHistoryRestoreConfirmFlyout.Hide();
            DiagramHistoryTimelineList.ItemsSource = null;
            _diagramHistoryTextCache.Clear();
            _diagramHistoryDiff = null;
            ClearDiagramDiffChanges();

            try
            {
                if (_isWebViewReady && PreviewBrowser?.CoreWebView2 != null)
                {
                    await PreviewBrowser.ExecuteScriptAsync("window.exitDiagramDiff && window.exitDiagramDiff()");
                }
            }
            catch (Exception ex)
            {
                _logger.LogDebug($"Diagram diff overlay not closed: {ex.Message}");
            }
        }

        private void CleanupDiagramHistory()
        {
            _diagramHistoryCts?.Cancel();
            if (_diagramHistoryLiveTimer != null)
            {
                _diagramHistoryLiveTimer.Stop();
                _diagramHistoryLiveTimer.Tick -= DiagramHistoryLiveTimer_Tick;
            }
        }

        /// <summary>True when the text holds at least one Mermaid diagram (Markdown fence or a .mmd body).</summary>
        private bool HasMermaidDiagrams(string text)
        {
            try
            {
                return MermaidElementLocator.EnumerateBlocks(text, IsMarkdownContent(_currentContentType)).Count > 0;
            }
            catch (Exception)
            {
                return false;
            }
        }

        #endregion
    }
}
