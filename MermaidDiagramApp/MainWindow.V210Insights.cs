// MainWindow.V210Insights.cs
// Partial class for MainWindow containing the v2.1 Insights Dock (spec §7.2): a collapsible bottom panel in the preview
// column (rows 2–3 of the preview grid, never an overlay on the WebView2) with the Problems (MainWindow.V210Lint.cs),
// Links (MainWindow.V210Workspace.cs) and Changes (MainWindow.V210History.cs) tabs. Ctrl+Shift+Q / View > Insights Dock
// toggle it; Esc closes it while it has focus (after walkthrough, presentation and diff in the Escape chain).
// Open state, height and tab persist through InsightsSettingsService (key/value store, not session.json: C27).
// Also hosts TryHandleV210Key (Shift+F7 lint, Alt+F7 workspace links, Ctrl+Shift+Q dock).

using System;
using System.Globalization;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using MermaidDiagramApp.Services;
using MermaidDiagramApp.Services.Logging;

namespace MermaidDiagramApp
{
    public sealed partial class MainWindow
    {
        private InsightsSettingsService? _insightsSettings;
        private bool _isInsightsDockOpen;
        private bool _isInsightsDockPinned;
        private bool _isSelectingInsightsTab;
        private string _insightsTab = InsightsSettingsService.DefaultTab;
        private double _insightsDockHeight = InsightsSettingsService.DefaultDockHeight;
        private double _insightsDragStartHeight;

        /// <summary>Shared dock / lint / history settings (History.DiffMode, History.LocalVersionsEnabled are read by V210History).</summary>
        internal InsightsSettingsService InsightsSettings =>
            _insightsSettings ??= ResolveAppService<InsightsSettingsService>() ?? new InsightsSettingsService();

        /// <summary>True while the dock is open (even when Focus / Presentation / Walkthrough mode hides it).</summary>
        internal bool IsInsightsDockOpen => _isInsightsDockOpen;

        private bool IsInsightsDockVisible => _isInsightsDockOpen && !_focusMode.IsActive && !_presentation.IsActive && !_walkthrough.IsActive;

        /// <summary>Restores dock state and wires the lint / workspace parts (from MainWindow_Loaded).</summary>
        private void InitializeInsightsDock()
        {
            try
            {
                var settings = InsightsSettings;
                _insightsDockHeight = settings.LoadDockHeight();
                _insightsTab = settings.LoadTab();
                _isInsightsDockOpen = settings.LoadDockOpen();

                InitializeV210Lint();
                InitializeV210Workspace();
                DiffChangesFilterCombo.SelectedIndex = 0;

                SelectInsightsTab(_insightsTab);
                ApplyInsightsDockLayout();
            }
            catch (Exception ex)
            {
                _logger.LogWarning($"Insights Dock not initialized: {ex.Message}");
            }
        }

        /// <summary>Toggles the dock (Ctrl+Shift+Q, View > Insights Dock, palette View.InsightsDock).</summary>
        private void ToggleInsightsDock()
        {
            SetInsightsDockOpen(!_isInsightsDockOpen);
            if (_isInsightsDockOpen) OnInsightsTabShown(_insightsTab);
        }

        private void SetInsightsDockOpen(bool open)
        {
            _isInsightsDockOpen = open;
            InsightsSettings.SaveDockOpen(open);
            ApplyInsightsDockLayout();
        }

        /// <summary>Opens the dock on <paramref name="tab"/> ("Problems" | "Links" | "Changes").</summary>
        internal void ShowInsightsTab(string tab)
        {
            var known = NormalizeInsightsTab(tab);
            _insightsTab = known;
            InsightsSettings.SaveTab(known);
            SelectInsightsTab(known);
            if (!_isInsightsDockOpen) SetInsightsDockOpen(true);
            else ApplyInsightsDockLayout();
            OnInsightsTabShown(known);
        }

        /// <summary>Shows "Problems (3)" on the tab header; 0 shows the plain name.</summary>
        internal void SetInsightsTabCount(string tab, int count)
        {
            try
            {
                var known = NormalizeInsightsTab(tab);
                var item = InsightsTabItem(known);
                var text = count > 0 ? known + " (" + count.ToString(CultureInfo.InvariantCulture) + ")" : known;
                item.Text = text;
                Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(item, count > 0
                    ? known + ", " + count.ToString(CultureInfo.InvariantCulture) + (count == 1 ? " item" : " items")
                    : known);
            }
            catch (Exception ex)
            {
                _logger.LogDebug($"Insights tab count not shown: {ex.Message}");
            }
        }

        private static string NormalizeInsightsTab(string? tab)
        {
            foreach (var known in InsightsSettingsService.Tabs)
            {
                if (string.Equals(known, tab, StringComparison.OrdinalIgnoreCase)) return known;
            }
            return InsightsSettingsService.DefaultTab;
        }

        private SelectorBarItem InsightsTabItem(string tab) => tab switch
        {
            "Links" => InsightsLinksTabItem,
            "Changes" => InsightsChangesTabItem,
            _ => InsightsProblemsTabItem,
        };

        /// <summary>Selects the tab item and shows its panel without re-entering the selection handler.</summary>
        private void SelectInsightsTab(string tab)
        {
            _isSelectingInsightsTab = true;
            try
            {
                InsightsTabSelector.SelectedItem = InsightsTabItem(tab);
                InsightsProblemsPanel.Visibility = tab == "Problems" ? Visibility.Visible : Visibility.Collapsed;
                InsightsLinksPanel.Visibility = tab == "Links" ? Visibility.Visible : Visibility.Collapsed;
                InsightsChangesPanel.Visibility = tab == "Changes" ? Visibility.Visible : Visibility.Collapsed;
            }
            finally
            {
                _isSelectingInsightsTab = false;
            }
        }

        /// <summary>Applies open state, height and the Focus / Presentation / Walkthrough hiding (called from ApplyToolDrawerLayout too).</summary>
        private void ApplyInsightsDockLayout()
        {
            try
            {
                if (InsightsDock == null) return;
                var visible = IsInsightsDockVisible;
                InsightsDock.Height = ClampInsightsDockHeight(_insightsDockHeight);
                InsightsDock.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
                InsightsDockSplitter.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
                InsightsDockMenuItem.IsChecked = _isInsightsDockOpen;
                InsightsDockPinButton.IsChecked = _isInsightsDockPinned;
            }
            catch (Exception ex)
            {
                _logger.LogDebug($"Insights Dock layout not applied: {ex.Message}");
            }
        }

        /// <summary>Height clamp: 140 px … 60 % of the preview column.</summary>
        private double ClampInsightsDockHeight(double height)
        {
            var max = InsightsSettingsService.MaxDockHeight;
            var column = (InsightsDock?.Parent as FrameworkElement)?.ActualHeight ?? 0;
            if (column > 0) max = System.Math.Max(InsightsSettingsService.MinDockHeight, column * 0.6);
            return System.Math.Round(System.Math.Min(max, System.Math.Max(InsightsSettingsService.MinDockHeight, height)), 1);
        }

        /// <summary>Refreshes the content of the tab that just became visible.</summary>
        private void OnInsightsTabShown(string tab)
        {
            switch (tab)
            {
                case "Problems":
                    ScheduleLint();
                    break;
                case "Links":
                    EnsureWorkspaceGraph();
                    break;
            }
        }

        private void InsightsTabSelector_SelectionChanged(SelectorBar sender, SelectorBarSelectionChangedEventArgs args)
        {
            if (!_isWindowInitialized) return;
            if (_isSelectingInsightsTab) return;
            var tab = NormalizeInsightsTab(sender.SelectedItem?.Tag as string);
            if (tab == _insightsTab) return;
            _insightsTab = tab;
            InsightsSettings.SaveTab(tab);
            SelectInsightsTab(tab);
            OnInsightsTabShown(tab);
        }

        private void InsightsDockMenuItem_Click(object sender, RoutedEventArgs e) => ToggleInsightsDock();

        private void InsightsDockCloseButton_Click(object sender, RoutedEventArgs e) => SetInsightsDockOpen(false);

        private void InsightsDockPinButton_Click(object sender, RoutedEventArgs e)
        {
            _isInsightsDockPinned = InsightsDockPinButton.IsChecked == true;
        }

        private void InsightsDockSplitter_ManipulationDelta(object sender, ManipulationDeltaRoutedEventArgs e)
        {
            if (_insightsDragStartHeight <= 0) _insightsDragStartHeight = InsightsDock.ActualHeight > 0 ? InsightsDock.ActualHeight : _insightsDockHeight;
            // Dragging the handle up (negative Y) grows the dock
            _insightsDockHeight = ClampInsightsDockHeight(_insightsDragStartHeight - e.Cumulative.Translation.Y);
            InsightsDock.Height = _insightsDockHeight;
        }

        private void InsightsDockSplitter_ManipulationCompleted(object sender, ManipulationCompletedRoutedEventArgs e)
        {
            _insightsDragStartHeight = 0;
            InsightsSettings.SaveDockHeight(_insightsDockHeight);
        }

        /// <summary>Escape chain (after walkthrough, presentation and diff): closes the dock while focus is inside it.</summary>
        private bool TryCloseInsightsDockOnEscape()
        {
            if (!IsInsightsDockVisible || _isInsightsDockPinned) return false;
            if (!IsFocusWithin(InsightsDock)) return false;
            SetInsightsDockOpen(false);
            return true;
        }

        /// <summary>
        /// v2.1 window keys: Shift+F7 (Lint &amp; Health), Alt+F7 (Check Workspace Links), Ctrl+Shift+Q (Insights Dock).
        /// Not while a ContentDialog is open, presenting or walking through.
        /// </summary>
        private bool TryHandleV210Key(KeyRoutedEventArgs e)
        {
            var key = e.Key;
            if (key != Windows.System.VirtualKey.F7 && key != Windows.System.VirtualKey.Q) return false;
            if (IsContentDialogOpen() || _presentation.IsActive || _walkthrough.IsActive) return false;

            var ctrl = IsKeyDown(Windows.System.VirtualKey.Control);
            var shift = IsKeyDown(Windows.System.VirtualKey.Shift);
            var alt = IsKeyDown(Windows.System.VirtualKey.Menu);

            if (key == Windows.System.VirtualKey.F7)
            {
                if (shift && !ctrl && !alt)
                {
                    RunLintAndShowProblems();
                    return true;
                }
                if (alt && !ctrl && !shift)
                {
                    CheckWorkspaceLinks();
                    return true;
                }
                return false;
            }

            if (ctrl && shift && !alt)
            {
                ToggleInsightsDock();
                return true;
            }
            return false;
        }
    }
}
