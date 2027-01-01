// MainWindow.Export.cs
// Partial class for MainWindow containing the unified export (PDF, standalone HTML, diagram
// SVG / PNG; Word lives in MainWindow.MarkdownToWord.cs), Mermaid.js update checking/installation
// and the About / log handlers.

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.Web.WebView2.Core;
using Microsoft.Windows.AppLifecycle;
using Windows.Storage;
using Windows.Storage.Pickers;
using Svg.Skia;
using SkiaSharp;
using MermaidDiagramApp.Models;
using MermaidDiagramApp.Services.Export;
using MermaidDiagramApp.Services.Logging;

namespace MermaidDiagramApp
{
    public sealed partial class MainWindow
    {
        #region Export Handlers

        // One entry point for every export: File > Export, the toolbar Export split button
        // (repeats the last format), Ctrl+Shift+E (PDF), the view-model commands and the preview's
        // hover toolbar. PDF/HTML are produced from the rendered preview in the light palette
        // (the app theme is restored afterwards); diagrams are exported as vector SVG or rasterized
        // from the SVG at 1x/2x/3x/custom scale (crisp, not an upscaled screenshot).

        private static readonly TimeSpan ExportRenderTimeout = TimeSpan.FromSeconds(15);

        /// <summary>Local images larger than this are left as links in standalone HTML.</summary>
        private const long MaxEmbeddedImageBytes = 25 * 1024 * 1024;

        private readonly ExportSettingsService _exportSettings = new();
        private ExportFormat _lastExportFormat = ExportFormat.Pdf;
        private float _lastPngScale = DocumentExportService.DefaultPngScale;
        private bool _isExporting;

        /// <summary>Renders the preview even while it is hidden (Editor Only) so exports have content.</summary>
        private bool _forcePreviewRenderForExport;

        private void InitializeExportUi()
        {
            _lastExportFormat = _exportSettings.LoadLastFormat();
            _lastPngScale = _exportSettings.LoadPngScale();
            UpdateExportButton();
        }

        /// <summary>Toolbar Export button tooltip: what the primary click will do.</summary>
        private void UpdateExportButton()
        {
            if (ExportSplitButton == null) return;

            var name = ExportFormats.DisplayName(_lastExportFormat);
            var tip = _lastExportFormat switch
            {
                ExportFormat.Pdf => "Export as PDF (Ctrl+Shift+E)",
                ExportFormat.Png => $"Export diagram as PNG ({DocumentExportService.ClampPngScale(_lastPngScale).ToString("0.##", System.Globalization.CultureInfo.InvariantCulture)}x)",
                ExportFormat.Svg => "Export diagram as SVG",
                ExportFormat.Word => "Export to Word",
                _ => $"Export as {name}"
            };
            ToolTipService.SetToolTip(ExportSplitButton, tip);
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(ExportSplitButton, tip);
        }

        /// <summary>
        /// Enables the diagram exports only when the active document contains a diagram
        /// (called whenever the detected content type changes).
        /// </summary>
        private void UpdateExportAvailability()
        {
            var hasDiagram = _currentContentType == ContentType.Mermaid || _currentContentType == ContentType.MarkdownWithMermaid;
            foreach (var item in new MenuFlyoutItemBase?[]
                     {
                         ExportSvgMenuItem, ExportPngMenuItem, ToolbarExportSvgMenuItem, ToolbarExportPngMenuItem
                     })
            {
                if (item != null) item.IsEnabled = hasDiagram;
            }
        }

        private void ExportSplitButton_Click(SplitButton sender, SplitButtonClickEventArgs args)
        {
            if (_lastExportFormat == ExportFormat.Word)
            {
                ExportToWord_Click(sender, new RoutedEventArgs());
                return;
            }
            RunExport(_lastExportFormat, _lastExportFormat == ExportFormat.Png ? _lastPngScale : null);
        }

        private void ExportPdf_Click(object sender, RoutedEventArgs e) => RunExport(ExportFormat.Pdf);

        private bool TryHandleExportKey(Microsoft.UI.Xaml.Input.KeyRoutedEventArgs e)
        {
            if (e.Key != Windows.System.VirtualKey.E) return false;
            bool Down(Windows.System.VirtualKey key) =>
                Microsoft.UI.Input.InputKeyboardSource.GetKeyStateForCurrentThread(key).HasFlag(Windows.UI.Core.CoreVirtualKeyStates.Down);
            if (!Down(Windows.System.VirtualKey.Control) || !Down(Windows.System.VirtualKey.Shift) || Down(Windows.System.VirtualKey.Menu)) return false;
            if (IsContentDialogOpen()) return false;

            RunExport(ExportFormat.Pdf);
            return true;
        }

        private void ExportHtml_Click(object sender, RoutedEventArgs e) => RunExport(ExportFormat.Html);

        private void ExportSvg_Click(object sender, RoutedEventArgs e) => RunExport(ExportFormat.Svg);

        /// <summary>
        /// Diagram as PNG: menu items carry their scale in Tag ("1", "2", "3"); "custom" (and the
        /// view-model command) opens the scale dialog.
        /// </summary>
        private void ExportPng_Click(object sender, RoutedEventArgs e)
        {
            float? scale = null;
            if (sender is FrameworkElement { Tag: string tag }
                && float.TryParse(tag, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var parsed))
            {
                scale = parsed;
            }
            RunExport(ExportFormat.Png, scale);
        }

        private void ExportWordFromToolbar_Click(object sender, RoutedEventArgs e)
        {
            RememberExportFormat(ExportFormat.Word, null);
            ExportToWord_Click(sender, e);
        }

        private async void RunExport(ExportFormat format, float? pngScale = null)
        {
            try
            {
                await ExportAsync(format, pngScale);
            }
            catch (Exception ex)
            {
                _logger.LogError($"{ExportFormats.DisplayName(format)} export failed: {ex.Message}", ex);
                await ShowMessageAsync("Export Failed", $"The {ExportFormats.DisplayName(format)} export failed:\n{ex.Message}");
            }
        }

        /// <summary>
        /// Exports the active document / diagram. Returns true if a file was written.
        /// <paramref name="pngScale"/> null for PNG asks for a custom scale.
        /// </summary>
        private async Task<bool> ExportAsync(ExportFormat format, float? pngScale = null)
        {
            if (format == ExportFormat.Word)
            {
                RememberExportFormat(format, null);
                ExportToWord_Click(this, new RoutedEventArgs());
                return false;
            }

            if (_isExporting)
            {
                ShowStatusNote("An export is already running");
                return false;
            }

            if (!_isWebViewReady || PreviewBrowser?.CoreWebView2 == null)
            {
                await ShowMessageAsync("Export", "The preview is still loading. Try again in a moment.");
                return false;
            }

            SyncEditorToActiveTab();
            if (string.IsNullOrWhiteSpace(CodeEditor.Text))
            {
                await ShowMessageAsync("Export", "There is nothing to export: the document is empty.");
                return false;
            }

            _isExporting = true;
            try
            {
                StorageFile? file = format switch
                {
                    ExportFormat.Pdf => await ExportPdfAsync(),
                    ExportFormat.Html => await ExportHtmlAsync(),
                    ExportFormat.Svg => await ExportDiagramSvgAsync(),
                    ExportFormat.Png => await ExportDiagramPngAsync(pngScale),
                    _ => null
                };

                if (file == null) return false;

                RememberExportFormat(format, format == ExportFormat.Png ? _lastPngScale : null);
                _logger.LogInformation($"{ExportFormats.DisplayName(format)} exported to {file.Path}");
                ShowStatusNote($"Exported to {file.Name}", folderToOpen: Path.GetDirectoryName(file.Path));
                return true;
            }
            finally
            {
                _isExporting = false;
            }
        }

        private void RememberExportFormat(ExportFormat format, float? pngScale)
        {
            _lastExportFormat = format;
            if (pngScale.HasValue) _lastPngScale = DocumentExportService.ClampPngScale(pngScale.Value);
            _exportSettings.Save(format, pngScale.HasValue ? _lastPngScale : null);
            UpdateExportButton();
        }

        /// <summary>Save picker for an export with a sensible default name; null if cancelled.</summary>
        private async Task<StorageFile?> PickExportFileAsync(ExportFormat format)
        {
            var tab = _tabService.ActiveTab;
            var savePicker = new FileSavePicker();
            WinRT_InterOp.InitializeWithWindow(savePicker, this);

            // Separate remembered folders for documents and images
            savePicker.SettingsIdentifier = ExportFormats.IsDiagramFormat(format) ? "ExportDiagram" : "ExportDocument";
            savePicker.SuggestedStartLocation = ExportFormats.IsDiagramFormat(format)
                ? PickerLocationId.PicturesLibrary
                : PickerLocationId.DocumentsLibrary;
            savePicker.FileTypeChoices.Add(ExportFormats.FileTypeLabel(format), new List<string> { ExportFormats.Extension(format) });
            savePicker.SuggestedFileName = DocumentExportService.GetSuggestedFileName(tab?.FilePath, format, _currentContentType);

            return await savePicker.PickSaveFileAsync();
        }

        #region PDF / HTML

        private async Task<StorageFile?> ExportPdfAsync()
        {
            var file = await PickExportFileAsync(ExportFormat.Pdf);
            if (file == null) return null;

            var success = false;
            await WithLightExportRenderAsync(async () =>
            {
                var core = PreviewBrowser.CoreWebView2;
                await core.ExecuteScriptAsync($"window.setPrintStyles && window.setPrintStyles({JsonSerializer.Serialize(DocumentExportService.PrintCss)})");
                try
                {
                    // Keep in sync with OffscreenWebView2Renderer.CreatePdfPrintSettings (batch / --export PDF)
                    var settings = core.Environment.CreatePrintSettings();
                    var (width, height) = DocumentExportService.GetPdfPageSizeForCurrentRegion();
                    settings.Orientation = CoreWebView2PrintOrientation.Portrait;
                    settings.PageWidth = width;
                    settings.PageHeight = height;
                    settings.ShouldPrintBackgrounds = true;
                    settings.ShouldPrintHeaderAndFooter = false;
                    settings.ShouldPrintSelectionOnly = false;
                    settings.ScaleFactor = 1.0;
                    // 16 mm margins (same as the @page rule in the print CSS)
                    const double marginInches = 16 / 25.4;
                    settings.MarginTop = marginInches;
                    settings.MarginBottom = marginInches;
                    settings.MarginLeft = marginInches;
                    settings.MarginRight = marginInches;

                    success = await core.PrintToPdfAsync(file.Path, settings);
                }
                finally
                {
                    await core.ExecuteScriptAsync("window.setPrintStyles && window.setPrintStyles(null)");
                }
            });

            if (!success)
            {
                await ShowMessageAsync("PDF Export Failed", "WebView2 could not write the PDF file. Check that the location is writable and try again.");
                return null;
            }
            return file;
        }

        private async Task<StorageFile?> ExportHtmlAsync()
        {
            var file = await PickExportFileAsync(ExportFormat.Html);
            if (file == null) return null;

            string? documentJson = null;
            await WithLightExportRenderAsync(async () =>
            {
                var result = await PreviewBrowser.CoreWebView2.ExecuteScriptAsync("window.getExportDocument ? window.getExportDocument() : ''");
                documentJson = JsonSerializer.Deserialize<string>(result);
            });

            if (string.IsNullOrEmpty(documentJson))
            {
                await ShowMessageAsync("HTML Export Failed", "The rendered document could not be read from the preview.");
                return null;
            }

            string bodyHtml, css;
            bool mermaidOnly;
            using (var document = JsonDocument.Parse(documentJson))
            {
                var root = document.RootElement;
                bodyHtml = root.TryGetProperty("html", out var html) ? html.GetString() ?? string.Empty : string.Empty;
                css = root.TryGetProperty("css", out var cssElement) ? cssElement.GetString() ?? string.Empty : string.Empty;
                mermaidOnly = root.TryGetProperty("mermaidOnly", out var mode) && mode.ValueKind == JsonValueKind.True;
            }

            var title = _tabService.ActiveTab?.FileName ?? "Document";
            var standalone = await Task.Run(() => DocumentExportService.BuildStandaloneHtml(
                title, bodyHtml, css, mermaidOnly, LoadImageForEmbedding));

            await FileIO.WriteTextAsync(file, standalone, Windows.Storage.Streams.UnicodeEncoding.Utf8);
            return file;
        }

        private static byte[]? LoadImageForEmbedding(string path)
        {
            try
            {
                var info = new FileInfo(path);
                if (!info.Exists || info.Length == 0 || info.Length > MaxEmbeddedImageBytes) return null;
                return File.ReadAllBytes(path);
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is ArgumentException || ex is NotSupportedException)
            {
                return null;
            }
        }

        /// <summary>
        /// Runs <paramref name="action"/> with the whole document rendered in the light palette
        /// (every deferred diagram included, also while the preview panel is hidden), then
        /// restores the app theme and the preview scroll position.
        /// </summary>
        private async Task WithLightExportRenderAsync(Func<Task> action)
        {
            var activeId = _tabService.ActiveTab?.Id ?? Guid.Empty;
            await SaveTabScrollPositionAsync(activeId);

            // Theme Studio: exports use the preset's export variant (light, except Dark-mode presets)
            var exportPreset = CurrentExportThemeConfig;
            var previewPreset = CurrentPreviewThemeConfig;
            var swapPreset = exportPreset.Signature != previewPreset.Signature;

            var needsRerender = _isDarkTheme || !IsPreviewVisible || _previewRenderDeferred || swapPreset;
            var restoreTheme = _isDarkTheme;
            _previewThemeOverride = ThemeMode.Light;
            _forcePreviewRenderForExport = true;
            try
            {
                if (needsRerender)
                {
                    await PreviewBrowser.ExecuteScriptAsync("window.setAppTheme && window.setAppTheme('light')");
                    if (swapPreset) await PushDiagramThemePresetAsync(PreviewBrowser, exportPreset);
                    _lastPreviewedCode = null;
                    await UpdatePreview();
                    await WaitForRenderIdleAsync(ExportRenderTimeout);
                }
                else
                {
                    await WaitForRenderIdleAsync(ExportRenderTimeout);
                }

                await EnsureAllDiagramsRenderedAsync();
                await action();
            }
            finally
            {
                _previewThemeOverride = null;
                _forcePreviewRenderForExport = false;
                if (swapPreset)
                {
                    await PushDiagramThemePresetAsync(PreviewBrowser, previewPreset);
                }
                if (restoreTheme || swapPreset)
                {
                    await PreviewBrowser.ExecuteScriptAsync($"window.setAppTheme && window.setAppTheme('{(restoreTheme ? "dark" : "light")}')");
                    _lastPreviewedCode = null;
                    await UpdatePreview();
                    await WaitForRenderIdleAsync(TimeSpan.FromSeconds(5));
                    await RestoreTabScrollPosition();
                }
            }
        }

        /// <summary>Waits until the latest render request has completed (or failed), up to <paramref name="timeout"/>.</summary>
        private async Task<bool> WaitForRenderIdleAsync(TimeSpan timeout)
        {
            var deadline = Environment.TickCount64 + (long)timeout.TotalMilliseconds;
            while (_renderTracker.LastCompletedRenderId < _renderTracker.LatestRenderId)
            {
                if (_isClosed || Environment.TickCount64 > deadline)
                {
                    _logger.LogWarning("Timed out waiting for the preview to finish rendering before export");
                    return false;
                }
                await Task.Delay(50);
            }
            return true;
        }

        #endregion

        #region Diagram SVG / PNG

        /// <summary>The hovered (or first) diagram as standalone SVG XML; empty when there is none.</summary>
        private async Task<string> GetExportSvgAsync()
        {
            await EnsureAllDiagramsRenderedAsync();
            var json = await PreviewBrowser.CoreWebView2.ExecuteScriptAsync(
                "window.getExportSvg ? window.getExportSvg() : (window.getSvg ? window.getSvg() : '')");
            return JsonSerializer.Deserialize<string>(json) ?? string.Empty;
        }

        private async Task<StorageFile?> ExportDiagramSvgAsync()
        {
            var svg = await GetExportSvgAsync();
            if (string.IsNullOrEmpty(svg))
            {
                await ShowMessageAsync("Export Diagram", "There is no rendered diagram to export.");
                return null;
            }

            var file = await PickExportFileAsync(ExportFormat.Svg);
            if (file == null) return null;

            var modifiedSvg = _exportService.AddBackgroundToSvg(svg, DiagramExportBackgroundHex);
            await FileIO.WriteTextAsync(file, modifiedSvg, Windows.Storage.Streams.UnicodeEncoding.Utf8);
            _logger.LogInformation($"SVG exported to {file.Path} ({modifiedSvg.Length} characters)");
            return file;
        }

        private async Task<StorageFile?> ExportDiagramPngAsync(float? requestedScale)
        {
            var scale = requestedScale ?? await AskPngScaleAsync();
            if (scale == null) return null;
            var effectiveScale = DocumentExportService.ClampPngScale(scale.Value);
            _lastPngScale = effectiveScale;

            var svg = await GetExportSvgAsync();
            if (string.IsNullOrEmpty(svg))
            {
                await ShowMessageAsync("Export Diagram", "There is no rendered diagram to export.");
                return null;
            }

            var file = await PickExportFileAsync(ExportFormat.Png);
            if (file == null) return null;

            // Primary path: vector rasterization at the target resolution (crisp at 2x/3x)
            var pngBytes = await _diagramExportService.RasterizeSvgToPngAsync(svg, effectiveScale, DiagramExportBackgroundHex);
            if (pngBytes.Length > 0)
            {
                await _exportService.SavePngAsync(file.Path, pngBytes);
                return file;
            }

            _logger.LogWarning("Vector PNG rasterization failed; falling back to a preview screenshot");
            return await ExportPngScreenshotFallbackAsync(file, effectiveScale) ? file : null;
        }

        /// <summary>Shows the scale dialog (Custom…); null if cancelled.</summary>
        private async Task<float?> AskPngScaleAsync()
        {
            ScaleNumberBox.Value = DocumentExportService.ClampPngScale(_lastPngScale);
            PngExportDialog.XamlRoot = this.Content.XamlRoot;
            PngExportDialog.RequestedTheme = DialogTheme;
            var result = await PngExportDialog.ShowAsync();
            if (result != ContentDialogResult.Primary) return null;

            var value = ScaleNumberBox.Value;
            return double.IsFinite(value) && value > 0 ? (float)value : DocumentExportService.DefaultPngScale;
        }

        /// <summary>Fallback when the SVG can't be rasterized: a screenshot of the preview, resampled.</summary>
        private async Task<bool> ExportPngScreenshotFallbackAsync(StorageFile file, float scale)
        {
            try
            {
                using var stream = new MemoryStream();
                await PreviewBrowser.CoreWebView2.CapturePreviewAsync(CoreWebView2CapturePreviewImageFormat.Png, stream.AsRandomAccessStream());
                stream.Position = 0;

                using var fileStream = await file.OpenStreamForWriteAsync();
                fileStream.SetLength(0);
                if (System.Math.Abs(scale - 1.0f) > 0.01f)
                {
                    using var originalBitmap = SKBitmap.Decode(stream);
                    var newWidth = System.Math.Max(1, (int)(originalBitmap.Width * scale));
                    var newHeight = System.Math.Max(1, (int)(originalBitmap.Height * scale));
                    using var scaledBitmap = originalBitmap.Resize(new SKImageInfo(newWidth, newHeight), SKFilterQuality.High);
                    using var data = scaledBitmap.Encode(SKEncodedImageFormat.Png, 100);
                    data.SaveTo(fileStream);
                }
                else
                {
                    await stream.CopyToAsync(fileStream);
                }
                return true;
            }
            catch (Exception ex)
            {
                _logger.LogError($"Screenshot PNG export failed: {ex.Message}", ex);
                await ShowMessageAsync("PNG Export Failed", $"The diagram could not be exported:\n{ex.Message}");
                return false;
            }
        }

        /// <summary>
        /// Background of single-diagram SVG / PNG exports (rendered by the preview): the preview
        /// background, or the active Theme Studio preset's diagram background.
        /// </summary>
        private string DiagramExportBackgroundHex =>
            CurrentPreviewThemeConfig.IsDefaultTheme ? PreviewBackgroundHex : CurrentPreviewThemeConfig.Background;

        private string AddBackgroundToSvg(string svgContent)
        {
            return _exportService.AddBackgroundToSvg(svgContent, DiagramExportBackgroundHex);
        }

        /// <summary>Hover toolbar "Download PNG" on a diagram: vector-rasterized at the last PNG scale.</summary>
        private async Task ExportDiagramAsPngAsync(string svgContent)
        {
            try
            {
                var savePicker = new FileSavePicker();
                WinRT_InterOp.InitializeWithWindow(savePicker, this);

                savePicker.SettingsIdentifier = "ExportDiagram";
                savePicker.SuggestedStartLocation = PickerLocationId.PicturesLibrary;
                savePicker.FileTypeChoices.Add(ExportFormats.FileTypeLabel(ExportFormat.Png), new List<string>() { ".png" });
                savePicker.SuggestedFileName = DocumentExportService.GetSuggestedFileName(_tabService.ActiveTab?.FilePath, ExportFormat.Png, _currentContentType);

                var file = await savePicker.PickSaveFileAsync();
                if (file == null) return;

                var pngBytes = await _diagramExportService.RasterizeSvgToPngAsync(svgContent, DocumentExportService.ClampPngScale(_lastPngScale), DiagramExportBackgroundHex);
                if (pngBytes.Length == 0)
                {
                    _logger.LogWarning("Diagram PNG export produced empty output — SVG may be invalid.");
                    await ShowMessageAsync("PNG Export Failed", "The diagram could not be rasterized.");
                    return;
                }

                await _exportService.SavePngAsync(file.Path, pngBytes);
                ShowStatusNote($"Exported to {file.Name}", folderToOpen: Path.GetDirectoryName(file.Path));
            }
            catch (Exception ex)
            {
                _logger.LogError($"Failed to export diagram as PNG: {ex.Message}", ex);
            }
        }

        #endregion

        #endregion

        #region Mermaid Update

        private async Task CheckForMermaidUpdatesAsync()
        {
            await Task.Delay(TimeSpan.FromSeconds(5));
            // C9: the Microsoft Store edition never downloads Mermaid.js; new versions ship with Store updates.
            if (!MermaidDiagramApp.Services.DistributionPolicy.Current.AllowsMermaidRuntimeUpdates) return;

            try
            {
                if (_isClosed) return;

                // Automatic check: at most once per 24 hours (timestamp persisted in settings),
                // using the small npm "latest" manifest. Returns null when not due.
                var versionInfo = await _mermaidUpdateService.ThrottledCheckForUpdatesAsync();
                if (versionInfo == null)
                {
                    _logger.LogDebug("Mermaid update check skipped (already checked within 24 hours)");
                    return;
                }

                _logger.LogInformation($"Mermaid update check: Current={versionInfo.CurrentVersion}, Latest={versionInfo.LatestVersion}, UpdateAvailable={versionInfo.UpdateAvailable}");

                DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Normal, () =>
                {
                    try
                    {
                        if (UpdateInfoBar == null)
                        {
                            _logger.LogError("Error: UpdateInfoBar is null");
                            return;
                        }

                        if (UpdateInfoBar.ActionButton is Button button)
                        {
                            if (versionInfo.UpdateAvailable)
                            {
                                _logger.LogInformation("Showing update notification in UI");
                                button.Visibility = Visibility.Visible;
                                button.IsEnabled = true;
                                UpdateInfoBar.Message = $"A new version of Mermaid.js ({versionInfo.LatestVersion}) is available. You are using version {versionInfo.CurrentVersion}.";
                                UpdateInfoBar.Severity = InfoBarSeverity.Informational;
                                UpdateInfoBar.IsOpen = true;
                            }
                            else
                            {
                                _logger.LogInformation("No update available, hiding notification");
                                button.Visibility = Visibility.Collapsed;
                                UpdateInfoBar.IsOpen = false;
                            }
                        }
                        else
                        {
                            _logger.LogWarning("Warning: Update button not found in UpdateInfoBar");
                        }
                    }
                    catch (Exception ex)
                    {
                        _logger.LogError($"Error updating UI: {ex.Message}", ex);
                    }
                });
            }
            catch (Exception ex)
            {
                _logger.LogError($"Failed to check for Mermaid.js updates: {ex.Message}", ex);
                DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Normal, () =>
                {
                    if (UpdateInfoBar?.ActionButton is Button button)
                    {
                        button.Visibility = Visibility.Collapsed;
                        UpdateInfoBar.IsOpen = false;
                    }
                });
            }
        }

        private async void UpdateMermaid_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                if (UpdateInfoBar.ActionButton is Button updateButton)
                {
                    updateButton.IsEnabled = false;
                }
                UpdateInfoBar.Message = "Updating Mermaid.js...";
                UpdateInfoBar.Severity = InfoBarSeverity.Informational;

                var versionInfo = await _mermaidUpdateService.CheckForUpdatesAsync();

                if (string.IsNullOrEmpty(versionInfo.LatestVersion))
                {
                    ShowUpdateError("Could not determine the latest version.");
                    return;
                }

                var success = await _mermaidUpdateService.DownloadAndInstallUpdateAsync(versionInfo.LatestVersion);

                if (!success)
                {
                    ShowUpdateError("Failed to download and install the update.");
                    return;
                }

                _logger.LogInformation($"Mermaid.js {versionInfo.LatestVersion} installed to Data\\Mermaid");

                // Only the HTTP disk cache can hold the old mermaid.min.js; cookies, local
                // storage and other user data are left untouched.
                if (PreviewBrowser?.CoreWebView2 != null)
                {
                    try
                    {
                        await PreviewBrowser.CoreWebView2.Profile.ClearBrowsingDataAsync(CoreWebView2BrowsingDataKinds.DiskCache);
                        _logger.LogInformation("Cleared WebView2 disk cache");
                    }
                    catch (Exception ex)
                    {
                        _logger.LogWarning($"Failed to clear WebView2 disk cache: {ex.Message}");
                    }
                }

                // The new Mermaid.js is mapped at startup: ask before restarting if work would be lost
                if (!await ConfirmRestartWithUnsavedChangesAsync(versionInfo.LatestVersion))
                {
                    UpdateInfoBar.Message = $"Mermaid.js {versionInfo.LatestVersion} is installed and will be used the next time you start the app.";
                    UpdateInfoBar.Severity = InfoBarSeverity.Success;
                    UpdateInfoBar.IsOpen = true;
                    if (UpdateInfoBar.ActionButton is Button laterButton)
                    {
                        laterButton.Visibility = Visibility.Collapsed;
                    }
                    return;
                }

                UpdateInfoBar.Message = $"Mermaid.js has been successfully updated to version {versionInfo.LatestVersion}. Restarting application...";
                UpdateInfoBar.Severity = InfoBarSeverity.Success;
                UpdateInfoBar.IsOpen = true;

                // Let the message render before the window goes away
                await Task.Delay(1000);

                // The restarted app reopens the same tabs and layout
                SaveSessionNow();
                SaveViewLayout(captureSplitWidths: true);
                _closeConfirmed = true;

                _logger.LogInformation("Restarting application to apply Mermaid.js update...");
                LoggingService.Instance.Flush(TimeSpan.FromSeconds(2));
                var failure = AppInstance.Restart("");
                _logger.LogWarning($"Automatic restart failed ({failure}); exiting");
                Application.Current.Exit();
            }
            catch (Exception ex)
            {
                _logger.LogError($"Failed to update Mermaid.js: {ex.Message}", ex);
                ShowUpdateError($"Update failed: {ex.Message}");
            }
        }

        private void ShowUpdateError(string message)
        {
            UpdateInfoBar.Message = message;
            UpdateInfoBar.Severity = InfoBarSeverity.Error;
            if (UpdateInfoBar.ActionButton is Button button)
            {
                button.IsEnabled = true;
            }
        }

        /// <summary>
        /// Returns true when the app may restart now: either nothing is unsaved, or the user chose
        /// "Restart Now" after being warned which documents have unsaved changes.
        /// </summary>
        private async Task<bool> ConfirmRestartWithUnsavedChangesAsync(string version)
        {
            SyncEditorToActiveTab();

            var unsaved = _tabService.Tabs.Where(t => t.IsDirty).Select(t => t.FileName).ToList();
            if (_isBuilderVisible && DiagramCanvasControl?.ViewModel.HasUnsavedChanges == true)
            {
                unsaved.Add("Diagram Builder");
            }

            if (unsaved.Count == 0)
            {
                return true;
            }

            var dialog = new ContentDialog
            {
                RequestedTheme = DialogTheme,
                Title = "Restart to Apply Mermaid.js Update",
                Content = $"Mermaid.js {version} is installed. Restarting now will discard unsaved changes in:\n\n"
                    + string.Join("\n", unsaved.Select(name => "• " + name))
                    + "\n\nSave your work first, or restart later to use the new version.",
                PrimaryButtonText = "Restart Now",
                CloseButtonText = "Later",
                DefaultButton = ContentDialogButton.Close,
                XamlRoot = this.Content.XamlRoot
            };

            var result = await dialog.ShowAsync();
            _logger.LogInformation($"Unsaved changes in {unsaved.Count} document(s); user chose {(result == ContentDialogResult.Primary ? "restart now" : "restart later")}");
            return result == ContentDialogResult.Primary;
        }

        #endregion

        #region About and Log Handlers

        private async void About_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                await ShowAboutDialogAsync();
            }
            catch (Exception ex)
            {
                _logger.LogError($"Failed to show About dialog: {ex.Message}", ex);
            }
        }

        private async Task ShowAboutDialogAsync()
        {
            string versionString;
            string installDateString;

            if (MermaidDiagramApp.Services.AppEnvironment.IsPackaged)
            {
                var package = Windows.ApplicationModel.Package.Current;
                var version = package.Id.Version;
                versionString = $"Version {version.Major}.{version.Minor}.{version.Build}";
                installDateString = $"Installed: {package.InstalledDate.ToLocalTime():yyyy-MM-dd HH:mm:ss}";
            }
            else
            {
                // Portable mode: derive the version from the assembly and the install date
                // from the executable's last-write time.
                var asmVersion = System.Reflection.Assembly.GetExecutingAssembly().GetName().Version
                                 ?? new Version(1, 0, 0, 0);
                versionString = $"Version {asmVersion.Major}.{asmVersion.Minor}.{asmVersion.Build}";
                try
                {
                    var exePath = System.Diagnostics.Process.GetCurrentProcess().MainModule?.FileName
                                  ?? System.Reflection.Assembly.GetExecutingAssembly().Location;
                    var installDate = System.IO.File.GetLastWriteTime(exePath);
                    installDateString = $"Installed: {installDate:yyyy-MM-dd HH:mm:ss}";
                }
                catch
                {
                    installDateString = "Installed: (portable)";
                }
            }

            string mermaidVersionString;
            try
            {
                // Prefer what the renderer actually loaded; otherwise what it is configured to load
                var location = _mermaidLocation ?? await Task.Run(() => _mermaidUpdateService.ResolveMermaidScript(allowUserData: MermaidDiagramApp.Services.DistributionPolicy.Current.AllowsMermaidRuntimeUpdates));
                var version = _loadedMermaidVersion ?? location.DisplayVersion;
                var source = _loadedMermaidSource ?? location.SourceName;
                mermaidVersionString = $"Mermaid.js Version: {version} ({source})";
                _logger.LogInformation($"Mermaid version: {version} ({source})");
            }
            catch (Exception ex)
            {
                _logger.LogError($"Error determining Mermaid.js version: {ex.Message}", ex);
                mermaidVersionString = "Mermaid.js Version: Error checking version";
            }

            string markdownVersionString = "markdown-it Version: Checking...";
            try
            {
                if (_isWebViewReady && PreviewBrowser?.CoreWebView2 != null)
                {
                    var markdownVersionJson = await PreviewBrowser.CoreWebView2.ExecuteScriptAsync(
                        "window.md && window.md.constructor && window.md.constructor.version ? window.md.constructor.version : 'Unknown'");
                    var markdownVersion = System.Text.Json.JsonSerializer.Deserialize<string>(markdownVersionJson);
                    
                    if (!string.IsNullOrEmpty(markdownVersion) && markdownVersion != "Unknown")
                    {
                        markdownVersionString = $"markdown-it Version: {markdownVersion}";
                    }
                    else
                    {
                        markdownVersionString = "markdown-it Version: 13.0.1";
                    }
                }
                else
                {
                    markdownVersionString = "markdown-it Version: 13.0.1";
                }
            }
            catch (Exception ex)
            {
                _logger.LogError($"Error determining markdown-it version: {ex.Message}", ex);
                markdownVersionString = "markdown-it Version: 13.0.1";
            }

            string katexVersionString = "KaTeX Version: Checking...";
            try
            {
                string katexVersion = string.Empty;

                if (_isWebViewReady && PreviewBrowser?.CoreWebView2 != null)
                {
                    var katexVersionJson = await PreviewBrowser.CoreWebView2.ExecuteScriptAsync(
                        "window.katex && window.katex.version ? window.katex.version : 'Unknown'");
                    var runtimeVersion = System.Text.Json.JsonSerializer.Deserialize<string>(katexVersionJson);

                    if (!string.IsNullOrEmpty(runtimeVersion) && runtimeVersion != "Unknown")
                    {
                        katexVersion = runtimeVersion;
                    }
                }

                if (string.IsNullOrWhiteSpace(katexVersion))
                {
                    // Fall back to the bundled katex-version.txt shipped in the package Assets.
                    var assetsPath = MermaidDiagramApp.Services.AppEnvironment.AssetsPath;
                    var katexVersionFile = await StorageFile.GetFileFromPathAsync(Path.Combine(assetsPath, "katex-version.txt"));
                    var fileContents = await FileIO.ReadTextAsync(katexVersionFile);
                    katexVersion = fileContents?.Trim() ?? string.Empty;
                }

                katexVersionString = string.IsNullOrWhiteSpace(katexVersion)
                    ? "KaTeX Version: 0.16.9"
                    : $"KaTeX Version: {katexVersion}";
                _logger.LogInformation($"KaTeX version: {katexVersion}");
            }
            catch (Exception ex)
            {
                _logger.LogError($"Error determining KaTeX version: {ex.Message}", ex);
                katexVersionString = "KaTeX Version: 0.16.9";
            }

            // v1.9: edition line ("Microsoft Store edition" / "Standalone edition").
            VersionTextBlock.Text = $"{versionString} · {MermaidDiagramApp.Services.DistributionPolicy.Current.EditionLabel}";
            InstallDateTextBlock.Text = installDateString;
            MermaidVersionTextBlock.Text = mermaidVersionString;
            MarkdownVersionTextBlock.Text = markdownVersionString;
            KatexVersionTextBlock.Text = katexVersionString;

            AboutDialog.XamlRoot = this.Content.XamlRoot;
            AboutDialog.RequestedTheme = DialogTheme;
            await AboutDialog.ShowAsync();
        }

        private async void OpenLogFile_Click(object sender, RoutedEventArgs e)
        {
            var provider = LoggingService.Instance.LogFileProvider;
            if (provider == null)
            {
                _logger.LogWarning("Log file provider is not available.");
                await ShowMessageAsync("Logs unavailable", "Logging has not been initialised yet. Please try again after restarting the application.");
                return;
            }

            try
            {
                Directory.CreateDirectory(provider.LogsDirectory);

                if (!File.Exists(provider.CurrentLogFilePath))
                {
                    using (File.Create(provider.CurrentLogFilePath)) { }
                }

                var storageFile = await StorageFile.GetFileFromPathAsync(provider.CurrentLogFilePath);
                var launched = await Windows.System.Launcher.LaunchFileAsync(storageFile);
                if (!launched)
                {
                    _logger.LogWarning("Windows failed to open the log file automatically.");
                    await ShowMessageAsync("Open Log File", "Windows could not open the log file automatically. It is located in the Logs folder inside the app's LocalState.");
                }
            }
            catch (Exception ex)
            {
                _logger.LogError($"Failed to open log file: {ex.Message}", ex);
                await ShowMessageAsync("Open Log File Failed", $"Could not open the log file.\n\n{ex.Message}");
            }
        }

        private async void OpenLogFolder_Click(object sender, RoutedEventArgs e)
        {
            var provider = LoggingService.Instance.LogFileProvider;
            if (provider == null)
            {
                _logger.LogWarning("Log file provider is not available.");
                await ShowMessageAsync("Logs unavailable", "Logging has not been initialised yet. Please try again after restarting the application.");
                return;
            }

            try
            {
                Directory.CreateDirectory(provider.LogsDirectory);

                var storageFolder = await StorageFolder.GetFolderFromPathAsync(provider.LogsDirectory);
                var launched = await Windows.System.Launcher.LaunchFolderAsync(storageFolder);
                if (!launched)
                {
                    _logger.LogWarning("Windows failed to open the log folder automatically.");
                    await ShowMessageAsync("Open Log Folder", "Windows could not open the log folder automatically. Please browse to the folder manually.");
                }
            }
            catch (Exception ex)
            {
                _logger.LogError($"Failed to open log folder: {ex.Message}", ex);
                await ShowMessageAsync("Open Log Folder Failed", $"Could not open the log folder.\n\n{ex.Message}");
            }
        }

        #endregion
    }
}
