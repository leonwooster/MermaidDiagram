// MainWindow.IconPacks.cs
// Partial class for MainWindow containing the Tool Drawer's Icons tab (v1.8, Ctrl+Shift+K): the built-in
// AWS / GCP / Azure / Kubernetes / System packs plus local folder packs (IconPackCatalogService), search
// with a 120 ms debounce, pack filters, icon tiles (SvgImageSource from the sanitized catalog SVG),
// the three insert modes and pack macros (MermaidInsertionPlanner plans, applied with TryApplySourceEdit:
// one undo step), local folder add / rescan / remove (LocalIconPackLoaderService; every file goes
// through SvgSanitizer there), the Style Inspector's icon pick mode and the render payload "iconMap".
// Only catalog data (already sanitized) ever reaches the page.

using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using MermaidDiagramApp.Converters;
using MermaidDiagramApp.Models;
using MermaidDiagramApp.Services;
using MermaidDiagramApp.Services.Logging;
using MermaidDiagramApp.ViewModels;

namespace MermaidDiagramApp
{
    public sealed partial class MainWindow
    {
        #region Icon & Shape Packs

        private static readonly TimeSpan IconSearchDelay = TimeSpan.FromMilliseconds(120);

        private IconPackCatalogService? _iconCatalog;
        private LocalIconPackLoaderService? _iconPackLoader;
        private IconPackSettingsService? _iconPackSettings;
        private readonly ObservableCollection<IconTileItem> _iconTiles = new();
        private readonly ObservableCollection<IconMacroItem> _iconMacros = new();
        private readonly ObservableCollection<LocalIconPackItem> _localIconPackItems = new();
        private readonly ObservableCollection<string> _iconPackWarningLines = new();
        private readonly Dictionary<string, IReadOnlyList<IconPackWarning>> _localPackWarnings = new(StringComparer.Ordinal);
        private readonly Dictionary<string, string> _localPackErrors = new(StringComparer.Ordinal);
        private readonly Dictionary<string, ImageSource> _iconThumbnailCache = new(StringComparer.Ordinal);
        private readonly Dictionary<string, TextBox> _iconMacroFields = new(StringComparer.Ordinal);
        private ElementTheme _iconThumbnailTheme = ElementTheme.Default;
        private DispatcherTimer? _iconSearchTimer;
        private string _iconFilter = IconPackCatalogService.AllFilter;
        private bool _iconShowMacros;
        private bool _isPopulatingIcons;
        private bool _localIconPacksScanStarted;
        private Action<string>? _iconPickCallback;

        /// <summary>The DI singleton (built-ins + loaded local packs).</summary>
        private IconPackCatalogService IconCatalog =>
            _iconCatalog ??= ResolveAppService<IconPackCatalogService>() ?? new IconPackCatalogService();

        private LocalIconPackLoaderService IconPackLoader =>
            _iconPackLoader ??= ResolveAppService<LocalIconPackLoaderService>() ?? new LocalIconPackLoaderService();

        private IconPackSettingsService IconPackSettings =>
            _iconPackSettings ??= ResolveAppService<IconPackSettingsService>() ?? new IconPackSettingsService();

        /// <summary>Called once from MainWindow_Loaded (before the WebView2 init).</summary>
        private void InitializeIconPacksAndPublish()
        {
            try
            {
                IconGrid.ItemsSource = _iconTiles;
                IconMacroList.ItemsSource = _iconMacros;
                LocalIconPackList.ItemsSource = _localIconPackItems;
                IconPackWarningsList.ItemsSource = _iconPackWarningLines;

                _iconSearchTimer = new DispatcherTimer { Interval = IconSearchDelay };
                _iconSearchTimer.Tick += IconSearchTimer_Tick;

                _isPopulatingIcons = true;
                try
                {
                    _iconFilter = IconPackSettings.LoadLastFilter();
                    var filterItem = IconPackFilterBar.Items.FirstOrDefault(i => string.Equals(i.Tag as string, _iconFilter, StringComparison.Ordinal));
                    if (filterItem == null)
                    {
                        // A removed local pack id falls back to All
                        _iconFilter = IconPackCatalogService.AllFilter;
                        filterItem = IconPackFilterBar.Items.FirstOrDefault();
                    }
                    if (filterItem != null) IconPackFilterBar.SelectedItem = filterItem;
                    SelectIconInsertMode(IconPackSettings.LoadLastInsertMode());
                }
                finally
                {
                    _isPopulatingIcons = false;
                }
            }
            catch (Exception ex)
            {
                _logger.LogWarning($"Icon packs not initialized: {ex.Message}");
            }

            InitializePublish();
        }

        /// <summary>Render payload "iconMap" (IconPackCatalogService.BuildIconMapJson; "null" or an empty map on error).</summary>
        private string BuildIconMapJson(string content, bool isMarkdown)
        {
            try
            {
                // Local packs load lazily; a document that uses one triggers the scan (and a re-render after it).
                if (!_localIconPacksScanStarted && content.Contains("@icon", StringComparison.Ordinal)
                    && content.Contains(IconPackCatalogService.LocalPackPrefix, StringComparison.Ordinal))
                {
                    StartLocalIconPackScan(rerenderWhenDone: true);
                }
                return IconCatalog.BuildIconMapJson(content, isMarkdown);
            }
            catch (Exception ex)
            {
                _logger.LogDebug($"Icon map not built: {ex.Message}");
                return "null";
            }
        }

        /// <summary>The drawer switched to Icons (lazy catalog/local-pack load; focus the search box).</summary>
        private void OnIconsTabShown()
        {
            try
            {
                StartLocalIconPackScan(rerenderWhenDone: false);

                var theme = CurrentIconTheme();
                if (theme != _iconThumbnailTheme)
                {
                    _iconThumbnailTheme = theme;
                    _iconThumbnailCache.Clear();
                    foreach (var tile in _iconTiles) tile.Thumbnail = null;
                }

                RefreshIconResults();
                UpdateIconInsertAvailability();
                IconSearchBox.Focus(FocusState.Programmatic);
            }
            catch (Exception ex)
            {
                _logger.LogWarning($"Icons tab not refreshed: {ex.Message}");
            }
        }

        /// <summary>
        /// Style Inspector "Choose…": switch the Icons tab into pick mode; when the user picks a tile,
        /// call <paramref name="onPicked"/> with the icon id (pack:name) instead of inserting.
        /// </summary>
        private void BeginIconPick(Action<string> onPicked)
        {
            if (onPicked == null) return;
            _iconPickCallback = onPicked;
            if (_iconShowMacros)
            {
                var iconsItem = IconPackKindSelector.Items.FirstOrDefault(i => string.Equals(i.Tag as string, "Icons", StringComparison.Ordinal));
                if (iconsItem != null) IconPackKindSelector.SelectedItem = iconsItem;
            }
            ShowToolDrawer(ToolDrawerTab.Icons);
            UpdateIconInsertAvailability();
            SetIconStatus("Pick an icon for the Style Inspector, then press Use Icon (Esc in the search box cancels).");
        }

        private void EndIconPick(bool cancelled)
        {
            if (_iconPickCallback == null) return;
            _iconPickCallback = null;
            UpdateIconInsertAvailability();
            SetIconStatus(cancelled ? "Icon pick cancelled." : string.Empty);
        }

        #endregion

        #region Icons: search and filters

        private void IconSearchBox_TextChanged(object sender, TextChangedEventArgs e)
        {
            if (!_isWindowInitialized) return;
            if (_isPopulatingIcons || _iconSearchTimer == null) return;
            _iconSearchTimer.Stop();
            _iconSearchTimer.Start();
        }

        private void IconSearchTimer_Tick(object? sender, object e)
        {
            _iconSearchTimer?.Stop();
            if (_isClosed) return;
            RefreshIconResults();
        }

        private void IconSearchBox_KeyDown(object sender, KeyRoutedEventArgs e)
        {
            if (e.Key == Windows.System.VirtualKey.Down)
            {
                // Arrow down moves into the results
                Control target = _iconShowMacros ? IconMacroList : IconGrid;
                var items = _iconShowMacros ? _iconMacros.Count : _iconTiles.Count;
                if (items > 0)
                {
                    if (_iconShowMacros && IconMacroList.SelectedIndex < 0) IconMacroList.SelectedIndex = 0;
                    if (!_iconShowMacros && IconGrid.SelectedIndex < 0) IconGrid.SelectedIndex = 0;
                    target.Focus(FocusState.Keyboard);
                    e.Handled = true;
                }
            }
            else if (e.Key == Windows.System.VirtualKey.Enter)
            {
                _iconSearchTimer?.Stop();
                RefreshIconResults();
                e.Handled = true;
            }
            else if (e.Key == Windows.System.VirtualKey.Escape && _iconPickCallback != null)
            {
                EndIconPick(cancelled: true);
                e.Handled = true;
            }
        }

        private void IconPackFilterBar_SelectionChanged(SelectorBar sender, SelectorBarSelectionChangedEventArgs args)
        {
            if (!_isWindowInitialized) return;
            if (_isPopulatingIcons) return;
            _iconFilter = sender.SelectedItem?.Tag as string ?? IconPackCatalogService.AllFilter;
            IconPackSettings.SaveLastFilter(_iconFilter);
            RefreshIconResults();
        }

        private void IconPackKindSelector_SelectionChanged(SelectorBar sender, SelectorBarSelectionChangedEventArgs args)
        {
            if (!_isWindowInitialized) return;
            if (_isPopulatingIcons) return;
            _iconShowMacros = string.Equals(sender.SelectedItem?.Tag as string, "Macros", StringComparison.Ordinal);
            if (_iconShowMacros && _iconPickCallback != null) EndIconPick(cancelled: true);
            IconGrid.Visibility = _iconShowMacros ? Visibility.Collapsed : Visibility.Visible;
            IconMacroList.Visibility = _iconShowMacros ? Visibility.Visible : Visibility.Collapsed;
            IconInsertModeRadios.Visibility = _iconShowMacros ? Visibility.Collapsed : Visibility.Visible;
            IconLabelIdPanel.Visibility = _iconShowMacros ? Visibility.Collapsed : Visibility.Visible;
            RefreshIconResults();
            RebuildIconMacroFields();
            UpdateIconInsertAvailability();
        }

        /// <summary>Re-runs the search for the current query, filter and kind (keeps the selection when it's still listed).</summary>
        private void RefreshIconResults()
        {
            try
            {
                var query = IconSearchBox.Text;
                if (_iconShowMacros)
                {
                    var selectedId = (IconMacroList.SelectedItem as IconMacroItem)?.Id;
                    _iconMacros.Clear();
                    foreach (var macro in IconCatalog.SearchMacros(query, _iconFilter)) _iconMacros.Add(new IconMacroItem(macro));
                    var keep = selectedId == null ? null : _iconMacros.FirstOrDefault(m => m.Id == selectedId);
                    if (keep != null) IconMacroList.SelectedItem = keep;
                    IconResultCountText.Text = _iconMacros.Count == 1 ? "1 macro" : $"{_iconMacros.Count} macros";
                }
                else
                {
                    var selectedId = (IconGrid.SelectedItem as IconTileItem)?.Id;
                    _iconTiles.Clear();
                    foreach (var icon in IconCatalog.Search(query, _iconFilter))
                    {
                        var tile = new IconTileItem(icon);
                        if (_iconThumbnailCache.TryGetValue(icon.Id, out var cached)) tile.Thumbnail = cached;
                        _iconTiles.Add(tile);
                    }
                    var keep = selectedId == null ? null : _iconTiles.FirstOrDefault(t => t.Id == selectedId);
                    if (keep != null) IconGrid.SelectedItem = keep;
                    IconResultCountText.Text = _iconTiles.Count == 1 ? "1 icon" : $"{_iconTiles.Count} icons";
                    LoadIconThumbnails();
                }
                UpdateIconInsertAvailability();
            }
            catch (Exception ex)
            {
                _logger.LogWarning($"Icon search failed: {ex.Message}");
            }
        }

        #endregion

        #region Icons: tiles

        private ElementTheme CurrentIconTheme() =>
            (Content as FrameworkElement)?.ActualTheme == ElementTheme.Light ? ElementTheme.Light : ElementTheme.Dark;

        /// <summary>
        /// Builds the tile thumbnails (SvgImageSource can't resolve <c>currentColor</c>, so the theme's text
        /// colour is substituted). Tiles without a thumbnail keep the fallback glyph.
        /// </summary>
        private async void LoadIconThumbnails()
        {
            try
            {
                var stroke = CurrentIconTheme() == ElementTheme.Light ? "#1f2328" : "#e6edf3";
                foreach (var tile in _iconTiles.ToList())
                {
                    if (tile.Thumbnail != null || _isClosed) continue;
                    if (_iconThumbnailCache.TryGetValue(tile.Id, out var cached))
                    {
                        tile.Thumbnail = cached;
                        continue;
                    }

                    var svg = IconCatalog.BuildStandaloneSvg(tile.Icon, 28).Replace("currentColor", stroke, StringComparison.Ordinal);
                    var source = new SvgImageSource { RasterizePixelWidth = 56, RasterizePixelHeight = 56 };
                    using var stream = new MemoryStream(Encoding.UTF8.GetBytes(svg));
                    var status = await source.SetSourceAsync(stream.AsRandomAccessStream());
                    if (status != SvgImageSourceLoadStatus.Success) continue;
                    _iconThumbnailCache[tile.Id] = source;
                    tile.Thumbnail = source;
                }
            }
            catch (Exception ex)
            {
                _logger.LogDebug($"Icon thumbnails not built: {ex.Message}");
            }
        }

        private void IconGrid_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (!_isWindowInitialized) return;
            if (IconGrid.SelectedItem is IconTileItem tile)
            {
                IconLabelBox.Text = tile.Title;
                SetIconStatus(tile.Id);
            }
            UpdateIconInsertAvailability();
        }

        private void IconGrid_DoubleTapped(object sender, DoubleTappedRoutedEventArgs e)
        {
            if (IconGrid.SelectedItem is not IconTileItem) return;
            e.Handled = true;
            InsertSelectedIconOrMacro();
        }

        private void IconGrid_KeyDown(object sender, KeyRoutedEventArgs e)
        {
            if (e.Key != Windows.System.VirtualKey.Enter || IconGrid.SelectedItem is not IconTileItem) return;
            e.Handled = true;
            InsertSelectedIconOrMacro();
        }

        private void IconMacroList_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (!_isWindowInitialized) return;
            RebuildIconMacroFields();
            UpdateIconInsertAvailability();
        }

        private void IconMacroList_DoubleTapped(object sender, DoubleTappedRoutedEventArgs e)
        {
            if (IconMacroList.SelectedItem is not IconMacroItem) return;
            e.Handled = true;
            InsertSelectedIconOrMacro();
        }

        private void IconInsertField_KeyDown(object sender, KeyRoutedEventArgs e)
        {
            if (e.Key != Windows.System.VirtualKey.Enter) return;
            e.Handled = true;
            InsertSelectedIconOrMacro();
        }

        private void IconInsertModeRadios_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (!_isWindowInitialized) return;
            if (_isPopulatingIcons) return;
            IconPackSettings.SaveLastInsertMode(SelectedIconInsertMode());
            UpdateIconInsertAvailability();
        }

        private void IconInsertButton_Click(object sender, RoutedEventArgs e) => InsertSelectedIconOrMacro();

        #endregion

        #region Icons: insert

        private IconInsertMode SelectedIconInsertMode() =>
            (IconInsertModeRadios.SelectedItem as RadioButton)?.Tag is string tag && Enum.TryParse<IconInsertMode>(tag, out var mode)
                ? mode
                : IconInsertMode.NodeWithIcon;

        private void SelectIconInsertMode(IconInsertMode mode)
        {
            RadioButton radio = mode switch
            {
                IconInsertMode.ArchitectureService => IconInsertServiceRadio,
                IconInsertMode.IconOnNode => IconInsertOnNodeRadio,
                _ => IconInsertNodeRadio
            };
            IconInsertModeRadios.SelectedItem = radio;
        }

        /// <summary>
        /// Enables the insert modes valid at the caret (flowchart → node, architecture-beta → service,
        /// outside a diagram → both; a Style Inspector node → icon on node) and the Insert button.
        /// </summary>
        private void UpdateIconInsertAvailability()
        {
            try
            {
                if (_iconPickCallback != null)
                {
                    IconInsertButton.Content = "Use Icon";
                    IconInsertButton.IsEnabled = IconGrid.SelectedItem is IconTileItem;
                    IconInsertModeRadios.IsEnabled = false;
                    return;
                }

                IconInsertButton.Content = "Insert";
                IconInsertModeRadios.IsEnabled = true;
                var hasDocument = _tabService.ActiveTab != null;
                var type = GetDiagramTypeAtCaret();
                IconInsertNodeRadio.IsEnabled = type == null || type == "flowchart";
                IconInsertServiceRadio.IsEnabled = type == null || type == "architecture";
                IconInsertOnNodeRadio.IsEnabled = GetSelectedStyleNode() != null;

                if (!_isPopulatingIcons && IconInsertModeRadios.SelectedItem is RadioButton { IsEnabled: false })
                {
                    var first = new[] { IconInsertNodeRadio, IconInsertServiceRadio, IconInsertOnNodeRadio }.FirstOrDefault(r => r.IsEnabled);
                    if (first != null)
                    {
                        _isPopulatingIcons = true;
                        try { IconInsertModeRadios.SelectedItem = first; }
                        finally { _isPopulatingIcons = false; }
                    }
                }

                IconInsertButton.IsEnabled = hasDocument && (_iconShowMacros
                    ? IconMacroList.SelectedItem is IconMacroItem
                    : IconGrid.SelectedItem is IconTileItem && IconInsertModeRadios.SelectedItem is RadioButton { IsEnabled: true });
            }
            catch (Exception ex)
            {
                _logger.LogDebug($"Icon insert state not updated: {ex.Message}");
            }
        }

        /// <summary>Locator type of the diagram holding the caret ("flowchart", "architecture", …); null outside every diagram.</summary>
        private string? GetDiagramTypeAtCaret()
        {
            if (_tabService.ActiveTab == null) return null;
            var text = GetEditorText();
            var isMarkdown = IsActiveDocumentMarkdown();
            var blocks = MermaidElementLocator.EnumerateBlocks(text, isMarkdown);
            if (blocks.Count == 0) return null;
            if (!isMarkdown) return blocks[0].Type;
            var line = GetCaretLine();
            return blocks.FirstOrDefault(b => b.FenceLine <= line && line <= (b.CloseFenceLine ?? b.ContentEndLine))?.Type;
        }

        private void InsertSelectedIconOrMacro()
        {
            try
            {
                if (_iconPickCallback != null)
                {
                    if (IconGrid.SelectedItem is not IconTileItem picked)
                    {
                        SetIconStatus("Pick an icon first.");
                        return;
                    }
                    var callback = _iconPickCallback;
                    EndIconPick(cancelled: false);
                    callback(picked.Id);
                    return;
                }

                if (_tabService.ActiveTab == null)
                {
                    SetIconStatus("Open a document first.");
                    return;
                }

                if (_iconShowMacros) InsertSelectedMacro();
                else InsertSelectedIcon();
            }
            catch (Exception ex)
            {
                _logger.LogWarning($"Icon insert failed: {ex.Message}");
                SetIconStatus("The icon couldn't be inserted.");
            }
        }

        private void InsertSelectedIcon()
        {
            if (IconGrid.SelectedItem is not IconTileItem tile)
            {
                SetIconStatus(IconPackCatalogService.UnknownIconMessage);
                return;
            }

            var mode = SelectedIconInsertMode();
            var text = GetEditorText();
            var isMarkdown = IsActiveDocumentMarkdown();
            var caretLine = GetCaretLine();
            var caretColumn = (CodeEditor.CursorPosition?.CharacterPosition ?? 0) + 1;
            var nodeId = string.IsNullOrWhiteSpace(IconNodeIdBox.Text) ? null : IconNodeIdBox.Text.Trim();
            int? diagramIndex = null;
            if (mode == IconInsertMode.IconOnNode)
            {
                if (GetSelectedStyleNode() is not { } selected)
                {
                    SetIconStatus(IconPackCatalogService.NeedsSelectedNodeMessage);
                    return;
                }
                nodeId = selected.NodeId;
                diagramIndex = selected.DiagramIndex;
            }

            var label = string.IsNullOrWhiteSpace(IconLabelBox.Text) ? null : IconLabelBox.Text.Trim();
            var plan = IconCatalog.PlanInsert(new IconInsertRequest(text, isMarkdown, caretLine, caretColumn, mode, tile.Id, label, nodeId, diagramIndex));
            ApplyIconPlan(plan, $"Icon inserted ({mode})");
            if (plan.Success && mode != IconInsertMode.IconOnNode) IconNodeIdBox.Text = string.Empty;
        }

        private void InsertSelectedMacro()
        {
            if (IconMacroList.SelectedItem is not IconMacroItem item)
            {
                SetIconStatus("Pick a macro first.");
                return;
            }

            var values = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var (name, box) in _iconMacroFields)
            {
                values[name] = box.Text?.Trim() ?? string.Empty;
            }

            var plan = IconCatalog.PlanMacro(GetEditorText(), IsActiveDocumentMarkdown(), GetCaretLine(),
                (CodeEditor.CursorPosition?.CharacterPosition ?? 0) + 1, item.Macro, values);
            ApplyIconPlan(plan, "Icon macro inserted");
        }

        /// <summary>Applies a plan as one undo step (stale edits refused) and reveals the inserted line.</summary>
        private void ApplyIconPlan(MermaidInsertionPlan plan, string logMessage)
        {
            if (!plan.Success)
            {
                SetIconStatus(plan.Error ?? "The icon couldn't be inserted here.");
                return;
            }
            if (plan.Edit == null)
            {
                // Idempotent (the directive is already there): nothing to undo
                SetIconStatus(string.IsNullOrWhiteSpace(plan.Description) ? "Already set." : plan.Description);
                return;
            }
            if (!TryApplySourceEdit(plan.Edit, out var error))
            {
                SetIconStatus(error ?? CanvasStaleEditMessage);
                return;
            }

            if (plan.CaretLineAfter > 0) RevealSourceLine(plan.CaretLineAfter);
            var summary = string.IsNullOrWhiteSpace(plan.Description) ? "Inserted" : plan.Description;
            SetIconStatus(summary + ". Press Ctrl+Z to undo.");
            _logger.LogInformation($"{logMessage} at line {plan.Edit.StartLine}");
            UpdateIconInsertAvailability();
        }

        /// <summary>One TextBox per <c>${placeholder}</c> of the selected macro (labels are validated on insert).</summary>
        private void RebuildIconMacroFields()
        {
            IconMacroFieldsPanel.Children.Clear();
            _iconMacroFields.Clear();
            if (!_iconShowMacros || IconMacroList.SelectedItem is not IconMacroItem item || item.Macro.Placeholders.Count == 0)
            {
                IconMacroFieldsPanel.Visibility = Visibility.Collapsed;
                return;
            }

            foreach (var name in item.Macro.Placeholders.Distinct(StringComparer.Ordinal))
            {
                var box = new TextBox
                {
                    Header = name,
                    Text = DefaultMacroValue(name),
                    MaxLength = 500
                };
                Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(box, "Macro field " + name);
                box.KeyDown += IconInsertField_KeyDown;
                _iconMacroFields[name] = box;
                IconMacroFieldsPanel.Children.Add(box);
            }
            IconMacroFieldsPanel.Visibility = Visibility.Visible;
        }

        /// <summary>"api-name" → "Api Name" as a starting value.</summary>
        private static string DefaultMacroValue(string placeholder)
        {
            var words = placeholder.Split(new[] { '-', '_', '.' }, StringSplitOptions.RemoveEmptyEntries);
            return string.Join(" ", words.Select(w => char.ToUpperInvariant(w[0]) + w.Substring(1)));
        }

        private void SetIconStatus(string message) => IconStatusText.Text = message ?? string.Empty;

        #endregion

        #region Icons: local folder packs

        /// <summary>Loads the remembered folders once per session (off the UI thread).</summary>
        private void StartLocalIconPackScan(bool rerenderWhenDone)
        {
            if (_localIconPacksScanStarted) return;
            _localIconPacksScanStarted = true;
            _ = ScanLocalIconPacksAsync(IconPackSettings.LoadFolders(), rerenderWhenDone);
        }

        private async Task ScanLocalIconPacksAsync(IReadOnlyList<string> folders, bool rerenderWhenDone)
        {
            var loaded = 0;
            try
            {
                foreach (var folder in folders)
                {
                    if (_isClosed) return;
                    var result = await Task.Run(() => IconPackLoader.LoadFolder(folder));
                    if (ApplyLocalPackResult(folder, result)) loaded++;
                }
                RefreshLocalIconPackList();
                if (IconPacksPanel.Visibility == Visibility.Visible) RefreshIconResults();
                if (loaded > 0)
                {
                    _logger.LogInformation($"Local icon packs loaded: {loaded}");
                    if (rerenderWhenDone && !_isClosed)
                    {
                        _lastPreviewedCode = null;
                        await UpdatePreview();
                    }
                }
            }
            catch (Exception ex)
            {
                _logger.LogWarning($"Local icon packs not loaded: {ex.Message}");
            }
        }

        /// <summary>Adds a load result to the catalog (or records its error). True when a pack was added.</summary>
        private bool ApplyLocalPackResult(string folder, IconPackLoadResult result)
        {
            _localPackErrors.Remove(folder);
            if (!result.Success || result.Pack == null)
            {
                _localPackErrors[folder] = result.Error ?? "The folder could not be loaded.";
                return false;
            }
            if (!IconCatalog.AddOrReplaceLocalPack(result.Pack))
            {
                _localPackErrors[folder] = "The folder isn't a valid icon pack.";
                return false;
            }

            // The catalog may rename the id (-2 for a second folder with the same slug)
            var added = IconCatalog.Packs.FirstOrDefault(p => p.Kind == IconPackKind.LocalFolder && SameFolder(p.SourceFolder, result.Pack.SourceFolder))
                        ?? result.Pack;
            _localPackWarnings[added.Id] = result.Warnings;
            return true;
        }

        private static bool SameFolder(string? a, string? b)
        {
            if (string.IsNullOrWhiteSpace(a) || string.IsNullOrWhiteSpace(b)) return false;
            try
            {
                var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
                return string.Equals(Path.GetFullPath(a).TrimEnd('/', '\\'), Path.GetFullPath(b).TrimEnd('/', '\\'), comparison);
            }
            catch (Exception)
            {
                return false;
            }
        }

        private void RefreshLocalIconPackList()
        {
            var selectedId = (LocalIconPackList.SelectedItem as LocalIconPackItem)?.PackId;
            _localIconPackItems.Clear();
            _iconPackWarningLines.Clear();
            foreach (var pack in IconCatalog.Packs.Where(p => p.Kind == IconPackKind.LocalFolder))
            {
                var warnings = _localPackWarnings.TryGetValue(pack.Id, out var list) ? list : Array.Empty<IconPackWarning>();
                _localIconPackItems.Add(new LocalIconPackItem(pack, warnings.Count));
                foreach (var warning in warnings)
                {
                    _iconPackWarningLines.Add($"{pack.DisplayName} · {warning.RelativePath}: {warning.Message}");
                }
            }
            foreach (var (folder, error) in _localPackErrors)
            {
                _iconPackWarningLines.Add($"{folder}: {error}");
            }

            var keep = selectedId == null ? null : _localIconPackItems.FirstOrDefault(i => i.PackId == selectedId);
            if (keep != null) LocalIconPackList.SelectedItem = keep;
            IconPackWarningsExpander.Visibility = _iconPackWarningLines.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
            IconPackWarningsExpander.Header = _iconPackWarningLines.Count == 1
                ? "1 file skipped or cleaned"
                : $"{_iconPackWarningLines.Count} files skipped or cleaned";
            UpdateLocalPackButtons();
        }

        private void LocalIconPackList_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (!_isWindowInitialized) return;
            UpdateLocalPackButtons();
        }

        private void UpdateLocalPackButtons()
        {
            var hasSelection = LocalIconPackList.SelectedItem is LocalIconPackItem;
            LocalIconPackRescanButton.IsEnabled = hasSelection;
            LocalIconPackRemoveButton.IsEnabled = hasSelection;
        }

        private async void AddLocalIconPackButton_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                var picked = await PickBatchFolderAsync("MermaidIconPackFolder");
                if (string.IsNullOrWhiteSpace(picked)) return;
                var folder = Path.GetFullPath(picked);

                var known = IconPackSettings.LoadFolders().Any(f => SameFolder(f, folder));
                if (!known && IconPackSettings.LoadFolders().Count >= IconPackSettingsService.MaxFolders)
                {
                    SetIconStatus($"You can add up to {IconPackSettingsService.MaxFolders} pack folders.");
                    return;
                }

                AddLocalIconPackButton.IsEnabled = false;
                SetIconStatus("Loading the pack…");
                var result = await Task.Run(() => IconPackLoader.LoadFolder(folder));
                if (!ApplyLocalPackResult(folder, result))
                {
                    SetIconStatus(_localPackErrors.TryGetValue(folder, out var error) ? error : "The folder could not be loaded.");
                    _localPackErrors.Remove(folder);
                    RefreshLocalIconPackList();
                    return;
                }
                if (!known) IconPackSettings.AddFolder(folder);

                RefreshLocalIconPackList();
                SelectIconFilter(IconPackCatalogService.CustomFilter);
                RefreshIconResults();
                var pack = result.Pack!;
                SetIconStatus($"Added {pack.DisplayName}: {V180Display.IconCountText(pack.Icons.Count, pack.Macros.Count)}"
                              + (result.Warnings.Count > 0 ? $" ({result.Warnings.Count} warning(s))" : string.Empty) + ".");
                _logger.LogInformation($"Local icon pack added ({pack.Icons.Count} icons, {pack.Macros.Count} macros, {result.Warnings.Count} warnings)");
                _lastPreviewedCode = null;
                await UpdatePreview();
            }
            catch (Exception ex)
            {
                _logger.LogWarning($"Local icon pack not added: {ex.Message}");
                SetIconStatus("The folder could not be loaded.");
            }
            finally
            {
                AddLocalIconPackButton.IsEnabled = true;
            }
        }

        private async void LocalIconPackRescanButton_Click(object sender, RoutedEventArgs e)
        {
            if (LocalIconPackList.SelectedItem is not LocalIconPackItem item || string.IsNullOrWhiteSpace(item.SourceFolder)) return;
            try
            {
                LocalIconPackRescanButton.IsEnabled = false;
                var folder = item.SourceFolder;
                var result = await Task.Run(() => IconPackLoader.LoadFolder(folder));
                if (!ApplyLocalPackResult(folder, result))
                {
                    // The folder vanished or broke: keep the setting, drop the stale icons
                    IconCatalog.RemoveLocalPack(item.PackId);
                    _localPackWarnings.Remove(item.PackId);
                }
                RefreshLocalIconPackList();
                RefreshIconResults();
                SetIconStatus(result.Success ? $"Rescanned {item.DisplayName}." : result.Error ?? "The folder could not be loaded.");
                _lastPreviewedCode = null;
                await UpdatePreview();
            }
            catch (Exception ex)
            {
                _logger.LogWarning($"Local icon pack not rescanned: {ex.Message}");
            }
            finally
            {
                UpdateLocalPackButtons();
            }
        }

        private void LocalIconPackRemoveButton_Click(object sender, RoutedEventArgs e)
        {
            if (LocalIconPackList.SelectedItem is not LocalIconPackItem item) return;
            try
            {
                IconCatalog.RemoveLocalPack(item.PackId);
                _localPackWarnings.Remove(item.PackId);
                foreach (var folder in IconPackSettings.LoadFolders().Where(f => SameFolder(f, item.SourceFolder)).ToList())
                {
                    IconPackSettings.RemoveFolder(folder);
                    _localPackErrors.Remove(folder);
                }
                RefreshLocalIconPackList();
                RefreshIconResults();
                SetIconStatus($"Removed {item.DisplayName} (the folder wasn't touched).");
                _logger.LogInformation("Local icon pack removed");
            }
            catch (Exception ex)
            {
                _logger.LogWarning($"Local icon pack not removed: {ex.Message}");
            }
        }

        private void SelectIconFilter(string filter)
        {
            var item = IconPackFilterBar.Items.FirstOrDefault(i => string.Equals(i.Tag as string, filter, StringComparison.Ordinal));
            if (item == null) return;
            _isPopulatingIcons = true;
            try
            {
                IconPackFilterBar.SelectedItem = item;
            }
            finally
            {
                _isPopulatingIcons = false;
            }
            _iconFilter = filter;
            IconPackSettings.SaveLastFilter(filter);
        }

        #endregion
    }
}
