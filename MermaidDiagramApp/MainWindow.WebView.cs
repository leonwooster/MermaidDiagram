// MainWindow.WebView.cs
// Partial class for MainWindow containing WebView2 initialization, message handling,
// rendering script execution, zoom controls, and JavaScript interop code.

using System;
using System.IO;
using System.Threading.Tasks;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.Web.WebView2.Core;
using System.Text.Json;
using Windows.Storage;
using MermaidDiagramApp.Models;
using MermaidDiagramApp.Services.Rendering;
using MermaidDiagramApp.Services.Logging;

namespace MermaidDiagramApp
{
    /// <summary>
    /// Partial class for MainWindow containing WebView2 initialization, message handling,
    /// rendering, zoom controls, and JavaScript interop code.
    /// </summary>
    public sealed partial class MainWindow : Window
    {
        private DispatcherTimer? _checkTimer;

        private void OnWebViewReady()
        {
            if (_isWebViewReady) return;
            _isWebViewReady = true;
            _checkTimer?.Stop();
            _logger.LogInformation("WebView2 ready (consolidated handler)");
            DispatcherQueue.TryEnqueue(async () =>
            {
                try
                {
                    // Hide loading overlay now that WebView is ready
                    PreviewLoadingOverlay.Visibility = Visibility.Collapsed;

                    _lastPreviewedCode = null;
                    await UpdatePreview();
                }
                catch (Exception ex)
                {
                    _logger.LogError($"Error updating preview after ready: {ex.Message}", ex);
                }
                finally
                {
                    // Release any files queued from the command line now that the preview can render them
                    _previewReadyTcs.TrySetResult();
                }
            });
        }

        private async Task InitializeWebViewAsync()
        {
            try
            {
                _isWebViewReady = false;

                var assetsPath = MermaidDiagramApp.Services.AppEnvironment.AssetsPath;
                _logger.LogInformation($"Initializing WebView with assets from: {assetsPath}");

                // Ensure WebView2 is initialized
                var webView2Environment = await CoreWebView2Environment.CreateAsync();
                await PreviewBrowser.EnsureCoreWebView2Async(webView2Environment);

                var coreWebView2 = PreviewBrowser.CoreWebView2;

                // Enable WebView2 developer tools for debugging
                coreWebView2.Settings.AreDevToolsEnabled = true;
                coreWebView2.Settings.AreDefaultContextMenusEnabled = true;
                coreWebView2.Settings.IsWebMessageEnabled = true;

                // Map the packaged Assets folder into a virtual host so scripts/css can be loaded
                const string virtualHost = "appassets";

                try
                {
                    coreWebView2.ClearVirtualHostNameToFolderMapping(virtualHost);
                }
                catch (Exception clearEx)
                {
                    _logger.LogDebug($"No existing host mapping to clear: {clearEx.Message}");
                }

                coreWebView2.SetVirtualHostNameToFolderMapping(
                    virtualHost,
                    assetsPath,
                    CoreWebView2HostResourceAccessKind.Allow);

                _logger.LogInformation($"Virtual host 'https://{virtualHost}/' mapped to {assetsPath}");

                // Set up console/message handling
                coreWebView2.WebMessageReceived += (s, e) =>
                {
                    var message = e.TryGetWebMessageAsString();
                    _logger.LogDebug($"[WebView2 Message] {message}");

                    // Try to parse as JSON for structured messages
                    try
                    {
                        var jsonDoc = JsonDocument.Parse(message);
                        var root = jsonDoc.RootElement;
                        
                        if (root.TryGetProperty("type", out var typeElement))
                        {
                            var messageType = typeElement.GetString();
                            
                            if (messageType == "ready")
                            {
                                _logger.LogInformation("Received ready message from UnifiedRenderer");
                                OnWebViewReady();
                            }
                            else if (messageType == "renderComplete")
                            {
                                if (root.TryGetProperty("mode", out var modeElement))
                                {
                                    _logger.LogInformation($"Render completed in {modeElement.GetString()} mode");
                                }
                            }
                            else if (messageType == "renderError")
                            {
                                if (root.TryGetProperty("error", out var errorElement))
                                {
                                    _logger.LogError($"Render error from WebView: {errorElement.GetString()}");
                                }
                            }
                            else if (messageType == "log")
                            {
                                if (root.TryGetProperty("message", out var msgElement))
                                {
                                    _logger.LogDebug($"[WebView Log] {msgElement.GetString()}");
                                }
                            }
                            else if (messageType == "diagramAction")
                            {
                                var action = root.GetProperty("action").GetString();
                                var svgContent = root.GetProperty("svgContent").GetString();

                                if (!string.IsNullOrEmpty(action) && !string.IsNullOrEmpty(svgContent))
                                {
                                    DispatcherQueue.TryEnqueue(() =>
                                    {
                                        if (action == "zoom")
                                        {
                                            _zoomPanelService.Open(svgContent);
                                        }
                                        else if (action == "downloadPng")
                                        {
                                            _ = ExportDiagramAsPngAsync(svgContent);
                                        }
                                        else if (action == "copyAsImage")
                                        {
                                            _ = CopyDiagramSvgAsImageAsync(svgContent);
                                        }
                                    });
                                }
                            }
                            else if (messageType == "keypress")
                            {
                                var key = root.TryGetProperty("key", out var keyEl) ? keyEl.GetString() : null;
                                var ctrlKey = root.TryGetProperty("ctrlKey", out var ctrlEl) && ctrlEl.GetBoolean();
                                var shiftKey = root.TryGetProperty("shiftKey", out var shiftEl) && shiftEl.GetBoolean();

                                if (key == "C" && ctrlKey && shiftKey)
                                {
                                    DispatcherQueue.TryEnqueue(() =>
                                    {
                                        CopyAsImage_Click(this, new RoutedEventArgs());
                                    });
                                }
                                else if (key == "F8" && !ctrlKey && !shiftKey)
                                {
                                    // WebView2 swallows keys, so the button's F8 accelerator
                                    // doesn't fire while the preview has focus
                                    DispatcherQueue.TryEnqueue(() =>
                                    {
                                        CyclePanelLayout();
                                    });
                                }
                            }
                            else if (messageType == "scrollToLine")
                            {
                                if (root.TryGetProperty("line", out var lineEl))
                                {
                                    var line = lineEl.GetInt32();
                                    _logger.LogDebug($"Preview click: scrollToLine {line}");
                                    DispatcherQueue.TryEnqueue(() =>
                                    {
                                        ScrollEditorToLine(line);
                                    });
                                }
                            }
                        }
                    }
                    catch (JsonException)
                    {
                        // Not JSON, check for legacy messages
                        if (string.Equals(message, "MermaidReady", StringComparison.Ordinal))
                        {
                            _logger.LogInformation("Received legacy MermaidReady message");
                            OnWebViewReady();
                        }
                    }
                };

                // Handle navigation errors
                PreviewBrowser.NavigationCompleted += (s, e) =>
                {
                    if (!e.IsSuccess)
                    {
                        _logger.LogWarning($"Navigation failed: {e.WebErrorStatus}");
                    }
                };

                // Set up keyboard event interception via JavaScript
                coreWebView2.WebMessageReceived += (s, e) =>
                {
                    var message = e.TryGetWebMessageAsString();
                    
                    // Handle keyboard shortcuts sent from JavaScript
                    if (message == "F11_PRESSED")
                    {
                        DispatcherQueue.TryEnqueue(() =>
                        {
                            ToggleFullScreen_Click(this, new RoutedEventArgs());
                        });
                    }
                    else if (message == "ESCAPE_PRESSED")
                    {
                        DispatcherQueue.TryEnqueue(() =>
                        {
                            if (_isFullScreen)
                            {
                                ToggleFullScreen_Click(this, new RoutedEventArgs());
                            }
                            else if (_isPresentationMode)
                            {
                                PresentationMode_Click(this, new RoutedEventArgs());
                            }
                        });
                    }
                };

                // Navigate to the packaged Unified Renderer page through the virtual host
                var hostPageUri = new Uri($"https://{virtualHost}/UnifiedRenderer.html");
                coreWebView2.Navigate(hostPageUri.ToString());
                _logger.LogInformation($"Navigating WebView to {hostPageUri}");

                // Set up a timer to check if renderers are loaded (250ms interval, 60 iterations = ~15s timeout)
                _checkTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
                int checkCount = 0;
                _checkTimer.Tick += async (s, e) =>
                {
                    checkCount++;
                    if (checkCount > 60) // ~15 second timeout at 250ms intervals
                    {
                        _checkTimer.Stop();
                        _logger.LogWarning("Renderer initialization timed out");
                        _previewReadyTcs.TrySetResult();
                        return;
                    }

                    try
                    {
                        // Check if both mermaid and markdown-it are loaded
                        var isReady = await PreviewBrowser.ExecuteScriptAsync(
                            "window.mermaid !== undefined && window.md !== undefined");
                        if (isReady == "true")
                        {
                            OnWebViewReady();
                        }
                        else
                        {
                            _logger.LogDebug($"Waiting for renderers... (attempt {checkCount})");
                        }
                    }
                    catch (Exception ex)
                    {
                        _logger.LogError($"Error checking renderer readiness: {ex.Message}", ex);
                    }
                };

                _checkTimer.Start();
            }
            catch (Exception ex)
            {
                _logger.LogError($"Error initializing WebView: {ex.Message}", ex);
                _previewReadyTcs.TrySetResult();
                // Show error in the UI
                var errorMessage = $"Error initializing diagram preview: {ex.Message}";
                PreviewBrowser.NavigateToString($"<div style='color:red; padding:20px;'>{errorMessage}</div>");
            }
        }

        private void PreviewBrowser_NavigationCompleted(WebView2 sender, CoreWebView2NavigationCompletedEventArgs args)
        {
            _logger.LogDebug($"Navigation completed. IsSuccess: {args.IsSuccess}, WebErrorStatus: {args.WebErrorStatus}");
            if (args.IsSuccess)
            {
                // Get the Mermaid.js version once the page is loaded
                _ = Task.Run(async () =>
                {
                    var versionJson = await PreviewBrowser.CoreWebView2.ExecuteScriptAsync("mermaid.version()");
                    var versionString = JsonSerializer.Deserialize<string>(versionJson);
                    if (Version.TryParse(versionString, out var version))
                    {
                        _mermaidVersion = version;
                    }
                });

                OnWebViewReady();

                // Start timer only after the page is loaded
                _timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(500) };
                _timer.Tick += Timer_Tick;
                _timer.Start();
            }
        }

        private async void Timer_Tick(object? sender, object e)
        {
            var currentCode = CodeEditor.Text;
            if (currentCode != _lastPreviewedCode)
            {
                // Sync content change with the active tab
                var activeTab = _tabService.ActiveTab;
                if (activeTab != null)
                {
                    _tabService.UpdateTabContent(activeTab.Id, currentCode);
                    _tabService.MarkDirty(activeTab.Id, true);
                    UpdateTabDirtyIndicator(activeTab.Id);
                }

                CheckForSyntaxIssues(currentCode);

                // BuilderViewModel.ParseMermaidCode(currentCode); // Commented out to disable buggy visual builder logic
                await UpdatePreview();
                
                // Sync content with Export to Word system if a Markdown or Mermaid file is loaded
                if (_markdownToWordViewModel != null && 
                    !string.IsNullOrWhiteSpace(_markdownToWordViewModel.MarkdownFilePath))
                {
                    var fileExtension = Path.GetExtension(_markdownToWordViewModel.MarkdownFilePath).ToLower();
                    
                    // Handle both Markdown files and Mermaid files
                    if (fileExtension == ".md" || fileExtension == ".markdown")
                    {
                        // For Markdown files, use content as-is
                        if (_currentContentType == ContentType.Markdown || _currentContentType == ContentType.MarkdownWithMermaid)
                        {
                            _markdownToWordViewModel.UpdateMarkdownContent(currentCode);
                        }
                    }
                    else if (fileExtension == ".mmd")
                    {
                        // For Mermaid files, wrap in Markdown code block
                        var wrappedContent = $"# Mermaid Diagram\n\n```mermaid\n{currentCode}\n```";
                        _markdownToWordViewModel.UpdateMarkdownContent(wrappedContent);
                    }
                }
            }
        }

        private async Task UpdatePreview()
        {
            try
            {
                if (PreviewBrowser?.CoreWebView2 == null)
                {
                    _logger.LogDebug("WebView not initialized yet");
                    return;
                }

                var code = CodeEditor.Text;
                if (code == _lastPreviewedCode)
                {
                    return; // Skip if the code hasn't changed
                }

                // If the editor is empty, clear the preview directly
                if (string.IsNullOrWhiteSpace(code))
                {
                    try
                    {
                        await PreviewBrowser.ExecuteScriptAsync(
                            "document.getElementById('content-container').innerHTML = '';");
                    }
                    catch (Exception ex)
                    {
                        _logger.LogWarning($"Failed to clear preview: {ex.Message}");
                    }
                    _lastPreviewedCode = code;
                    return;
                }

                _logger.LogDebug($"Updating preview with code length: {code.Length}");

                // Clear detection cache to ensure fresh content type detection
                _contentTypeDetector.ClearCache();

                // Create rendering context
                // When no file is loaded, use empty extension to let content detection work
                var fileExtension = !string.IsNullOrEmpty(_currentFilePath) 
                    ? Path.GetExtension(_currentFilePath).TrimStart('.') 
                    : string.Empty;

                var context = new RenderingContext
                {
                    FileExtension = fileExtension,
                    FilePath = _currentFilePath,
                    EnableMermaidInMarkdown = true,
                    Theme = ThemeMode.Dark, // TODO: Detect from app theme
                    StyleSettings = _styleSettingsService.LoadSettings()
                };

                // Use orchestrator to render content
                var renderResult = await _renderingOrchestrator.RenderAsync(code, context);
                
                if (!renderResult.Success)
                {
                    _logger.LogError($"Rendering failed: {renderResult.ErrorMessage}");
                    return;
                }

                _currentContentType = renderResult.DetectedContentType;
                _logger.LogInformation($"Detected content type: {_currentContentType}");

                // Execute appropriate JavaScript rendering based on content type
                var rendered = await ExecuteRenderingScript(code, renderResult.DetectedContentType, context);

                // Only mark as previewed if the render actually executed
                if (!rendered)
                {
                    return;
                }

                // Update export ViewModel with current content so export menu is enabled
                EnsureMarkdownToWordInitialized();
                if (_markdownToWordViewModel != null)
                {
                    if (_currentContentType == ContentType.Markdown || _currentContentType == ContentType.MarkdownWithMermaid)
                    {
                        _markdownToWordViewModel.UpdateMarkdownContent(code);
                        _logger.LogDebug("Updated export ViewModel with Markdown content");
                    }
                    else if (_currentContentType == ContentType.Mermaid)
                    {
                        // Wrap Mermaid diagram in Markdown format for export
                        var wrappedContent = $"# Mermaid Diagram\n\n```mermaid\n{code}\n```";
                        _markdownToWordViewModel.UpdateMarkdownContent(wrappedContent);
                        _logger.LogDebug("Updated export ViewModel with wrapped Mermaid content");
                    }
                }

                _lastPreviewedCode = code;
            }
            catch (Exception ex)
            {
                _logger.LogError($"Error in UpdatePreview: {ex.Message}", ex);
            }
        }

        private async Task<bool> ExecuteRenderingScript(string content, ContentType contentType, RenderingContext context)
        {
            // Check if WebView is ready
            if (!_isWebViewReady)
            {
                _logger.LogDebug("WebView not ready yet, skipping render");
                return false;
            }

            var escapedContent = JsonSerializer.Serialize(content);
            var theme = context.Theme.ToString().ToLower();

            string script;

            switch (contentType)
            {
                case ContentType.Mermaid:
                    var mermaidRenderer = _renderingOrchestrator.GetRenderer(ContentType.Mermaid) as MermaidRenderer;
                    script = mermaidRenderer?.GenerateRenderScript(content, theme) 
                        ?? $"if (window.renderMermaid) {{ window.renderMermaid({escapedContent}, '{theme}'); }}";
                    break;

                case ContentType.Markdown:
                case ContentType.MarkdownWithMermaid:
                    var markdownRenderer = _renderingOrchestrator.GetRenderer(ContentType.Markdown) as MarkdownRenderer;
                    var enableMermaid = contentType == ContentType.MarkdownWithMermaid || context.EnableMermaidInMarkdown;
                    var styleSettings = _styleSettingsService.LoadSettings();
                    script = markdownRenderer?.GenerateRenderScript(content, enableMermaid, theme, styleSettings, context.FilePath)
                        ?? $"if (window.renderMarkdown) {{ window.renderMarkdown({escapedContent}, {enableMermaid.ToString().ToLower()}, '{theme}'); }}";
                    break;

                default:
                    _logger.LogWarning($"Unknown content type: {contentType}, defaulting to Mermaid");
                    script = $"if (window.renderMermaid) {{ window.renderMermaid({escapedContent}, '{theme}'); }}";
                    break;
            }

            try
            {
                var result = await PreviewBrowser.ExecuteScriptAsync(script);
                _logger.LogDebug($"Render script executed: {result}");

                // Hide loading overlay now that content is rendered
                PreviewLoadingOverlay.Visibility = Visibility.Collapsed;
                
                // Setup scroll synchronization after rendering.
                // Use a longer delay to ensure Mermaid.js async rendering is fully complete
                // (the renderComplete message fires after DOM is updated).
                if (contentType == ContentType.Mermaid || 
                    contentType == ContentType.Markdown || 
                    contentType == ContentType.MarkdownWithMermaid)
                {
                    // Delay setup to allow async rendering (Mermaid.js) to finish DOM updates
                    _ = Task.Run(async () =>
                    {
                        await Task.Delay(1500);
                        DispatcherQueue.TryEnqueue(async () =>
                        {
                            await SetupScrollSynchronization();
                        });
                    });
                }

                return true;
            }
            catch (Exception ex)
            {
                _logger.LogError($"Error executing render script: {ex.Message}", ex);
                return false;
            }
        }

        private void OnRenderingStateChanged(object? sender, RenderingStateChangedEventArgs e)
        {
            _logger.LogInformation($"Rendering state changed: {e.State}");
            
            if (e.State == RenderingState.Failed && e.Result != null)
            {
                _logger.LogError($"Rendering failed: {e.Result.ErrorMessage}");
            }
            else if (e.State == RenderingState.Completed && e.Result != null)
            {
                // Update status bar on UI thread
                DispatcherQueue.TryEnqueue(() =>
                {
                    UpdateRenderModeIndicator(e.Result.DetectedContentType);
                });
            }
        }
    }
}
