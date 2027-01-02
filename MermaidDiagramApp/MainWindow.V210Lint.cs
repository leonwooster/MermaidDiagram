// MainWindow.V210Lint.cs
// Partial class for MainWindow containing the v2.1 Architecture Linter & Layout Health UI (spec §4.8): the Insights Dock
// Problems tab (health header, category meters, metrics, severity / scope filters, Fix preview, Fix all safe, config
// flyout), the status-bar health chip, Tools > Linter, Shift+F7 and the preview lint hotspots (window.setLintOverlays,
// toggle View > Show Lint Hotspots = Lint.ShowHotspots). Lint runs on the thread pool 400 ms after typing stops and
// stale results are dropped by version. Fixes are one undoable edit: a BeforeAutoFix local version is captured first,
// then TryApplySourceEdit (one TextControlBox undo step) and RecordSourceEditInJournal (preview Ctrl+Z / Ctrl+Y).
// The F7 syntax checker (SyntaxIssuesDialog) is unchanged.

using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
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
using MermaidDiagramApp.Models;
using MermaidDiagramApp.Services;
using MermaidDiagramApp.Services.Logging;
using MermaidDiagramApp.ViewModels;

namespace MermaidDiagramApp
{
    public sealed partial class MainWindow
    {
        private static readonly TimeSpan LintDebounceDelay = TimeSpan.FromMilliseconds(400);
        private const int LintOverlayCap = 500;

        private LintEngine? _lintEngine;
        private DispatcherTimer? _lintDebounceTimer;
        private readonly ObservableCollection<LintProblemItem> _lintProblemItems = new();
        private readonly List<LintProblemItem> _lintAllItems = new();
        private int _lintVersion;
        private bool _showLintHotspots = true;
        private LintSnapshot? _lintSnapshot;
        private IReadOnlyList<LintDocumentResult>? _lintWorkspaceResults;
        private LintFixPlan? _pendingLintFix;
        private readonly Dictionary<string, LintConfigLoadResult> _lintConfigCache = new(StringComparer.OrdinalIgnoreCase);

        /// <summary>One lint run of the active document: the text it saw, its blocks, results and config.</summary>
        private sealed record LintSnapshot(int Version, string? FullPath, string RelativePath, string Text, bool IsMarkdown,
            IReadOnlyList<DiagramBlock> Blocks, LintDocumentResult Result, LintEffectiveConfig Config, string? ConfigPath, string DocId);

        private LintEngine Linter => _lintEngine ??= ResolveAppService<LintEngine>() ?? new LintEngine();

        /// <summary>From InitializeInsightsDock.</summary>
        private void InitializeV210Lint()
        {
            LintProblemsList.ItemsSource = _lintProblemItems;
            _showLintHotspots = InsightsSettings.LoadShowHotspots();
            LintHotspotsToggleMenuItem.IsChecked = _showLintHotspots;
            _lintDebounceTimer = new DispatcherTimer { Interval = LintDebounceDelay };
            _lintDebounceTimer.Tick += LintDebounceTimer_Tick;
            LintSeverityFilterCombo.SelectedIndex = 0;
            LintScopeCombo.SelectedIndex = 1;
            CodeEditor.TextChanged += Lint_EditorTextChanged;
            ScheduleLint();
        }

        private void Lint_EditorTextChanged(TextControlBoxNS.TextControlBox sender) => ScheduleLint();

        /// <summary>Re-lints the active document 400 ms after the last call (typing, tab switch, wiki pull, restore).</summary>
        internal void ScheduleLint()
        {
            if (_lintDebounceTimer == null) return;
            _lintDebounceTimer.Stop();
            _lintDebounceTimer.Start();
        }

        private void LintDebounceTimer_Tick(object? sender, object e)
        {
            _lintDebounceTimer?.Stop();
            _ = RunLintAsync();
        }

        /// <summary>Called after each renderComplete: re-lint when the text changed since the last run, else re-post overlays.</summary>
        private void OnRenderCompleteForLint()
        {
            try
            {
                var snapshot = _lintSnapshot;
                if (snapshot == null || !string.Equals(snapshot.Text, GetEditorText(), StringComparison.Ordinal)
                    || !string.Equals(snapshot.DocId, ActiveLintDocId(), StringComparison.Ordinal))
                {
                    ScheduleLint();
                }
                else
                {
                    _ = PushLintOverlaysAsync(snapshot);
                }
            }
            catch (Exception ex)
            {
                _logger.LogDebug($"Lint after render skipped: {ex.Message}");
            }
        }

        private string ActiveLintDocId() => _tabService.ActiveTab?.Id.ToString("N") ?? string.Empty;

        /// <summary>Workspace-relative "/" path of the active document (file name outside the workspace, "untitled" when unsaved).</summary>
        private string ActiveLintRelativePath(bool isMarkdown)
        {
            var path = _currentFilePath;
            if (string.IsNullOrEmpty(path)) return isMarkdown ? "untitled.md" : "untitled.mmd";
            var root = _workspaceRoot;
            try
            {
                if (!string.IsNullOrEmpty(root) && CrossFileLinkResolverService.IsInsideRoot(path, root, CrossFileLinkResolver.PathComparison))
                {
                    return Path.GetRelativePath(root, path).Replace('\\', '/');
                }
            }
            catch (Exception)
            {
                // fall through to the file name
            }
            return Path.GetFileName(path);
        }

        /// <summary>The effective config for a document folder (.mermaidlint.json lookup, cached per config file).</summary>
        private (LintEffectiveConfig Config, string? Path) LintConfigFor(string? fullPath)
        {
            try
            {
                var folder = string.IsNullOrEmpty(fullPath) ? _workspaceRoot : Path.GetDirectoryName(fullPath);
                if (string.IsNullOrEmpty(folder)) return (LintEffectiveConfig.Default, null);
                var configPath = LintConfigLoader.FindConfigFile(folder, _workspaceRoot);
                if (configPath == null) return (LintEffectiveConfig.Default, null);
                LintConfigLoadResult result;
                lock (_lintConfigCache)
                {
                    if (!_lintConfigCache.TryGetValue(configPath, out result!))
                    {
                        result = LintConfigLoader.LoadFile(configPath);
                        _lintConfigCache[configPath] = result;
                    }
                }
                return (result.Config, configPath);
            }
            catch (Exception ex)
            {
                _logger.LogDebug($"Lint config lookup failed: {ex.Message}");
                return (LintEffectiveConfig.Default, null);
            }
        }

        /// <summary>Shift+F7 / Tools > Linter > Lint &amp; Health / palette Tools.LintDiagram.</summary>
        private void RunLintAndShowProblems()
        {
            lock (_lintConfigCache) _lintConfigCache.Clear();
            ShowInsightsTab("Problems");
            _ = RunLintAsync();
        }

        private async Task RunLintAsync()
        {
            try
            {
                var version = ++_lintVersion;
                var text = GetEditorText();
                var fullPath = string.IsNullOrEmpty(_currentFilePath) ? null : _currentFilePath;
                var isMarkdown = IsMarkdownContent(_currentContentType)
                    || (fullPath != null && MermaidFileKinds.IsMarkdownPath(fullPath));
                var relativePath = ActiveLintRelativePath(isMarkdown);
                var docId = ActiveLintDocId();
                var (config, configPath) = LintConfigFor(fullPath);
                var engine = Linter;

                var snapshot = await Task.Run(() =>
                {
                    var result = engine.LintDocument(relativePath, text, isMarkdown, config);
                    var blocks = MermaidElementLocator.EnumerateBlocks(text, isMarkdown);
                    return new LintSnapshot(version, fullPath, relativePath, text, isMarkdown, blocks, result, config, configPath, docId);
                });
                if (version != _lintVersion || _isClosed) return; // a newer run superseded this one
                _lintSnapshot = snapshot;
                ApplyLintSnapshot(snapshot);
                await PushLintOverlaysAsync(snapshot);
            }
            catch (Exception ex)
            {
                _logger.LogWarning($"Lint failed: {ex.Message}");
            }
        }

        /// <summary>Tools > Linter > Lint Workspace / palette Tools.LintWorkspace: lints every document of the link graph.</summary>
        private async Task LintWorkspaceAsync()
        {
            ShowInsightsTab("Problems");
            LintScopeCombo.SelectedIndex = 2;
            var root = _workspaceRoot;
            if (string.IsNullOrEmpty(root))
            {
                ShowLintInfo(InfoBarSeverity.Informational, "Open a folder first", "Workspace lint needs an open folder.");
                return;
            }

            try
            {
                var graph = await BuildWorkspaceGraphAsync(showProgress: false);
                if (graph == null) return;
                var engine = Linter;
                var results = await Task.Run(() => engine.LintWorkspace(graph,
                    rel => ReadTextOrNull(Path.Combine(root, rel.Replace('/', Path.DirectorySeparatorChar))),
                    rel => LintConfigFor(Path.Combine(root, rel.Replace('/', Path.DirectorySeparatorChar))).Config));
                _lintWorkspaceResults = results;
                RebuildLintItems();
                var issues = results.Sum(r => r.Diagrams.Sum(d => d.Issues.Count));
                ShowLintInfo(InfoBarSeverity.Informational, "Workspace linted",
                    $"{results.Count} documents, {issues} problems.");
            }
            catch (Exception ex)
            {
                _logger.LogWarning($"Workspace lint failed: {ex.Message}");
                ShowLintInfo(InfoBarSeverity.Error, "Workspace lint failed", ex.Message);
            }
        }

        private static string? ReadTextOrNull(string fullPath)
        {
            try
            {
                var info = new FileInfo(fullPath);
                if (!info.Exists || info.Length > WorkspaceLinkGraphService.MaxFileBytes) return null;
                return File.ReadAllText(fullPath);
            }
            catch (Exception)
            {
                return null;
            }
        }

        /// <summary>Health header, meters, status chip and the problem list for the active document.</summary>
        private void ApplyLintSnapshot(LintSnapshot snapshot)
        {
            var diagram = CaretLintDiagram(snapshot);
            var scopeIsDiagram = LintScopeCombo.SelectedIndex == 0;
            var health = scopeIsDiagram && diagram != null ? diagram.Health : snapshot.Result.Health;
            var metrics = diagram?.Metrics ?? snapshot.Result.Diagrams.FirstOrDefault(d => d.Health != null)?.Metrics;

            if (health != null)
            {
                LintHealthGradeText.Text = health.Grade.ToString();
                LintHealthGradeText.Foreground = GradeBrush(health.Grade);
                LintHealthWordsText.Text = V210Display.GradeWords(health.Grade);
                LintHealthScoreText.Text = V210Display.HealthScoreText(health);
                Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(LintHealthGradeText, V210Display.HealthAccessibleText(health));
                ApplyCategoryMeter(LintStructureBar, health, LintCategory.Structure);
                ApplyCategoryMeter(LintComplexityBar, health, LintCategory.Complexity);
                ApplyCategoryMeter(LintReadabilityBar, health, LintCategory.Readability);
                LintMetricsText.Text = V210Display.MetricsText(metrics);
                LintHealthStatusText.Text = V210Display.HealthChipText(snapshot.Result.Health ?? health);
                Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(LintHealthStatusButton, V210Display.HealthAccessibleText(snapshot.Result.Health ?? health));
                ToolTipService.SetToolTip(LintHealthStatusButton, string.Join("\n", health.Categories.Select(V210Display.CategoryMeterName)));
                LintHealthStatusButton.Visibility = Visibility.Visible;
            }
            else
            {
                LintHealthGradeText.Text = "–";
                LintHealthGradeText.ClearValue(TextBlock.ForegroundProperty);
                LintHealthWordsText.Text = V210Display.GradeWords(' ');
                LintHealthScoreText.Text = V210Display.HealthScoreText(null);
                LintMetricsText.Text = string.Empty;
                LintHealthStatusButton.Visibility = Visibility.Collapsed;
            }

            RebuildLintItems();
            UpdateLintConfigFlyout();
        }

        private Microsoft.UI.Xaml.Media.Brush GradeBrush(char grade)
        {
            var key = grade switch
            {
                'A' or 'B' => "SystemFillColorSuccessBrush",
                'C' or 'D' => "SystemFillColorCautionBrush",
                _ => "SystemFillColorCriticalBrush",
            };
            return Application.Current.Resources.TryGetValue(key, out var brush) && brush is Microsoft.UI.Xaml.Media.Brush b
                ? b
                : (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources["TextFillColorPrimaryBrush"];
        }

        private static void ApplyCategoryMeter(ProgressBar bar, LintHealth health, LintCategory category)
        {
            var score = health.Categories.FirstOrDefault(c => c.Category == category);
            if (score == null) return;
            bar.Maximum = System.Math.Max(1, score.Weight);
            bar.Value = System.Math.Max(0, score.Weight - score.Deduction);
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(bar, V210Display.CategoryMeterName(score));
        }

        /// <summary>The analyzed diagram containing the caret (else the first one).</summary>
        private LintDiagramResult? CaretLintDiagram(LintSnapshot snapshot)
        {
            if (snapshot.Result.Diagrams.Count == 0) return null;
            var caret = GetCaretLine();
            foreach (var block in snapshot.Blocks)
            {
                var start = block.FenceLine > 0 ? block.FenceLine : block.ContentStartLine;
                var end = block.CloseFenceLine ?? block.ContentEndLine;
                if (caret >= start && caret <= end)
                {
                    return snapshot.Result.Diagrams.FirstOrDefault(d => d.DiagramIndex == block.Index + 1);
                }
            }
            return snapshot.Result.Diagrams[0];
        }

        /// <summary>Rebuilds the visible list from the current scope + severity filter.</summary>
        private void RebuildLintItems()
        {
            _lintAllItems.Clear();
            var snapshot = _lintSnapshot;
            var scope = LintScopeCombo.SelectedIndex;
            if (scope == 2 && _lintWorkspaceResults != null && !string.IsNullOrEmpty(_workspaceRoot))
            {
                foreach (var doc in _lintWorkspaceResults)
                {
                    var full = Path.Combine(_workspaceRoot, doc.RelativePath.Replace('/', Path.DirectorySeparatorChar));
                    foreach (var issue in doc.Diagrams.SelectMany(d => d.Issues)) _lintAllItems.Add(new LintProblemItem(issue, full));
                    AddConfigDiagnostics(doc.ConfigDiagnostics, null);
                }
            }
            else if (snapshot != null)
            {
                IEnumerable<LintDiagramResult> diagrams = snapshot.Result.Diagrams;
                if (scope == 0)
                {
                    var caret = CaretLintDiagram(snapshot);
                    diagrams = caret == null ? Array.Empty<LintDiagramResult>() : new[] { caret };
                }
                foreach (var issue in diagrams.SelectMany(d => d.Issues)) _lintAllItems.Add(new LintProblemItem(issue));
                AddConfigDiagnostics(snapshot.Config.Diagnostics, snapshot.ConfigPath);
            }

            ApplyLintFilter();
        }

        private void AddConfigDiagnostics(IReadOnlyList<LintConfigDiagnostic> diagnostics, string? configPath)
        {
            foreach (var d in diagnostics)
            {
                var issue = new LintIssue(d.Code, "config", LintCategory.Structure, d.Severity, d.Message,
                    d.Path ?? LintConfigLoader.FileName, 0, System.Math.Max(1, d.Line), d.Column,
                    Array.Empty<LintElementRef>(), Array.Empty<string>(), d.Code + ":" + d.JsonPointer);
                var path = d.Path ?? configPath;
                if (_lintAllItems.Any(i => i.RuleId == issue.RuleId && i.Issue.Fingerprint == issue.Fingerprint)) continue;
                _lintAllItems.Add(new LintProblemItem(issue, path));
            }
        }

        private void ApplyLintFilter()
        {
            var filter = LintSeverityFilterCombo.SelectedIndex switch
            {
                1 => LintSeverity.Error,
                2 => LintSeverity.Warn,
                3 => LintSeverity.Info,
                _ => LintSeverity.Off,
            };
            _lintProblemItems.Clear();
            foreach (var item in _lintAllItems
                .Where(i => filter == LintSeverity.Off || i.Severity == filter)
                .OrderByDescending(i => i.Severity).ThenBy(i => i.FullPath ?? string.Empty, StringComparer.OrdinalIgnoreCase)
                .ThenBy(i => i.Line).ThenBy(i => i.RuleId, StringComparer.Ordinal))
            {
                _lintProblemItems.Add(item);
            }

            SetInsightsTabCount("Problems", _lintAllItems.Count);
            UpdateLintEmptyState();
            UpdateLintFixAllMenu();
        }

        private void UpdateLintEmptyState()
        {
            var snapshot = _lintSnapshot;
            var empty = _lintProblemItems.Count == 0;
            LintProblemsEmptyPanel.Visibility = empty ? Visibility.Visible : Visibility.Collapsed;
            LintEmptyOpenConfigButton.Visibility = Visibility.Collapsed;
            if (!empty) return;

            if (snapshot != null && snapshot.Config.HasErrors)
            {
                LintProblemsEmptyText.Text = "Config has errors: defaults are used.";
                LintEmptyOpenConfigButton.Visibility = Visibility.Visible;
            }
            else if (snapshot == null || snapshot.Result.Diagrams.Count == 0)
            {
                LintProblemsEmptyText.Text = "No diagrams to analyze in this document.";
            }
            else if (snapshot.Result.Health == null)
            {
                LintProblemsEmptyText.Text = "This diagram type isn't analyzed (supported: flowchart, sequence, class, ER, state).";
            }
            else
            {
                var h = snapshot.Result.Health;
                LintProblemsEmptyText.Text = "✔ No problems found. Health " + h.Grade + " (" + h.Score + ").";
            }
        }

        private void UpdateLintFixAllMenu()
        {
            LintFixAllFlyout.Items.Clear();
            var snapshot = _lintSnapshot;
            if (snapshot == null) return;
            var counts = snapshot.Result.Diagrams
                .SelectMany(d => d.Issues)
                .SelectMany(i => i.FixIds ?? Array.Empty<string>())
                .GroupBy(f => f, StringComparer.Ordinal)
                .OrderBy(g => g.Key, StringComparer.Ordinal);
            foreach (var group in counts)
            {
                var safe = LintAutoFixService.IsSafe(group.Key);
                var item = new MenuFlyoutItem
                {
                    Text = LintAutoFixService.TitleOf(group.Key) + " (" + group.Count() + ")" + (safe ? string.Empty : " – preview"),
                    Tag = group.Key,
                };
                Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(item, item.Text);
                item.Click += LintFixAllFlyoutItem_Click;
                LintFixAllFlyout.Items.Add(item);
            }
            LintFixAllButton.IsEnabled = LintFixAllFlyout.Items.Count > 0;
            LintFixAllMenuItem.IsEnabled = LintFixAllButton.IsEnabled;
        }

        private void LintSeverityFilterCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (!_isWindowInitialized) return;
            ApplyLintFilter();
        }

        private void LintScopeCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (!_isWindowInitialized) return;
            if (LintScopeCombo.SelectedIndex == 2 && _lintWorkspaceResults == null)
            {
                _ = LintWorkspaceAsync();
                return;
            }
            if (_lintSnapshot != null) ApplyLintSnapshot(_lintSnapshot);
        }

        private void LintRun_Click(object sender, RoutedEventArgs e)
        {
            if (LintScopeCombo.SelectedIndex == 2) _ = LintWorkspaceAsync();
            else RunLintAndShowProblems();
        }

        private void LintWorkspace_Click(object sender, RoutedEventArgs e) => _ = LintWorkspaceAsync();

        private void LintHealthStatusButton_Click(object sender, RoutedEventArgs e) => ShowInsightsTab("Problems");

        private async void LintProblemsList_ItemClick(object sender, ItemClickEventArgs e)
        {
            if (e.ClickedItem is not LintProblemItem item) return;
            try
            {
                if (item.FullPath != null && !string.Equals(item.FullPath, _currentFilePath, StringComparison.OrdinalIgnoreCase))
                {
                    await OpenWorkspaceFileAsync(item.FullPath, item.Line);
                }
                else
                {
                    RevealAndHighlightEditorLine(item.Line);
                }

                if (item.DiagramIndex > 0 && !string.IsNullOrEmpty(item.ElementKey))
                {
                    await ExecuteRendererScriptAsync("window.focusLintHotspot && window.focusLintHotspot("
                        + (item.DiagramIndex - 1) + "," + JsonSerializer.Serialize(item.ElementKey) + ")");
                }
            }
            catch (Exception ex)
            {
                _logger.LogDebug($"Problem navigation failed: {ex.Message}");
            }
        }

        /// <summary>Renderer lintHotspotClick: selects the matching Problems row and moves the caret to its line.</summary>
        private void OnLintHotspotClick(LintHotspotClickMessage message)
        {
            // The page posts diagramIndex 1-based, like LintIssue.DiagramIndex (V210WebMessages rejects values below 1).
            if (!string.Equals(message.DocId, ActiveLintDocId(), StringComparison.OrdinalIgnoreCase)) return;
            var match = _lintProblemItems.FirstOrDefault(i => i.FullPath == null && i.DiagramIndex == message.DiagramIndex
                    && i.RuleId == message.RuleId && i.Issue.Elements.Any(el => el.Key == message.Key))
                ?? _lintProblemItems.FirstOrDefault(i => i.FullPath == null && i.DiagramIndex == message.DiagramIndex
                    && i.Issue.Elements.Any(el => el.Key == message.Key));
            if (match == null) return;
            ShowInsightsTab("Problems");
            LintProblemsList.SelectedItem = match;
            LintProblemsList.ScrollIntoView(match);
            RevealAndHighlightEditorLine(match.Line);
        }

        #region Hotspots

        private void LintHotspotsToggleMenuItem_Click(object sender, RoutedEventArgs e)
        {
            _showLintHotspots = LintHotspotsToggleMenuItem.IsChecked;
            InsightsSettings.SaveShowHotspots(_showLintHotspots);
            if (!_showLintHotspots) _ = ExecuteRendererScriptAsync("window.clearLintOverlays && window.clearLintOverlays()");
            else if (_lintSnapshot != null) _ = PushLintOverlaysAsync(_lintSnapshot);
        }

        private async Task PushLintOverlaysAsync(LintSnapshot snapshot)
        {
            if (!_showLintHotspots)
            {
                await ExecuteRendererScriptAsync("window.clearLintOverlays && window.clearLintOverlays()");
                return;
            }
            var json = BuildLintOverlayJson(snapshot.DocId, _renderTracker.LatestRenderId, snapshot.Result);
            await ExecuteRendererScriptAsync("window.setLintOverlays && window.setLintOverlays(" + json + ")");
        }

        /// <summary>
        /// Spec §8.3 payload: <c>{docId, renderId, diagrams:[{diagramIndex (0-based), items:[{key, severity, ruleId, count, tooltip, cycle}]}]}</c>.
        /// Issues are grouped per element key (worst severity wins); capped at 500 items.
        /// </summary>
        internal static string BuildLintOverlayJson(string docId, long renderId, LintDocumentResult result)
        {
            using var stream = new MemoryStream();
            using (var w = new Utf8JsonWriter(stream))
            {
                w.WriteStartObject();
                w.WriteString("docId", docId);
                w.WriteNumber("renderId", renderId);
                w.WriteStartArray("diagrams");
                var total = 0;
                foreach (var diagram in result.Diagrams)
                {
                    var groups = diagram.Issues
                        .Where(i => i.Severity != LintSeverity.Off)
                        .SelectMany(i => (i.Elements ?? Array.Empty<LintElementRef>()).Select(el => (Key: el.Key, Issue: i)))
                        .GroupBy(x => x.Key, StringComparer.Ordinal)
                        .OrderBy(g => g.Key, StringComparer.Ordinal)
                        .ToList();
                    if (groups.Count == 0) continue;
                    w.WriteStartObject();
                    w.WriteNumber("diagramIndex", diagram.DiagramIndex - 1);
                    w.WriteStartArray("items");
                    foreach (var g in groups)
                    {
                        if (total >= LintOverlayCap) break;
                        total++;
                        var worst = g.OrderByDescending(x => x.Issue.Severity).First().Issue;
                        w.WriteStartObject();
                        w.WriteString("key", g.Key);
                        w.WriteString("severity", worst.Severity switch { LintSeverity.Error => "error", LintSeverity.Warn => "warn", _ => "info" });
                        w.WriteString("ruleId", worst.RuleId);
                        w.WriteNumber("count", g.Count());
                        var tooltip = string.Join("\n", g.Select(x => x.Issue.RuleId + ": " + x.Issue.Message).Distinct().Take(5));
                        w.WriteString("tooltip", tooltip.Length > 600 ? tooltip.Substring(0, 600) + "…" : tooltip);
                        w.WriteBoolean("cycle", g.Any(x => x.Issue.RuleId == "ARCH001"));
                        w.WriteEndObject();
                    }
                    w.WriteEndArray();
                    w.WriteEndObject();
                }
                w.WriteEndArray();
                w.WriteEndObject();
            }
            return Encoding.UTF8.GetString(stream.ToArray());
        }

        /// <summary>Runs a renderer call when the preview is ready (errors are logged at debug level).</summary>
        private async Task<string?> ExecuteRendererScriptAsync(string script)
        {
            try
            {
                if (!_isWebViewReady || PreviewBrowser?.CoreWebView2 == null) return null;
                return await PreviewBrowser.ExecuteScriptAsync(script);
            }
            catch (Exception ex)
            {
                _logger.LogDebug($"Renderer call failed: {ex.Message}");
                return null;
            }
        }

        #endregion

        #region Fixes

        private void LintProblemFix_Click(object sender, RoutedEventArgs e)
        {
            if ((sender as FrameworkElement)?.DataContext is not LintProblemItem item) return;
            var fixId = item.Issue.FixIds?.FirstOrDefault();
            if (fixId == null) return;
            if (item.FullPath != null && !string.Equals(item.FullPath, _currentFilePath, StringComparison.OrdinalIgnoreCase))
            {
                ShowLintInfo(InfoBarSeverity.Informational, "Open the document first", "Fixes apply to the active document.");
                return;
            }
            PreviewLintFix(fixId, item.DiagramIndex, sender as FrameworkElement);
        }

        private void LintFixAllFlyoutItem_Click(object sender, RoutedEventArgs e)
        {
            if ((sender as FrameworkElement)?.Tag is not string fixId) return;
            var snapshot = _lintSnapshot;
            var diagram = snapshot?.Result.Diagrams.FirstOrDefault(d => d.Issues.Any(i => i.FixIds?.Contains(fixId) == true));
            if (diagram == null) return;
            PreviewLintFix(fixId, diagram.DiagramIndex, LintFixAllButton);
        }

        /// <summary>Plans one fix for one diagram and shows the Fix preview flyout (unified diff).</summary>
        private void PreviewLintFix(string fixId, int diagramIndex, FrameworkElement? anchor)
        {
            var snapshot = _lintSnapshot;
            if (snapshot == null) return;
            var diagram = snapshot.Result.Diagrams.FirstOrDefault(d => d.DiagramIndex == diagramIndex);
            var block = snapshot.Blocks.FirstOrDefault(b => b.Index == diagramIndex - 1);
            if (diagram == null || block == null) return;
            var lines = MarkdownFenceScanner.SplitLines(snapshot.Text);
            if (!LintAutoFixService.TryPlan(lines, block, diagram, fixId, snapshot.Config, out var plan, out var error) || plan == null)
            {
                ShowLintInfo(InfoBarSeverity.Warning, "Fix not available", error ?? "This fix can't be applied here.");
                return;
            }
            ShowLintFixPreview(plan, anchor);
        }

        private void ShowLintFixPreview(LintFixPlan plan, FrameworkElement? anchor)
        {
            _pendingLintFix = plan;
            LintFixPreviewTitleText.Text = plan.Title + (plan.IsSafe ? string.Empty : " (review the preview: ids change)");
            LintFixPreviewText.Text = plan.PreviewUnifiedDiff;
            LintFixPreviewFlyout.ShowAt(anchor ?? (FrameworkElement)LintProblemsList);
        }

        /// <summary>"Fix all safe" (button, Tools > Linter, palette Tools.LintFixAll): one composed edit for every safe fix.</summary>
        private void LintFixAllButton_Click(object sender, object e) => PlanAllSafeLintFixes();

        private void PlanAllSafeLintFixes()
        {
            var snapshot = _lintSnapshot;
            if (snapshot == null || snapshot.Result.Diagrams.Count == 0)
            {
                ShowInsightsTab("Problems");
                ShowLintInfo(InfoBarSeverity.Informational, "Nothing to fix", "Run the linter on a document with diagrams first.");
                return;
            }
            var lines = MarkdownFenceScanner.SplitLines(snapshot.Text);
            if (!LintAutoFixService.TryPlanAllSafe(lines, snapshot.Blocks, snapshot.Result.Diagrams, snapshot.Config, out var plan, out var error) || plan == null)
            {
                ShowInsightsTab("Problems");
                ShowLintInfo(InfoBarSeverity.Informational, "Nothing to fix", error ?? "No safe fixes are available.");
                return;
            }
            ShowInsightsTab("Problems");
            ShowLintFixPreview(plan, LintFixAllButton);
        }

        private void LintFixApply_Click(object sender, RoutedEventArgs e)
        {
            LintFixPreviewFlyout.Hide();
            var plan = _pendingLintFix;
            _pendingLintFix = null;
            if (plan != null) ApplyLintFixPlan(plan);
        }

        private void LintFixCancel_Click(object sender, RoutedEventArgs e)
        {
            _pendingLintFix = null;
            LintFixPreviewFlyout.Hide();
        }

        /// <summary>
        /// Applies a planned fix as ONE undoable edit: BeforeAutoFix local version first, then TryApplySourceEdit
        /// (stale documents are refused) and RecordSourceEditInJournal so the preview's Ctrl+Z / Ctrl+Y work too.
        /// </summary>
        private void ApplyLintFixPlan(LintFixPlan plan)
        {
            try
            {
                var linesBefore = CodeEditor.Lines.ToList();
                if (!string.IsNullOrEmpty(_currentFilePath))
                {
                    CaptureLocalVersion(_currentFilePath, GetEditorText(), LocalVersionReason.BeforeAutoFix, plan.Title);
                }
                if (!TryApplySourceEdit(plan.Edit, out var error))
                {
                    ShowLintInfo(InfoBarSeverity.Warning, "The diagram changed; re-run the linter", error ?? string.Empty);
                    return;
                }
                RecordSourceEditInJournal(plan.Edit, linesBefore);
                var count = plan.ResolvedIssueFingerprints.Count;
                ShowLintInfo(InfoBarSeverity.Success,
                    count == 1 ? "Applied 1 fix" : $"Applied {count} fixes",
                    "Undo (Ctrl+Z)");
                _logger.LogInformation($"Lint fix applied: {plan.FixId}");
                ScheduleLint();
            }
            catch (Exception ex)
            {
                _logger.LogWarning($"Lint fix failed: {ex.Message}");
                ShowLintInfo(InfoBarSeverity.Error, "Fix failed", ex.Message);
            }
        }

        private void ShowLintInfo(InfoBarSeverity severity, string title, string message)
        {
            LintFixInfoBar.Severity = severity;
            LintFixInfoBar.Title = title;
            LintFixInfoBar.Message = message;
            LintFixInfoBar.IsOpen = true;
        }

        #endregion

        #region Config

        /// <summary>Tools > Linter > Create .mermaidlint.json: writes the recommended config into the workspace root (or the file's folder).</summary>
        private async void LintCreateConfig_Click(object sender, RoutedEventArgs e) => await CreateLintConfigAsync();

        private async Task CreateLintConfigAsync()
        {
            ShowInsightsTab("Problems");
            var folder = !string.IsNullOrEmpty(_workspaceRoot) ? _workspaceRoot
                : !string.IsNullOrEmpty(_currentFilePath) ? Path.GetDirectoryName(_currentFilePath) : null;
            if (string.IsNullOrEmpty(folder))
            {
                ShowLintInfo(InfoBarSeverity.Informational, "Open a folder or save the file first",
                    ".mermaidlint.json is created in the workspace root or next to the document.");
                return;
            }

            var path = Path.Combine(folder, LintConfigLoader.FileName);
            try
            {
                if (File.Exists(path))
                {
                    ShowLintInfo(InfoBarSeverity.Informational, "A config already exists", path);
                    await OpenWorkspaceFileAsync(path, null);
                    return;
                }
                await Task.Run(() =>
                {
                    WriteTextAtomic(path, LintConfigLoader.GenerateDefault(LintPreset.Recommended));
                    var schema = Path.Combine(folder, LintConfigLoader.SchemaFileName);
                    if (!File.Exists(schema)) WriteTextAtomic(schema, LintConfigLoader.GenerateSchema());
                });
                lock (_lintConfigCache) _lintConfigCache.Clear();
                ShowLintInfo(InfoBarSeverity.Success, "Created .mermaidlint.json", path);
                UpdateLintConfigFlyout();
                ScheduleLint();
            }
            catch (Exception ex)
            {
                _logger.LogWarning($"Lint config not created: {ex.Message}");
                ShowLintInfo(InfoBarSeverity.Error, "Couldn't create .mermaidlint.json", ex.Message);
            }
        }

        private static void WriteTextAtomic(string path, string text)
        {
            var temp = path + ".tmp-" + Guid.NewGuid().ToString("N").Substring(0, 8);
            File.WriteAllText(temp, text, new UTF8Encoding(false));
            File.Move(temp, path, overwrite: true);
        }

        private async void LintOpenConfig_Click(object sender, RoutedEventArgs e)
        {
            var path = _lintSnapshot?.ConfigPath ?? LintConfigFor(_currentFilePath).Path;
            LintConfigFlyout.Hide();
            if (path == null)
            {
                await CreateLintConfigAsync();
                return;
            }
            await OpenWorkspaceFileAsync(path, null);
        }

        private void UpdateLintConfigFlyout()
        {
            var path = LintConfigFor(_currentFilePath).Path;
            LintConfigPathText.Text = path == null ? "No .mermaidlint.json found: the recommended preset is used." : "Config: " + path;
            LintOpenConfigButton.IsEnabled = path != null;
        }

        #endregion
    }
}
