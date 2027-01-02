// MainWindow.RenderMode.cs
// Partial class for MainWindow containing render mode override handlers,
// zoom controls, pan/drag mode, and content type indicator updates.

using System;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using MermaidDiagramApp.Models;
using MermaidDiagramApp.Services.Logging;
using MermaidDiagramApp.Services.Rendering;

namespace MermaidDiagramApp
{
    public sealed partial class MainWindow
    {
        #region Render Mode Indicators

        private void UpdateRenderModeIndicator(ContentType contentType)
        {
            _currentContentType = contentType;
            UpdateExportAvailability();
            
            switch (contentType)
            {
                case ContentType.Mermaid:
                    RenderModeText.Text = "Mermaid Diagram";
                    RenderModeIcon.Glyph = "\uE8A5";
                    break;
                case ContentType.Markdown:
                    RenderModeText.Text = "Markdown Document";
                    RenderModeIcon.Glyph = "\uE8A5";
                    break;
                case ContentType.MarkdownWithMermaid:
                    RenderModeText.Text = "Hybrid Document";
                    RenderModeIcon.Glyph = "\uE8FD";
                    break;
                default:
                    RenderModeText.Text = "Unknown";
                    RenderModeIcon.Glyph = "\uE897";
                    break;
            }
            
            UpdateContentTypeIndicator(contentType);
        }
        
        private void UpdateContentTypeIndicator(ContentType contentType)
        {
            switch (contentType)
            {
                case ContentType.Mermaid:
                    RenderModeText.Text = "Mermaid";
                    RenderModeIcon.Glyph = "\uE8BC";
                    break;
                case ContentType.Markdown:
                    RenderModeText.Text = "Markdown";
                    RenderModeIcon.Glyph = "\uE8A5";
                    break;
                case ContentType.MarkdownWithMermaid:
                    RenderModeText.Text = "Hybrid";
                    RenderModeIcon.Glyph = "\uE8FD";
                    break;
                default:
                    RenderModeText.Text = "Unknown";
                    RenderModeIcon.Glyph = "\uE9CE";
                    break;
            }
        }

        #endregion

        #region Render Mode Overrides

        private void RenderModeOverride_Click(object sender, RoutedEventArgs e)
        {
            // Flyout will open automatically
        }

        private async void AutoDetectMode_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                _logger.LogInformation("Switching to auto-detect mode");
                _lastPreviewedCode = null;
                await UpdatePreview();
            }
            catch (Exception ex)
            {
                _logger.LogError($"Failed to switch to auto-detect mode: {ex.Message}", ex);
            }
        }

        private async void ForceMermaidMode_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                _logger.LogInformation("Forcing Mermaid rendering mode");

                var code = CodeEditor.Text;
                var context = new RenderingContext
                {
                    FileExtension = "mmd",
                    FilePath = _currentFilePath,
                    ForcedContentType = ContentType.Mermaid,
                    EnableMermaidInMarkdown = false,
                    Theme = PreviewTheme
                };

                await ExecuteRenderingScript(code, ContentType.Mermaid, context);
                UpdateRenderModeIndicator(ContentType.Mermaid);
            }
            catch (Exception ex)
            {
                _logger.LogError($"Failed to force Mermaid rendering mode: {ex.Message}", ex);
            }
        }

        private async void ForceMarkdownMode_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                _logger.LogInformation("Forcing Markdown rendering mode");

                var code = CodeEditor.Text;
                var context = new RenderingContext
                {
                    FileExtension = "md",
                    FilePath = _currentFilePath,
                    ForcedContentType = ContentType.Markdown,
                    EnableMermaidInMarkdown = true,
                    Theme = PreviewTheme
                };

                await ExecuteRenderingScript(code, ContentType.Markdown, context);
                UpdateRenderModeIndicator(ContentType.Markdown);
            }
            catch (Exception ex)
            {
                _logger.LogError($"Failed to force Markdown rendering mode: {ex.Message}", ex);
            }
        }

        #endregion

        #region Zoom and Pan Controls

        private void PreviewBrowser_KeyDown(object sender, KeyRoutedEventArgs e)
        {
            if (e.Key == Windows.System.VirtualKey.Escape)
            {
                if (_isFullScreen)
                {
                    ToggleFullScreen_Click(this, new RoutedEventArgs());
                    e.Handled = true;
                }
                else if (TryExitWalkthroughOnEscape())
                {
                    // v2.0: Walkthrough goes first, then Presentation, Diagram History, Focus Mode
                    e.Handled = true;
                }
                else if (TryExitPresentationOnEscape())
                {
                    e.Handled = true;
                }
                else if (TryExitDiagramHistoryOnEscape())
                {
                    e.Handled = true;
                }
                else if (TryCloseInsightsDockOnEscape())
                {
                    e.Handled = true;
                }
                else if (_isPresentationMode && TryExitFocusModeOnEscape())
                {
                    e.Handled = true;
                }
            }
            else if (e.Key == Windows.System.VirtualKey.F11)
            {
                ToggleFullScreen_Click(this, new RoutedEventArgs());
                e.Handled = true;
            }
        }

        private void DragModeToggle_Click(object sender, RoutedEventArgs e)
        {
            _isPanModeEnabled = DragModeToggle.IsChecked ?? false;
            UpdatePanMode();
        }

        private void ZoomIn_Click(object sender, RoutedEventArgs e)
        {
            // Handle zoom in
        }

        private void ZoomOut_Click(object sender, RoutedEventArgs e)
        {
            // Handle zoom out
        }

        private void ZoomReset_Click(object sender, RoutedEventArgs e)
        {
            // Handle zoom reset
        }

        private void ZoomPreset_Click(object sender, RoutedEventArgs e)
        {
            if (sender is Button btn && btn.Tag is string tagStr
                && double.TryParse(tagStr, System.Globalization.NumberStyles.Float,
                    System.Globalization.CultureInfo.InvariantCulture, out var level))
            {
                _zoomPanelService.SetZoomLevel(level);
            }
        }

        private async void UpdatePanMode()
        {
            if (!_isWebViewReady || PreviewBrowser?.CoreWebView2 == null) return;

            // Both scripts are wrapped in an IIFE: ExecuteScriptAsync runs in the page's global
            // scope, so a top-level `const body` threw "Identifier 'body' has already been
            // declared" the second time pan mode was enabled. Enabling also removes any handlers
            // left from a previous enable, so toggling never stacks duplicate listeners.
            var script = _isPanModeEnabled
                ? @"(function () {
                    const removePanHandlers = function () {
                        const handlers = window.panHandlers;
                        if (!handlers) return;
                        document.removeEventListener('mousedown', handlers.mouseDownHandler, true);
                        document.removeEventListener('mouseleave', handlers.mouseLeaveHandler, true);
                        document.removeEventListener('mouseup', handlers.mouseUpHandler, true);
                        document.removeEventListener('mousemove', handlers.mouseMoveHandler, true);
                        window.panHandlers = null;
                    };
                    removePanHandlers();

                    const body = document.body;
                    body.style.cursor = 'grab';

                    let isDown = false;
                    let startX = 0, startY = 0, scrollLeft = 0, scrollTop = 0;

                    const mouseDownHandler = (e) => {
                        isDown = true;
                        body.style.cursor = 'grabbing';
                        startX = e.pageX;
                        startY = e.pageY;
                        scrollLeft = window.scrollX;
                        scrollTop = window.scrollY;
                    };

                    const mouseLeaveHandler = () => {
                        isDown = false;
                        body.style.cursor = 'grab';
                    };

                    const mouseUpHandler = () => {
                        isDown = false;
                        body.style.cursor = 'grab';
                    };

                    const mouseMoveHandler = (e) => {
                        if (!isDown) return;
                        e.preventDefault();
                        const walkX = e.pageX - startX;
                        const walkY = e.pageY - startY;
                        window.scrollTo(scrollLeft - walkX, scrollTop - walkY);
                    };

                    window.panHandlers = { mouseDownHandler, mouseLeaveHandler, mouseUpHandler, mouseMoveHandler };
                    document.addEventListener('mousedown', mouseDownHandler, true);
                    document.addEventListener('mouseleave', mouseLeaveHandler, true);
                    document.addEventListener('mouseup', mouseUpHandler, true);
                    document.addEventListener('mousemove', mouseMoveHandler, true);
                })();"
                : @"(function () {
                    document.body.style.cursor = 'default';
                    const handlers = window.panHandlers;
                    if (handlers) {
                        document.removeEventListener('mousedown', handlers.mouseDownHandler, true);
                        document.removeEventListener('mouseleave', handlers.mouseLeaveHandler, true);
                        document.removeEventListener('mouseup', handlers.mouseUpHandler, true);
                        document.removeEventListener('mousemove', handlers.mouseMoveHandler, true);
                        window.panHandlers = null;
                    }
                })();";

            try
            {
                await PreviewBrowser.CoreWebView2.ExecuteScriptAsync(script);
            }
            catch (Exception ex)
            {
                _logger.LogWarning($"Failed to update pan mode: {ex.Message}");
            }
        }

        #endregion
    }
}
