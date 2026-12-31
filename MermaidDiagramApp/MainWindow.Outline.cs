// MainWindow.Outline.cs
// Partial class for MainWindow containing the collapsible outline (table of contents) rail on
// the left of the workspace, which it shares with the Files view (MainWindow.Workspace.cs):
// toggling the sidebar (toolbar button, View menu, Ctrl+Shift+O), keeping the heading list in
// sync with the editor (debounced, only while visible), and navigating the editor and the
// preview to a clicked heading. Heading parsing lives in MarkdownOutlineParser.

using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Text.Json;
using System.Threading.Tasks;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using MermaidDiagramApp.Models;
using MermaidDiagramApp.Services;
using MermaidDiagramApp.Services.Logging;
using MermaidDiagramApp.ViewModels;

namespace MermaidDiagramApp
{
    public sealed partial class MainWindow
    {
        #region Outline

        /// <summary>Pause after the last edit before the outline is re-parsed.</summary>
        private static readonly TimeSpan OutlineRefreshDelay = TimeSpan.FromMilliseconds(400);

        /// <summary>Items shown in the outline list; updated in place so the list keeps its scroll position.</summary>
        private readonly ObservableCollection<OutlineItem> _outlineItems = new();

        private DispatcherTimer? _outlineRefreshTimer;
        private bool _isOutlineOpen;

        /// <summary>Editor text the outline was last built from (null forces a rebuild).</summary>
        private string? _outlineSnapshot;

        private void InitializeOutline()
        {
            OutlineListView.ItemsSource = _outlineItems;

            _outlineRefreshTimer = new DispatcherTimer { Interval = OutlineRefreshDelay };
            _outlineRefreshTimer.Tick += OutlineRefreshTimer_Tick;

            // Programmatic loads (file open, tab switch) raise TextChanged too
            CodeEditor.TextChanged += Outline_EditorTextChanged;
            _tabService.ActiveTabChanged += Outline_ActiveTabChanged;

            UpdateOutlineVisibility();
        }

        private void CleanupOutline()
        {
            if (_outlineRefreshTimer != null)
            {
                _outlineRefreshTimer.Stop();
                _outlineRefreshTimer.Tick -= OutlineRefreshTimer_Tick;
            }
            CodeEditor.TextChanged -= Outline_EditorTextChanged;
            _tabService.ActiveTabChanged -= Outline_ActiveTabChanged;
        }

        private void OutlineToggleButton_Click(object sender, RoutedEventArgs e) => ToggleOutline();

        private void OutlineMenuItem_Click(object sender, RoutedEventArgs e) => ToggleOutline();

        private void CloseOutline_Click(object sender, RoutedEventArgs e)
        {
            SetOutlineOpen(false);
            CodeEditor.Focus(FocusState.Programmatic);
        }

        private void ToggleOutline() => SetOutlineOpen(!_isOutlineOpen);

        private void SetOutlineOpen(bool open)
        {
            _isOutlineOpen = open;
            UpdateOutlineVisibility();
            SaveViewLayout();

            if (open)
            {
                // Always rebuild right away when shown; edits made while hidden were not tracked
                _outlineSnapshot = null;
                RefreshOutline();

                // The Diagrams view fills itself the first time the sidebar shows it (MainWindow.DiagramIndex.cs)
                if (_sidebarView == WorkspaceSettingsService.DiagramsView) EnsureDiagramIndexFresh();
            }
            else
            {
                _outlineRefreshTimer?.Stop();
            }
        }

        /// <summary>
        /// Shows the rail when it is open, except in full screen / presentation mode, and keeps the
        /// toolbar toggle and View menu item in sync. Call after either mode changes.
        /// </summary>
        private void UpdateOutlineVisibility()
        {
            var chromeVisible = !_isFullScreen && !_isPresentationMode;

            OutlinePanel.Visibility = _isOutlineOpen && chromeVisible ? Visibility.Visible : Visibility.Collapsed;
            OutlineToggleButton.Visibility = chromeVisible ? Visibility.Visible : Visibility.Collapsed;

            if (OutlineToggleButton.IsChecked != _isOutlineOpen)
            {
                OutlineToggleButton.IsChecked = _isOutlineOpen;
            }
            OutlineMenuItem.IsChecked = _isOutlineOpen;
            ToolTipService.SetToolTip(OutlineToggleButton, _isOutlineOpen ? "Hide sidebar (Ctrl+Shift+O)" : "Show sidebar: Files / Outline (Ctrl+Shift+O)");
        }

        private void Outline_EditorTextChanged(TextControlBoxNS.TextControlBox sender) => ScheduleOutlineRefresh();

        private void Outline_ActiveTabChanged(object? sender, TabChangedEventArgs e) => ScheduleOutlineRefresh();

        private void ScheduleOutlineRefresh()
        {
            if (!_isOutlineOpen || _outlineRefreshTimer == null) return;

            _outlineRefreshTimer.Stop();
            _outlineRefreshTimer.Start();
        }

        private void OutlineRefreshTimer_Tick(object? sender, object e)
        {
            _outlineRefreshTimer?.Stop();
            RefreshOutline();
        }

        /// <summary>
        /// Re-parses the editor text and updates the list in place (unchanged rows are kept, so
        /// the list doesn't jump while typing). Shows the empty state when there are no headings.
        /// </summary>
        private void RefreshOutline()
        {
            if (!_isOutlineOpen) return;

            try
            {
                var text = CodeEditor.Text ?? string.Empty;
                if (_outlineSnapshot != null && string.Equals(text, _outlineSnapshot, StringComparison.Ordinal))
                {
                    return;
                }
                _outlineSnapshot = text;

                var headings = MarkdownOutlineParser.Parse(text);
                ApplyOutlineHeadings(headings);
            }
            catch (Exception ex)
            {
                _logger.LogError($"Failed to refresh outline: {ex.Message}", ex);
            }
        }

        private void ApplyOutlineHeadings(IReadOnlyList<OutlineHeading> headings)
        {
            for (var i = 0; i < headings.Count; i++)
            {
                if (i < _outlineItems.Count)
                {
                    if (!_outlineItems[i].Heading.Equals(headings[i]))
                    {
                        _outlineItems[i] = new OutlineItem(headings[i], i);
                    }
                }
                else
                {
                    _outlineItems.Add(new OutlineItem(headings[i], i));
                }
            }

            while (_outlineItems.Count > headings.Count)
            {
                _outlineItems.RemoveAt(_outlineItems.Count - 1);
            }

            var isEmpty = headings.Count == 0;
            OutlineEmptyState.Visibility = isEmpty ? Visibility.Visible : Visibility.Collapsed;
            OutlineListView.Visibility = isEmpty ? Visibility.Collapsed : Visibility.Visible;
        }

        private async void OutlineListView_ItemClick(object sender, ItemClickEventArgs e)
        {
            if (e.ClickedItem is not OutlineItem item) return;

            try
            {
                RevealEditorLine(item.Heading.LineNumber);
                await ScrollPreviewToHeadingAsync(item);
            }
            catch (Exception ex)
            {
                _logger.LogError($"Outline navigation failed: {ex.Message}", ex);
            }
        }

        /// <summary>
        /// Moves the editor caret to the start of a 1-based line, centers the line and focuses the editor.
        /// </summary>
        private void RevealEditorLine(int lineNumber)
        {
            var lineCount = CodeEditor.NumberOfLines;
            if (lineCount <= 0) return;

            var lineIndex = System.Math.Clamp(lineNumber - 1, 0, lineCount - 1);
            CodeEditor.GoToLine(lineIndex);
            CodeEditor.ScrollLineIntoView(lineIndex);
            CodeEditor.Focus(FocusState.Programmatic);
        }

        /// <summary>
        /// Smoothly scrolls the preview to the heading (matched by source line, then text, slug
        /// and position; see window.scrollToHeading in UnifiedRenderer.html).
        /// </summary>
        private async Task ScrollPreviewToHeadingAsync(OutlineItem item)
        {
            if (PreviewBrowser?.CoreWebView2 == null || !_isWebViewReady || !IsPreviewVisible)
            {
                return;
            }

            var heading = item.Heading;
            var targetJson = JsonSerializer.Serialize(new
            {
                line = heading.LineNumber,
                index = item.Index,
                slug = heading.Slug,
                text = heading.Title
            });

            var result = await PreviewBrowser.CoreWebView2.ExecuteScriptAsync(
                $"window.scrollToHeading ? window.scrollToHeading({targetJson}) : 'unavailable'");
            _logger.LogDebug($"Scroll preview to heading at line {heading.LineNumber}: {result}");
        }

        #endregion
    }
}
