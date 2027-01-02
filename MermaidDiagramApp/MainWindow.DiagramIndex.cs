// MainWindow.DiagramIndex.cs
// Partial class for MainWindow containing the Diagrams view of the left sidebar (View > Sidebar
// View > Diagrams): every Mermaid diagram in the workspace folder (```mermaid / ~~~mermaid fences in
// Markdown, whole .mmd / .mermaid files) with its type badge, title and relative/path:line, a text
// filter (150 ms debounce) and a type filter. Indexing runs on a background task with cancellation
// after each workspace re-index and save; open tabs' unsaved text overrides the disk text. Click or
// Enter opens the file at the fence line. The index itself is MermaidDiagramIndexService.

using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Windows.System;
using MermaidDiagramApp.Services;
using MermaidDiagramApp.Services.Logging;
using MermaidDiagramApp.ViewModels;

namespace MermaidDiagramApp
{
    public sealed partial class MainWindow
    {
        #region Diagrams view (cross-file Diagram Index)

        private static readonly TimeSpan DiagramIndexFilterDelay = TimeSpan.FromMilliseconds(150);

        private readonly ObservableCollection<DiagramIndexItem> _diagramIndexItems = new();
        private IReadOnlyList<DiagramIndexEntry> _diagramIndexEntries = Array.Empty<DiagramIndexEntry>();
        private int _diagramIndexFileCount;
        private CancellationTokenSource? _diagramIndexCts;
        private DispatcherTimer? _diagramIndexFilterTimer;
        private bool _isDiagramIndexStale = true;
        private bool _isPopulatingDiagramTypes;
        private bool _isDiagramIndexRunning;

        private void InitializeDiagramIndex()
        {
            DiagramIndexListView.ItemsSource = _diagramIndexItems;
            _diagramIndexFilterTimer = new DispatcherTimer { Interval = DiagramIndexFilterDelay };
            _diagramIndexFilterTimer.Tick += DiagramIndexFilterTimer_Tick;
            UpdateDiagramIndexEmptyState();
        }

        private void CleanupDiagramIndex()
        {
            if (_diagramIndexFilterTimer != null)
            {
                _diagramIndexFilterTimer.Stop();
                _diagramIndexFilterTimer.Tick -= DiagramIndexFilterTimer_Tick;
            }
            _diagramIndexCts?.Cancel();
            _diagramIndexCts?.Dispose();
            _diagramIndexCts = null;
        }

        /// <summary>
        /// The workspace file list or a file changed: re-indexes now when the Diagrams view is shown,
        /// otherwise the next time it is.
        /// </summary>
        private void RefreshDiagramIndex()
        {
            _isDiagramIndexStale = true;
            if (_sidebarView == WorkspaceSettingsService.DiagramsView && _isOutlineOpen)
            {
                _ = RunDiagramIndexAsync();
            }
            else
            {
                UpdateDiagramIndexEmptyState();
            }
        }

        /// <summary>Called when the Diagrams view is shown.</summary>
        private void EnsureDiagramIndexFresh()
        {
            if (_isDiagramIndexStale && !_isDiagramIndexRunning) _ = RunDiagramIndexAsync();
        }

        private void UpdateDiagramIndexEmptyState()
        {
            DiagramIndexNoFolderHint.Visibility = _workspaceRoot == null ? Visibility.Visible : Visibility.Collapsed;
        }

        private async Task RunDiagramIndexAsync()
        {
            _diagramIndexCts?.Cancel();
            _diagramIndexCts?.Dispose();
            _diagramIndexCts = null;
            UpdateDiagramIndexEmptyState();

            if (_workspaceRoot == null)
            {
                // Without a folder only the open tabs are indexed
                if (_tabService.Tabs.All(t => string.IsNullOrEmpty(t.FilePath)))
                {
                    _diagramIndexEntries = Array.Empty<DiagramIndexEntry>();
                    _diagramIndexFileCount = 0;
                    _isDiagramIndexStale = false;
                    PopulateDiagramTypes();
                    ApplyDiagramIndexFilter();
                    return;
                }
            }

            var cts = new CancellationTokenSource();
            _diagramIndexCts = cts;
            var (files, openText) = CollectSearchScope();
            DiagramIndexStatusText.Text = DiagramIndexSummary.Indexing;
            _isDiagramIndexRunning = true;

            try
            {
                var outcome = await Task.Run(() => MermaidDiagramIndexService.Index(
                    files,
                    readFile: file => openText.TryGetValue(file.FullPath, out var text) ? text : null,
                    cancellationToken: cts.Token), cts.Token);
                if (cts.IsCancellationRequested) return;

                _diagramIndexEntries = outcome.Entries;
                _diagramIndexFileCount = outcome.FilesWithDiagrams;
                _isDiagramIndexStale = false;
                PopulateDiagramTypes();
                ApplyDiagramIndexFilter();
                _logger.LogDebug($"Diagram index: {outcome.Entries.Count} diagram(s) in {outcome.FilesWithDiagrams} file(s)");
            }
            catch (OperationCanceledException)
            {
                // Superseded by a newer index run
            }
            catch (Exception ex)
            {
                _logger.LogError($"Diagram index failed: {ex.Message}", ex);
                DiagramIndexStatusText.Text = "Indexing failed";
            }
            finally
            {
                if (ReferenceEquals(_diagramIndexCts, cts)) _isDiagramIndexRunning = false;
            }
        }

        /// <summary>"All types (N)" plus one entry per type present; keeps the selected type when it still exists.</summary>
        private void PopulateDiagramTypes()
        {
            var selectedType = (DiagramIndexTypeComboBox.SelectedItem as DiagramTypeFilterItem)?.Type;
            var items = DiagramTypeFilterItem.Build(_diagramIndexEntries);

            _isPopulatingDiagramTypes = true;
            try
            {
                DiagramIndexTypeComboBox.ItemsSource = items;
                DiagramIndexTypeComboBox.SelectedItem = items.FirstOrDefault(i => i.Type == selectedType) ?? items[0];
            }
            finally
            {
                _isPopulatingDiagramTypes = false;
            }
        }

        private void ApplyDiagramIndexFilter()
        {
            var type = (DiagramIndexTypeComboBox.SelectedItem as DiagramTypeFilterItem)?.Type;
            var shown = MermaidDiagramIndexService.Filter(_diagramIndexEntries, DiagramIndexFilterBox.Text, type);

            _diagramIndexItems.Clear();
            foreach (var entry in shown)
            {
                _diagramIndexItems.Add(new DiagramIndexItem(entry));
            }
            DiagramIndexStatusText.Text = DiagramIndexSummary.Describe(_diagramIndexEntries.Count, _diagramIndexFileCount, shown.Count);
        }

        private void DiagramIndexFilterBox_TextChanged(object sender, TextChangedEventArgs e)
        {
            if (!_isWindowInitialized) return;
            if (_diagramIndexFilterTimer == null) return;
            _diagramIndexFilterTimer.Stop();
            _diagramIndexFilterTimer.Start();
        }

        private void DiagramIndexFilterTimer_Tick(object? sender, object e)
        {
            _diagramIndexFilterTimer?.Stop();
            ApplyDiagramIndexFilter();
        }

        private void DiagramIndexTypeComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (!_isWindowInitialized) return;
            if (!_isPopulatingDiagramTypes) ApplyDiagramIndexFilter();
        }

        /// <summary>Down / Up move through the list, Enter opens the selected (or first) diagram, Esc clears.</summary>
        private void DiagramIndexFilterBox_PreviewKeyDown(object sender, KeyRoutedEventArgs e)
        {
            switch (e.Key)
            {
                case VirtualKey.Down:
                    MoveListSelection(DiagramIndexListView, _diagramIndexItems.Count, 1);
                    e.Handled = true;
                    break;
                case VirtualKey.Up:
                    MoveListSelection(DiagramIndexListView, _diagramIndexItems.Count, -1);
                    e.Handled = true;
                    break;
                case VirtualKey.Enter:
                    _diagramIndexFilterTimer?.Stop();
                    ApplyDiagramIndexFilter();
                    var item = DiagramIndexListView.SelectedItem as DiagramIndexItem ?? _diagramIndexItems.FirstOrDefault();
                    if (item != null) OpenDiagramIndexItem(item);
                    e.Handled = true;
                    break;
                case VirtualKey.Escape when !string.IsNullOrEmpty(DiagramIndexFilterBox.Text):
                    DiagramIndexFilterBox.Text = string.Empty;
                    e.Handled = true;
                    break;
            }
        }

        private void DiagramIndexListView_ItemClick(object sender, ItemClickEventArgs e)
        {
            if (e.ClickedItem is DiagramIndexItem item) OpenDiagramIndexItem(item);
        }

        private void DiagramIndexListView_KeyDown(object sender, KeyRoutedEventArgs e)
        {
            if (e.Key == VirtualKey.Enter && DiagramIndexListView.SelectedItem is DiagramIndexItem item)
            {
                OpenDiagramIndexItem(item);
                e.Handled = true;
            }
        }

        /// <summary>Opens the file (or its tab) at the diagram's fence line.</summary>
        private void OpenDiagramIndexItem(DiagramIndexItem item) =>
            _ = OpenWorkspaceFileAsync(item.Entry.FullPath, item.Entry.Line);

        #endregion
    }
}
