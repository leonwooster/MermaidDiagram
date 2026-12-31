// MainWindow.Clipboard.cs
// Partial class for MainWindow containing the "Copy as Image" click handler, capture
// orchestration, the per-diagram Copy PNG (2x) / Copy SVG actions (preview hover toolbar and
// Edit menu; logic in DiagramClipboardHelper), and the status bar auto-dismiss timer. v1.6: Edit >
// Copy Diagram Image (High-DPI) / Ctrl+Shift+C copies the diagram most in view as a 2x/3x/4x PNG
// (optionally transparent) or SVG per the High-DPI Copy Options (DiagramCopySettingsService);
// pure Markdown with no diagram keeps the v1.5 viewport capture.

using System;
using System.IO;
using System.Threading.Tasks;
using Microsoft.UI.Xaml;
using Microsoft.Web.WebView2.Core;
using MermaidDiagramApp.Services;
using MermaidDiagramApp.Services.Logging;

namespace MermaidDiagramApp
{
    public sealed partial class MainWindow
    {
        private DispatcherTimer? _clipboardStatusTimer;
        private CopyAsImageOrchestrator? _copyOrchestrator;

        private CopyAsImageOrchestrator CopyOrchestrator =>
            _copyOrchestrator ??= new CopyAsImageOrchestrator(_clipboardService, _logger);

        private async void CopyAsImage_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                await ExecuteCopyAsImageAsync();
            }
            catch (Exception ex)
            {
                _logger.LogError($"Copy as image failed: {ex.Message}", ex);
            }
        }

        private async Task ExecuteCopyAsImageAsync()
        {
            // 1. A rendered diagram: the page posts its SVG back (copyPng / copySvg) and the pending
            // request routes it to CopyDiagramWithOptionsAsync with the High-DPI Copy Options
            var settings = _diagramCopySettings.Load();
            if (_isWebViewReady && PreviewBrowser?.CoreWebView2 != null)
            {
                _pendingCopyRequestTicks = DateTime.UtcNow.Ticks;
                var formatName = settings.Format == DiagramClipboardFormat.Svg ? "svg" : "png";
                string found;
                try
                {
                    found = await PreviewBrowser.CoreWebView2.ExecuteScriptAsync(
                        $"window.copyDiagram ? window.copyDiagram('{formatName}') : false");
                }
                catch (Exception ex)
                {
                    _logger.LogDebug($"copyDiagram failed, falling back to a viewport capture: {ex.Message}");
                    found = "false";
                }
                if (found == "true") return;
                _pendingCopyRequestTicks = 0;
            }

            // 2. No diagram (pure Markdown): the v1.5 viewport capture
            var message = await CopyOrchestrator.ExecuteAsync(
                PreviewBrowser?.CoreWebView2 != null,
                CodeEditor.Text,
                CapturePngAsync);

            ShowClipboardStatus(message);
        }

        private readonly DiagramCopySettingsService _diagramCopySettings = ResolveAppService<DiagramCopySettingsService>() ?? new DiagramCopySettingsService();

        /// <summary>Set (UTC ticks) when Copy Diagram Image asked the page for its SVG; 0 = none pending.</summary>
        private long _pendingCopyRequestTicks;

        private static readonly TimeSpan PendingCopyRequestTimeout = TimeSpan.FromSeconds(15);

        /// <summary>
        /// True (once) when a copyPng / copySvg message answers Copy Diagram Image; the hover toolbar's
        /// own buttons keep the v1.5 behaviour (2x on white).
        /// </summary>
        private bool TryTakePendingCopyRequest()
        {
            var ticks = System.Threading.Interlocked.Exchange(ref _pendingCopyRequestTicks, 0);
            return ticks != 0 && DateTime.UtcNow - new DateTime(ticks, DateTimeKind.Utc) < PendingCopyRequestTimeout;
        }

        /// <summary>Copies <paramref name="svgContent"/> per the High-DPI Copy Options.</summary>
        private async Task CopyDiagramWithOptionsAsync(string svgContent)
        {
            var settings = _diagramCopySettings.Load();
            try
            {
                var result = settings.Format == DiagramClipboardFormat.Svg
                    ? await DiagramClipboard.CopySvgAsync(svgContent)
                    : await DiagramClipboard.CopyPngAsync(svgContent, settings.Scale, settings.Transparent);
                ShowToast(result.Message);
            }
            catch (Exception ex)
            {
                _logger.LogError($"High-DPI copy failed: {ex.Message}", ex);
                ShowToast(DiagramClipboardHelper.GetStatusMessage(settings.Format, success: false));
            }
        }

        /// <summary>Checks the High-DPI Copy Options items from the saved settings.</summary>
        private void InitializeCopyOptions()
        {
            try
            {
                SyncCopyOptionsMenu(_diagramCopySettings.Load());
            }
            catch (Exception ex)
            {
                _logger.LogDebug($"Copy options not loaded: {ex.Message}");
            }
        }

        private void SyncCopyOptionsMenu(DiagramCopySettings settings)
        {
            var scale = (int)System.Math.Round(settings.Scale);
            CopyScale2xMenuItem.IsChecked = scale <= 2;
            CopyScale3xMenuItem.IsChecked = scale == 3;
            CopyScale4xMenuItem.IsChecked = scale >= 4;
            CopyTransparentMenuItem.IsChecked = settings.Transparent;
            CopyFormatPngMenuItem.IsChecked = settings.Format != DiagramClipboardFormat.Svg;
            CopyFormatSvgMenuItem.IsChecked = settings.Format == DiagramClipboardFormat.Svg;
        }

        /// <summary>Edit > High-DPI Copy Options: Tag = scale:2|scale:3|scale:4|transparent|format:png|format:svg.</summary>
        private void CopyImageOption_Click(object sender, RoutedEventArgs e)
        {
            var tag = (sender as FrameworkElement)?.Tag as string;
            var settings = _diagramCopySettings.Load();
            settings = tag switch
            {
                "scale:2" => settings with { Scale = 2f },
                "scale:3" => settings with { Scale = 3f },
                "scale:4" => settings with { Scale = 4f },
                "transparent" => settings with { Transparent = CopyTransparentMenuItem.IsChecked },
                "format:png" => settings with { Format = DiagramClipboardFormat.Png },
                "format:svg" => settings with { Format = DiagramClipboardFormat.Svg },
                _ => settings
            };
            _diagramCopySettings.Save(settings);
            SyncCopyOptionsMenu(settings);
            ShowToast(DescribeCopyOptions(settings));
        }

        /// <summary>"Copy: 3x PNG, transparent" / "Copy: SVG".</summary>
        private static string DescribeCopyOptions(DiagramCopySettings settings) =>
            settings.Format == DiagramClipboardFormat.Svg
                ? "Copy: SVG"
                : $"Copy: {DiagramClipboardHelper.FormatScale(settings.Scale)} PNG{(settings.Transparent ? ", transparent" : string.Empty)}";

        private async Task<byte[]> CapturePngAsync()
        {
            // Off-screen diagrams render lazily; make sure every diagram exists before capture
            await EnsureAllDiagramsRenderedAsync();

            // For Mermaid diagrams, extract the SVG and rasterize it to get a clean diagram image
            // (not a viewport screenshot). Fall back to CapturePreviewAsync for Markdown content
            // or if SVG extraction fails.
            if (_currentContentType == Models.ContentType.Mermaid)
            {
                try
                {
                    var pngData = await CapturePngViaSvgAsync();
                    if (pngData.Length > 0)
                        return pngData;
                }
                catch (Exception ex)
                {
                    _logger.LogWarning($"SVG extraction failed, falling back to viewport capture: {ex.Message}");
                }
            }

            // Viewport capture for Markdown content or as fallback
            try
            {
                using var stream = new MemoryStream();
                await PreviewBrowser.CoreWebView2.CapturePreviewAsync(
                    CoreWebView2CapturePreviewImageFormat.Png,
                    stream.AsRandomAccessStream());
                return stream.ToArray();
            }
            catch (Exception ex)
            {
                _logger.LogWarning($"CapturePreviewAsync failed, falling back to SVG: {ex.Message}");
                return await CapturePngViaSvgAsync();
            }
        }

        private DiagramClipboardHelper? _diagramClipboard;

        private DiagramClipboardHelper DiagramClipboard =>
            _diagramClipboard ??= new DiagramClipboardHelper(
                _clipboardService,
                (svg, scale, defaultBackground) =>
                {
                    // A Theme Studio preset paints its own diagram background; the default stays white.
                    // A transparent High-DPI copy keeps no background at all.
                    var background = defaultBackground == DiagramExportService.TransparentBackground || CurrentPreviewThemeConfig.IsDefaultTheme
                        ? defaultBackground
                        : CurrentPreviewThemeConfig.Background;
                    return _diagramExportService.RasterizeSvgToPngAsync(svg, scale, background);
                },
                _logger);

        /// <summary>
        /// Copies one diagram to the clipboard: PNG rasterized from the (light-theme) vector SVG at
        /// 2x on white, or the SVG markup itself. Shows "Diagram copied as PNG / SVG" briefly.
        /// </summary>
        private async Task CopyDiagramToClipboardAsync(string svgContent, DiagramClipboardFormat format)
        {
            try
            {
                var result = format == DiagramClipboardFormat.Png
                    ? await DiagramClipboard.CopyPngAsync(svgContent)
                    : await DiagramClipboard.CopySvgAsync(svgContent);
                ShowToast(result.Message);
            }
            catch (Exception ex)
            {
                _logger.LogError($"Copy diagram failed: {ex.Message}", ex);
                ShowToast(DiagramClipboardHelper.GetStatusMessage(format, success: false));
            }
        }

        private async void CopyDiagramPng_Click(object sender, RoutedEventArgs e) =>
            await RequestDiagramCopyAsync(DiagramClipboardFormat.Png);

        private async void CopyDiagramSvg_Click(object sender, RoutedEventArgs e) =>
            await RequestDiagramCopyAsync(DiagramClipboardFormat.Svg);

        /// <summary>
        /// Edit > Copy Diagram as PNG / SVG: asks the preview for the diagram most in view (the
        /// page posts it back as a 'diagramAction' message, exactly like its hover buttons).
        /// </summary>
        private async Task RequestDiagramCopyAsync(DiagramClipboardFormat format)
        {
            try
            {
                if (!_isWebViewReady || PreviewBrowser?.CoreWebView2 == null)
                {
                    ShowToast("Preview is not ready yet");
                    return;
                }

                var formatName = format == DiagramClipboardFormat.Png ? "png" : "svg";
                var found = await PreviewBrowser.CoreWebView2.ExecuteScriptAsync(
                    $"window.copyDiagram ? window.copyDiagram('{formatName}') : false");
                if (found != "true")
                {
                    ShowToast(DiagramClipboardHelper.NoDiagramMessage);
                }
            }
            catch (Exception ex)
            {
                _logger.LogError($"Copy diagram request failed: {ex.Message}", ex);
                ShowToast(DiagramClipboardHelper.GetStatusMessage(format, success: false));
            }
        }

        /// <summary>Enables Edit > Copy Diagram as PNG / SVG while the preview shows a diagram.</summary>
        private void UpdateDiagramCopyCommands(bool hasDiagram)
        {
            CopyDiagramPngMenuItem.IsEnabled = hasDiagram;
            CopyDiagramSvgMenuItem.IsEnabled = hasDiagram;
            ExpandDiagramLightboxMenuItem.IsEnabled = hasDiagram;
        }

        /// <summary>
        /// View > Expand Diagram Lightbox: opens the diagram most in view in the preview's pan / zoom
        /// lightbox (its Copy PNG / Copy SVG buttons post the same 'diagramAction' messages as the
        /// hover toolbar, handled by HandleDiagramAction).
        /// </summary>
        private async void ExpandDiagramLightbox_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                if (!_isWebViewReady || PreviewBrowser?.CoreWebView2 == null)
                {
                    ShowToast("Preview is not ready yet");
                    return;
                }
                if (!IsPreviewVisible)
                {
                    SetPanelLayoutMode(PanelLayoutMode.Split);
                }

                var opened = await PreviewBrowser.CoreWebView2.ExecuteScriptAsync(
                    "window.openPrimaryDiagramLightbox ? window.openPrimaryDiagramLightbox() : false");
                if (opened != "true")
                {
                    ShowToast("No rendered diagram to expand");
                    return;
                }
                PreviewBrowser.Focus(FocusState.Programmatic);
            }
            catch (Exception ex)
            {
                _logger.LogError($"Open diagram lightbox failed: {ex.Message}", ex);
            }
        }

        /// <summary>
        /// Rasterizes SVG to PNG with a white background, suitable for clipboard/paste.
        /// </summary>
        private Task<byte[]> RasterizeSvgWithWhiteBackgroundAsync(string svgContent, float scale = 2.0f)
        {
            if (string.IsNullOrEmpty(svgContent))
                return Task.FromResult(Array.Empty<byte>());

            return Task.Run(() =>
            {
                try
                {
                    // Add white background rect to the SVG
                    var svgWithBg = AddWhiteBackgroundToSvg(svgContent);

                    using var svg = new Svg.Skia.SKSvg();
                    using var stream = new MemoryStream(System.Text.Encoding.UTF8.GetBytes(svgWithBg));

                    if (svg.Load(stream) is { } picture)
                    {
                        var width = (int)(picture.CullRect.Width * scale);
                        var height = (int)(picture.CullRect.Height * scale);

                        using var bitmap = new SkiaSharp.SKBitmap(new SkiaSharp.SKImageInfo(width, height));
                        using var canvas = new SkiaSharp.SKCanvas(bitmap);
                        canvas.Clear(SkiaSharp.SKColors.White);

                        var matrix = SkiaSharp.SKMatrix.CreateScale(scale, scale);
                        canvas.DrawPicture(picture, ref matrix);
                        canvas.Flush();

                        using var data = bitmap.Encode(SkiaSharp.SKEncodedImageFormat.Png, 100);
                        return data.ToArray();
                    }

                    return Array.Empty<byte>();
                }
                catch (Exception ex)
                {
                    _logger.LogError($"Failed to rasterize SVG with white background: {ex.Message}", ex);
                    return Array.Empty<byte>();
                }
            });
        }

        private static string AddWhiteBackgroundToSvg(string svgContent)
        {
            var tagEnd = svgContent.IndexOf('>');
            if (tagEnd <= 0) return svgContent;

            var widthMatch = System.Text.RegularExpressions.Regex.Match(svgContent, @"width=""([^""]+)""");
            var heightMatch = System.Text.RegularExpressions.Regex.Match(svgContent, @"height=""([^""]+)""");

            var w = widthMatch.Success ? widthMatch.Groups[1].Value.Replace("px", "") : "1200";
            var h = heightMatch.Success ? heightMatch.Groups[1].Value.Replace("px", "") : "800";

            var rect = $"<rect x=\"0\" y=\"0\" width=\"{w}\" height=\"{h}\" fill=\"#ffffff\"/>";
            return svgContent.Insert(tagEnd + 1, rect);
        }

        private async Task<byte[]> CapturePngViaSvgAsync()
        {
            var svgJson = await PreviewBrowser.CoreWebView2.ExecuteScriptAsync("getSvg()");
            var svgString = System.Text.Json.JsonSerializer.Deserialize<string>(svgJson);
            if (string.IsNullOrEmpty(svgString))
                return Array.Empty<byte>();

            return await RasterizeSvgWithWhiteBackgroundAsync(svgString);
        }

        private void ShowClipboardStatus(string message)
        {
            _clipboardStatusTimer?.Stop();

            var previousText = RenderModeText.Text;
            RenderModeText.Text = message;

            _clipboardStatusTimer = new DispatcherTimer
            {
                Interval = TimeSpan.FromSeconds(3)
            };
            _clipboardStatusTimer.Tick += (s, e) =>
            {
                _clipboardStatusTimer.Stop();
                RenderModeText.Text = previousText;
            };
            _clipboardStatusTimer.Start();
        }
    }
}
