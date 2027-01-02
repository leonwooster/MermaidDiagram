// MainWindow.WebView.cs
// Partial class for MainWindow containing WebView2 initialization, the JSON message bridge,
// live preview scheduling (debounced editor TextChanged), rendering script execution,
// and JavaScript interop code.

using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using System.Threading.Tasks;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.Web.WebView2.Core;
using MermaidDiagramApp.Models;
using MermaidDiagramApp.ViewModels;
using MermaidDiagramApp.Services;
using MermaidDiagramApp.Services.Rendering;
using MermaidDiagramApp.Services.Logging;

namespace MermaidDiagramApp
{
    /// <summary>
    /// Partial class for MainWindow containing WebView2 initialization, message handling,
    /// live preview scheduling, rendering, and JavaScript interop code.
    /// </summary>
    public sealed partial class MainWindow : Window
    {
        /// <summary>
        /// Safety net: if the renderer never reports 'ready', probe the page once after this long.
        /// </summary>
        private static readonly TimeSpan RendererReadyTimeout = TimeSpan.FromSeconds(15);

        /// <summary>
        /// Virtual host serving the bundled Assets folder (UnifiedRenderer.html and its libraries).
        /// </summary>
        private const string AssetsVirtualHost = "appassets";

        /// <summary>
        /// How long exports wait for deferred (off-screen) diagrams to finish rendering.
        /// </summary>
        private static readonly TimeSpan PendingDiagramsTimeout = TimeSpan.FromSeconds(10);

        private readonly RenderRequestTracker _renderTracker = new();
        private readonly PreviewRenderScheduler _previewRenderScheduler = new();
        private readonly Dictionary<int, TaskCompletionSource<bool>> _pendingDiagramRequests = new();
        private int _nextDiagramRequestId;
        private DispatcherTimer? _previewDebounceTimer;

        /// <summary>
        /// True when an edit happened while the preview panel was hidden; the preview renders
        /// as soon as it becomes visible again.
        /// </summary>
        private bool _previewRenderDeferred;

        /// <summary>
        /// Text most recently loaded into the editor by code (file open, reload, tab switch).
        /// TextChanged events reporting exactly this text are not user edits and must not mark
        /// the tab dirty. Content-based so it also works if the editor raises the event late.
        /// </summary>
        private string? _programmaticEditorText;

        /// <summary>
        /// The Mermaid.js the preview was told to load (Data\Mermaid update or bundled copy).
        /// </summary>
        private MermaidScriptLocation? _mermaidLocation;

        /// <summary>
        /// Mermaid version and source the renderer reported in its 'ready' message.
        /// </summary>
        private string? _loadedMermaidVersion;
        private string? _loadedMermaidSource;

        #region WebView initialization and readiness

        private void OnWebViewReady()
        {
            if (_isWebViewReady) return;
            _isWebViewReady = true;
            _logger.LogInformation("WebView2 renderer ready");
            DispatcherQueue.TryEnqueue(async () =>
            {
                try
                {
                    // Hide loading overlay now that WebView is ready
                    PreviewLoadingOverlay.Visibility = Visibility.Collapsed;

                    // Current theme palette and the saved preview zoom before the first render
                    await ApplyPreviewAppearanceAsync();

                    // v1.7 "Fix with AI" buttons on error banners follow AiCopilot.ShowFixButton
                    await PushAiFixAvailableAsync();

                    // Files opened at startup are already in the editor (they load in parallel
                    // with WebView2 initialization); render whatever the active tab holds now.
                    _lastPreviewedCode = null;
                    await UpdatePreview();

                    // A file opened before the renderer was ready could not be handed to the Word
                    // export yet (it needs the WebView); do that now.
                    if (IsTextDocument(_currentFilePath)
                        && string.IsNullOrEmpty(_markdownToWordViewModel?.MarkdownFilePath))
                    {
                        await LoadMarkdownFileForExport(_currentFilePath);
                    }
                }
                catch (Exception ex)
                {
                    _logger.LogError($"Error updating preview after ready: {ex.Message}", ex);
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

                // Decide which Mermaid.js to load (file checks) while WebView2 starts up
                var mermaidLocationTask = Task.Run(() => _mermaidUpdateService.ResolveMermaidScript(allowUserData: DistributionPolicy.Current.AllowsMermaidRuntimeUpdates));

                // Ensure WebView2 is initialized
                var webView2Environment = await WebView2EnvironmentFactory.CreateAsync();
                await PreviewBrowser.EnsureCoreWebView2Async(webView2Environment);

                var coreWebView2 = PreviewBrowser.CoreWebView2;

                // Enable WebView2 developer tools for debugging
                coreWebView2.Settings.AreDevToolsEnabled = true;
                coreWebView2.Settings.AreDefaultContextMenusEnabled = true;
                coreWebView2.Settings.IsWebMessageEnabled = true;

                // Ctrl+wheel / Ctrl+± are handled by the page and the host so the preview zoom is
                // one persisted value (View.PreviewZoom) instead of WebView2's own zoom
                coreWebView2.Settings.IsZoomControlEnabled = false;
                ApplyPreviewThemeColors();

                // Map the packaged Assets folder into a virtual host so scripts/css can be loaded
                MapVirtualHost(coreWebView2, AssetsVirtualHost, assetsPath);

                // Map Data\Mermaid (downloaded Mermaid.js update) when it is the source to use
                _mermaidLocation = await mermaidLocationTask;
                ConfigureMermaidDataHost(coreWebView2, _mermaidLocation);

                // Single JSON message bridge for every JS -> C# message (ready, render results,
                // forwarded shortcuts, click-to-navigate, diagram actions, logs).
                coreWebView2.WebMessageReceived += CoreWebView2_WebMessageReceived;
                coreWebView2.NavigationStarting += PreviewBrowser_NavigationStarting;
                // v1.9: plugin sandbox frames may only ever show about:srcdoc / about:blank (C12)
                coreWebView2.FrameNavigationStarting += PreviewBrowser_FrameNavigationStarting;
                coreWebView2.NewWindowRequested += PreviewBrowser_NewWindowRequested;

                // Handle navigation results (errors are logged; success double-checks readiness)
                PreviewBrowser.NavigationCompleted += PreviewBrowser_NavigationCompleted;

                // Navigate to the packaged Unified Renderer page through the virtual host. The
                // query tells the page where the Data\Mermaid script is (empty for bundled).
                // The page posts a 'ready' message once its libraries have loaded.
                var hostPageUri = new Uri($"https://{AssetsVirtualHost}/UnifiedRenderer.html"
                    + MermaidVersionResolver.BuildRendererQuery(_mermaidLocation));
                coreWebView2.Navigate(hostPageUri.ToString());
                _logger.LogInformation($"Navigating WebView to {hostPageUri}");

                _ = WatchRendererReadyTimeoutAsync();
            }
            catch (Exception ex)
            {
                _logger.LogError($"Error initializing WebView: {ex.Message}", ex);
                // Show error in the UI
                try
                {
                    PreviewLoadingOverlay.Visibility = Visibility.Collapsed;
                    var errorMessage = System.Net.WebUtility.HtmlEncode($"Error initializing diagram preview: {ex.Message}");
                    PreviewBrowser.NavigateToString($"<div style='color:red; padding:20px;'>{errorMessage}</div>");
                }
                catch (Exception displayEx)
                {
                    _logger.LogWarning($"Could not display WebView initialization error: {displayEx.Message}");
                }
            }
        }

        private void MapVirtualHost(CoreWebView2 coreWebView2, string hostName, string folderPath)
        {
            try
            {
                coreWebView2.ClearVirtualHostNameToFolderMapping(hostName);
            }
            catch (Exception clearEx)
            {
                _logger.LogDebug($"No existing host mapping to clear: {clearEx.Message}");
            }

            coreWebView2.SetVirtualHostNameToFolderMapping(
                hostName,
                folderPath,
                CoreWebView2HostResourceAccessKind.Allow);

            _logger.LogInformation($"Virtual host 'https://{hostName}/' mapped to {folderPath}");
        }

        /// <summary>
        /// Maps https://mermaid-data.local/ to Data\Mermaid when the downloaded update is the
        /// selected Mermaid.js, and logs which source and version the preview will use.
        /// </summary>
        private void ConfigureMermaidDataHost(CoreWebView2 coreWebView2, MermaidScriptLocation location)
        {
            if (location.IsUserData)
            {
                try
                {
                    MapVirtualHost(coreWebView2, MermaidVersionResolver.UserDataVirtualHost, location.Directory);
                }
                catch (Exception ex)
                {
                    // The page falls back to the bundled copy when the mapped script can't load
                    _logger.LogWarning($"Could not map {location.Directory}; the bundled Mermaid.js will be used: {ex.Message}");
                }
            }

            _logger.LogInformation($"Mermaid.js source: {location.SourceName}, version {location.DisplayVersion} ({location.ScriptPath})");
        }

        /// <summary>
        /// One-shot readiness timeout (no polling). If the 'ready' message never arrived, probe
        /// the page once, then stop blocking command-line file opening.
        /// </summary>
        private async Task WatchRendererReadyTimeoutAsync()
        {
            try
            {
                await Task.Delay(RendererReadyTimeout);
                if (_isWebViewReady) return;

                if (await ProbeRendererReadyAsync())
                {
                    _logger.LogWarning("Renderer 'ready' message was not received; readiness detected by probe");
                    OnWebViewReady();
                    return;
                }

                _logger.LogWarning("Renderer initialization timed out");
            }
            catch (Exception ex)
            {
                _logger.LogError($"Error checking renderer readiness: {ex.Message}", ex);
            }
        }

        private async Task<bool> ProbeRendererReadyAsync()
        {
            if (PreviewBrowser?.CoreWebView2 == null) return false;
            try
            {
                var result = await PreviewBrowser.ExecuteScriptAsync("window.__rendererReady === true");
                return result == "true";
            }
            catch (Exception ex)
            {
                _logger.LogDebug($"Renderer readiness probe failed: {ex.Message}");
                return false;
            }
        }

        private async void PreviewBrowser_NavigationCompleted(WebView2 sender, CoreWebView2NavigationCompletedEventArgs args)
        {
            try
            {
                if (!args.IsSuccess)
                {
                    _logger.LogWarning($"Navigation failed: {args.WebErrorStatus}");
                    return;
                }

                _logger.LogDebug("Preview navigation completed");
                if (_isWebViewReady) return;

                // The 'ready' message normally arrives after this (libraries load asynchronously);
                // a single probe covers the case where it was posted before we got here.
                if (await ProbeRendererReadyAsync())
                {
                    OnWebViewReady();
                }
            }
            catch (Exception ex)
            {
                _logger.LogError($"Error handling preview navigation: {ex.Message}", ex);
            }
        }

        #endregion

        #region JSON message bridge

        private void CoreWebView2_WebMessageReceived(CoreWebView2 sender, CoreWebView2WebMessageReceivedEventArgs e)
        {
            string json;
            try
            {
                // WebMessageAsJson works for objects and strings alike, unlike
                // TryGetWebMessageAsString which throws for postMessage({ ... }).
                json = e.WebMessageAsJson;
            }
            catch (Exception ex)
            {
                _logger.LogWarning($"Unreadable WebView2 message: {ex.Message}");
                return;
            }

            // v1.9 (C13): only the renderer page itself may talk to the host. Plugin traffic arrives as
            // renderer-relayed plugin* messages; anything posted from another document is dropped.
            if (!IsRendererMessageSource(e))
            {
                _logger.LogDebug("Ignoring a WebView2 message from another document");
                return;
            }

            if (!WebMessageParser.TryParse(json, out var message) || message == null)
            {
                _logger.LogDebug($"Ignoring unrecognized WebView2 message: {Truncate(json, 200)}");
                return;
            }

            try
            {
                _lastWebMessageJson = json;
                HandleWebMessage(message);
            }
            catch (Exception ex)
            {
                _logger.LogError($"Error handling WebView2 message '{message.Type}': {ex.Message}", ex);
            }
        }

        private void HandleWebMessage(WebMessage message)
        {
            switch (message.Type)
            {
                case WebMessageTypes.Ready:
                    HandleRendererReady(message);
                    break;

                case WebMessageTypes.InitError:
                    _logger.LogError($"Renderer initialization failed: {LogSanitizer.Sanitize(message.GetString("error"))}");
                    PreviewLoadingOverlay.Visibility = Visibility.Collapsed;
                    break;

                case WebMessageTypes.RenderComplete:
                    HandleRenderComplete(message);
                    break;

                case WebMessageTypes.RenderSuperseded:
                    _logger.LogDebug($"Renderer discarded superseded render {message.GetInt64("renderId")}");
                    break;

                case WebMessageTypes.RenderError:
                    HandleRenderError(message);
                    break;

                case WebMessageTypes.AllDiagramsRendered:
                {
                    var requestId = message.GetInt32("requestId");
                    if (requestId.HasValue && _pendingDiagramRequests.TryGetValue(requestId.Value, out var pending))
                    {
                        pending.TrySetResult(message.GetBoolean("success", true));
                    }
                    break;
                }

                case WebMessageTypes.Log:
                    HandleRendererLog(message);
                    break;

                case WebMessageTypes.DiagramAction:
                    HandleDiagramAction(message);
                    break;

                case WebMessageTypes.DiagramError:
                    // A diagram failed to render: status bar indicator (MainWindow.Diagnostics.cs)
                    HandleDiagramErrorMessage(message, jumpToLine: false);
                    break;

                case WebMessageTypes.JumpToLine:
                    // The preview's "Syntax error on line N — Click to jump to editor" banner
                    HandleDiagramErrorMessage(message, jumpToLine: true);
                    break;

                case WebMessageTypes.KeyPress:
                    HandleForwardedKey(message.ToKeyboardEvent());
                    break;

                case WebMessageTypes.ScrollToLine:
                {
                    var line = message.GetInt32("line");
                    if (line is > 0)
                    {
                        _logger.LogDebug($"Preview click: scrollToLine {line}");
                        DispatcherQueue.TryEnqueue(() => ScrollEditorToLine(line.Value));
                    }
                    break;
                }

                case WebMessageTypes.PreviewScroll:
                    // The user scrolled the preview: Sync Scroll moves the editor (MainWindow.ScrollSync.cs)
                    HandlePreviewScrollMessage(message);
                    break;

                case WebMessageTypes.PreviewScrollAnchors:
                    HandlePreviewScrollAnchorsMessage(message);
                    break;

                case WebMessageTypes.PreviewZoom:
                {
                    // Ctrl+wheel over the preview
                    var direction = message.GetInt32("direction") ?? 0;
                    if (direction != 0)
                    {
                        DispatcherQueue.TryEnqueue(() => StepZoom(ZoomTarget.Preview, direction));
                    }
                    break;
                }

                case WebMessageTypes.DiagramElementClick:
                    // Click-to-jump Diagram Inspector (MainWindow.Inspector.cs)
                    DispatcherQueue.TryEnqueue(() => HandleDiagramElementClick(message));
                    break;

                case WebMessageTypes.PresentationState:
                    // Slide changes while presenting (MainWindow.Presentation.cs)
                    DispatcherQueue.TryEnqueue(() => HandlePresentationStateMessage(message));
                    break;

                // v2.0 walkthrough (MainWindow.Walkthrough.cs)
                case WebMessageTypes.WalkthroughState:
                    DispatcherQueue.TryEnqueue(() => HandleWalkthroughStateMessage(message));
                    break;

                case WebMessageTypes.WalkthroughExit:
                    DispatcherQueue.TryEnqueue(() => HandleWalkthroughExitMessage(message));
                    break;

                case WebMessageTypes.WalkthroughNotesVisibility:
                    DispatcherQueue.TryEnqueue(() => HandleWalkthroughNotesVisibilityMessage(message));
                    break;

                case WebMessageTypes.PresentationNotesVisibility:
                    DispatcherQueue.TryEnqueue(() => HandlePresentationNotesVisibilityMessage(message));
                    break;

                // v2.0 hybrid canvas (MainWindow.CanvasHybrid.cs); the readers use the raw JSON
                case WebMessageTypes.CanvasRenameLabel:
                case WebMessageTypes.CanvasAddConnectedNode:
                case WebMessageTypes.CanvasMoveToSubgraph:
                case WebMessageTypes.CanvasAddSubgraph:
                case WebMessageTypes.CanvasSetEdgeStyle:
                case WebMessageTypes.CanvasStateAdd:
                case WebMessageTypes.CanvasStateConnect:
                case WebMessageTypes.CanvasStateDelete:
                case WebMessageTypes.CanvasStateDeleteTransition:
                {
                    var type = message.Type;
                    var json = _lastWebMessageJson;
                    DispatcherQueue.TryEnqueue(() => HandleHybridCanvasWebMessage(type, json));
                    break;
                }

                case WebMessageTypes.PresentationExit:
                    DispatcherQueue.TryEnqueue(() => StopPresentation());
                    break;

                // v1.6 Canvas Edit (MainWindow.CanvasEdit.cs)
                case WebMessageTypes.CanvasAddNode:
                    DispatcherQueue.TryEnqueue(() => HandleCanvasAddNode(message));
                    break;

                case WebMessageTypes.CanvasConnectNodes:
                    DispatcherQueue.TryEnqueue(() => HandleCanvasConnectNodes(message));
                    break;

                case WebMessageTypes.CanvasChangeNodeShape:
                    DispatcherQueue.TryEnqueue(() => HandleCanvasChangeNodeShape(message));
                    break;

                case WebMessageTypes.CanvasDeleteNode:
                    DispatcherQueue.TryEnqueue(() => HandleCanvasDeleteNode(message));
                    break;

                case WebMessageTypes.CanvasDeleteEdge:
                    DispatcherQueue.TryEnqueue(() => HandleCanvasDeleteEdge(message));
                    break;

                case WebMessageTypes.CanvasPreferences:
                    DispatcherQueue.TryEnqueue(() => HandleCanvasPreferences(message));
                    break;

                case WebMessageTypes.CanvasExit:
                    DispatcherQueue.TryEnqueue(HandleCanvasExit);
                    break;

                // v1.7 sequence / ER / class Canvas Edit (MainWindow.CanvasEditExtended.cs)
                case WebMessageTypes.CanvasSeqAddParticipant: DispatcherQueue.TryEnqueue(() => HandleCanvasSeqAddParticipant(message)); break;
                case WebMessageTypes.CanvasSeqAddMessage: DispatcherQueue.TryEnqueue(() => HandleCanvasSeqAddMessage(message)); break;
                case WebMessageTypes.CanvasSeqEditMessage: DispatcherQueue.TryEnqueue(() => HandleCanvasSeqEditMessage(message)); break;
                case WebMessageTypes.CanvasSeqDeleteParticipant: DispatcherQueue.TryEnqueue(() => HandleCanvasSeqDeleteParticipant(message)); break;
                case WebMessageTypes.CanvasSeqDeleteMessage: DispatcherQueue.TryEnqueue(() => HandleCanvasSeqDeleteMessage(message)); break;
                case WebMessageTypes.CanvasErAddEntity: DispatcherQueue.TryEnqueue(() => HandleCanvasErAddEntity(message)); break;
                case WebMessageTypes.CanvasErAddAttribute: DispatcherQueue.TryEnqueue(() => HandleCanvasErAddAttribute(message)); break;
                case WebMessageTypes.CanvasErConnect: DispatcherQueue.TryEnqueue(() => HandleCanvasErConnect(message)); break;
                case WebMessageTypes.CanvasErDeleteEntity: DispatcherQueue.TryEnqueue(() => HandleCanvasErDeleteEntity(message)); break;
                case WebMessageTypes.CanvasErDeleteRelationship: DispatcherQueue.TryEnqueue(() => HandleCanvasErDeleteRelationship(message)); break;
                case WebMessageTypes.CanvasClassAdd: DispatcherQueue.TryEnqueue(() => HandleCanvasClassAdd(message)); break;
                case WebMessageTypes.CanvasClassAddMember: DispatcherQueue.TryEnqueue(() => HandleCanvasClassAddMember(message)); break;
                case WebMessageTypes.CanvasClassConnect: DispatcherQueue.TryEnqueue(() => HandleCanvasClassConnect(message)); break;
                case WebMessageTypes.CanvasClassDelete: DispatcherQueue.TryEnqueue(() => HandleCanvasClassDelete(message)); break;
                case WebMessageTypes.CanvasClassDeleteRelationship: DispatcherQueue.TryEnqueue(() => HandleCanvasClassDeleteRelationship(message)); break;

                // v1.7 cross-file links (MainWindow.WorkspaceExplorer.cs) and AI Copilot (MainWindow.AiCopilot.cs)
                case WebMessageTypes.WorkspaceNavigateLink:
                    DispatcherQueue.TryEnqueue(() => HandleWorkspaceNavigateLink(message));
                    break;

                case WebMessageTypes.AiFixRequest:
                    DispatcherQueue.TryEnqueue(() => HandleAiFixRequest(message));
                    break;

                case WebMessageTypes.MermaidValidation:
                    DispatcherQueue.TryEnqueue(() => HandleMermaidValidation(message));
                    break;

                // v1.6 Git Diagram Diff & Timeline (MainWindow.DiagramHistory.cs)
                case WebMessageTypes.DiagramDiffExit:
                    DispatcherQueue.TryEnqueue(CloseDiagramHistory);
                    break;

                case WebMessageTypes.DiagramDiffPreferences:
                    DispatcherQueue.TryEnqueue(() => HandleDiagramDiffPreferences(message));
                    break;

                // v1.8 sub-diagram drill-down (MainWindow.SubDiagrams.cs), Visual Style Inspector and
                // layout presets (MainWindow.StyleInspector.cs)
                case WebMessageTypes.DrillRequest:
                    DispatcherQueue.TryEnqueue(() => HandleDrillRequest(message));
                    break;

                case WebMessageTypes.DrillNavigate:
                    DispatcherQueue.TryEnqueue(() => HandleDrillNavigate(message));
                    break;

                case WebMessageTypes.DrillBadgesVisibility:
                    DispatcherQueue.TryEnqueue(() => HandleDrillBadgesVisibility(message));
                    break;

                case WebMessageTypes.StyleTargetSelected:
                    DispatcherQueue.TryEnqueue(() => HandleStyleTargetSelected(message));
                    break;

                case WebMessageTypes.LayoutPresetRequest:
                    DispatcherQueue.TryEnqueue(() => HandleLayoutPresetRequest(message));
                    break;

                case WebMessageTypes.CreateSubDiagramRequest:
                    DispatcherQueue.TryEnqueue(() => HandleCreateSubDiagramRequest(message));
                    break;

                // v1.9 plugin runtime (MainWindow.Plugins.cs); the structured readers use the raw JSON
                case WebMessageTypes.PluginRuntimeReady:
                case WebMessageTypes.PluginActivated:
                case WebMessageTypes.PluginActivationFailed:
                case WebMessageTypes.PluginResult:
                case WebMessageTypes.PluginHostRequest:
                case WebMessageTypes.PluginFault:
                case WebMessageTypes.PluginLog:
                case WebMessageTypes.PluginOverlayState:
                    HandlePluginWebMessage(message, _lastWebMessageJson);
                    break;

                // v2.1 visual diff (MainWindow.V210History.cs) and lint hotspots (MainWindow.V210Lint.cs); the readers take
                // the raw JSON (the WebMessage reader can't parse the nested filter object)
                case WebMessageTypes.DiagramDiffModeChanged:
                {
                    var diffMode = V210WebMessages.ReadDiagramDiffModeChanged(_lastWebMessageJson);
                    if (diffMode != null) DispatcherQueue.TryEnqueue(() => OnDiagramDiffModeChanged(diffMode));
                    break;
                }

                case WebMessageTypes.DiagramDiffFilterChanged:
                {
                    var diffFilter = V210WebMessages.ReadDiagramDiffFilterChanged(_lastWebMessageJson);
                    if (diffFilter != null) DispatcherQueue.TryEnqueue(() => OnDiagramDiffFilterChanged(diffFilter));
                    break;
                }

                case WebMessageTypes.DiagramDiffElementClick:
                {
                    var diffClick = V210WebMessages.ReadDiagramDiffElementClick(_lastWebMessageJson);
                    if (diffClick != null) DispatcherQueue.TryEnqueue(() => OnDiagramDiffElementClick(diffClick));
                    break;
                }

                case WebMessageTypes.LintHotspotClick:
                {
                    var hotspot = V210WebMessages.ReadLintHotspotClick(_lastWebMessageJson);
                    if (hotspot != null) DispatcherQueue.TryEnqueue(() => OnLintHotspotClick(hotspot));
                    break;
                }

                case WebMessageTypes.Legacy:
                    HandleLegacyWebMessage(message.Text);
                    break;

                default:
                    _logger.LogDebug($"Unhandled WebView2 message type: {message.Type}");
                    break;
            }
        }

        /// <summary>
        /// True when the message was posted by the renderer page (https://appassets/UnifiedRenderer.html…).
        /// Iframe messages normally arrive on CoreWebView2Frame events the host never subscribes to (C13).
        /// </summary>
        private static bool IsRendererMessageSource(CoreWebView2WebMessageReceivedEventArgs e)
        {
            string? source;
            try
            {
                source = e.Source;
            }
            catch (Exception)
            {
                return false;
            }

            return source != null
                && source.StartsWith($"https://{AssetsVirtualHost}/UnifiedRenderer.html", StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>
        /// Plugin sandbox frames are srcdoc documents; any other frame navigation (a plugin trying to
        /// exfiltrate through a URL, C12) is cancelled and counted against the running web plugins.
        /// </summary>
        private void PreviewBrowser_FrameNavigationStarting(CoreWebView2 sender, CoreWebView2NavigationStartingEventArgs args)
        {
            var uri = args.Uri ?? string.Empty;
            if (string.Equals(uri, "about:srcdoc", StringComparison.OrdinalIgnoreCase)
                || string.Equals(uri, "about:blank", StringComparison.OrdinalIgnoreCase))
            {
                return;
            }

            args.Cancel = true;
            OnPluginFrameNavigationBlocked(uri);
        }

        /// <summary>
        /// Records and logs (at Information level, so it is always in app.log) which Mermaid
        /// source and version the renderer actually loaded, then marks the preview ready.
        /// </summary>
        private void HandleRendererReady(WebMessage message)
        {
            var mermaidVersion = message.GetString("mermaidVersion");
            var source = message.GetString("mermaidSource");
            if (MermaidVersionResolver.TryParseVersion(mermaidVersion, out var version))
            {
                _mermaidVersion = version;
            }

            _loadedMermaidVersion = string.IsNullOrWhiteSpace(mermaidVersion) ? null : mermaidVersion;
            _loadedMermaidSource = DescribeMermaidSource(source);

            if (source == null)
            {
                // Older page without source reporting
                _logger.LogInformation($"Received ready message from UnifiedRenderer (Mermaid {mermaidVersion ?? "unknown"})");
            }
            else
            {
                _logger.LogInformation($"Mermaid.js {_loadedMermaidVersion ?? "(unknown version)"} loaded from {_loadedMermaidSource}");
                if (_mermaidLocation?.IsUserData == true && source != "data")
                {
                    _logger.LogWarning($"Mermaid.js from Data\\Mermaid could not be loaded; using {_loadedMermaidSource} instead");
                }
            }

            OnWebViewReady();
        }

        private static string DescribeMermaidSource(string? source) => source switch
        {
            "data" => @"Data\Mermaid",
            "bundled" => "bundled Assets",
            "cdn" => "CDN",
            "none" => "nowhere (Mermaid unavailable)",
            null => "unknown source",
            _ => source
        };

        private void HandleRenderComplete(WebMessage message)
        {
            var mode = message.GetString("mode") ?? "unknown";
            var renderId = message.GetInt64("renderId");
            if (renderId == null)
            {
                _logger.LogDebug($"Render completed in {mode} mode");
                return;
            }

            if (_renderTracker.TryComplete(renderId.Value))
            {
                PreviewLoadingOverlay.Visibility = Visibility.Collapsed;
                // Edit > Copy Diagram needs a rendered diagram; errors from older renders no longer apply
                UpdateDiagramCopyCommands(mode == "mermaid" || (message.GetInt32("diagrams") ?? 0) > 0);
                ClearDiagnosticsFromOlderRenders(renderId.Value);
                // v2.1: lint hotspots + broken-link markers are re-applied after each render (MainWindow.V210Lint/Workspace.cs)
                OnRenderCompleteForLint();
                _ = PushBrokenLinkMarkersAsync();
                var cached = message.GetBoolean("cached") ? " (cached)" : string.Empty;
                _logger.LogDebug($"Render {renderId} completed in {mode} mode{cached}");
            }
            else
            {
                _logger.LogDebug($"Ignoring stale render result {renderId} (latest {_renderTracker.LatestRenderId})");
            }
        }

        private void HandleRenderError(WebMessage message)
        {
            var error = LogSanitizer.Sanitize(message.GetString("error"));
            var renderId = message.GetInt64("renderId");
            if (renderId == null)
            {
                // Export renders and legacy scripts carry no render ID
                _logger.LogWarning($"Render error from WebView: {error}");
            }
            else if (_renderTracker.TryComplete(renderId.Value))
            {
                // Syntax errors are expected while typing; the preview shows them inline (with a
                // click-to-jump banner reported separately as 'diagramError')
                _logger.LogDebug($"Render {renderId} failed: {error}");
                UpdateDiagramCopyCommands(false);
            }
            else
            {
                _logger.LogDebug($"Ignoring error from stale render {renderId}: {error}");
            }
        }

        private void HandleRendererLog(WebMessage message)
        {
            // Renderer log lines may quote diagram output: never write SVG markup to app.log
            var text = LogSanitizer.Sanitize(message.GetString("message"));
            switch (message.GetString("level"))
            {
                case "error":
                    _logger.LogError($"[WebView] {text}");
                    break;
                case "warn":
                    _logger.LogWarning($"[WebView] {text}");
                    break;
                default:
                    _logger.LogDebug($"[WebView] {text}");
                    break;
            }
        }

        private void HandleDiagramAction(WebMessage message)
        {
            var action = message.GetString("action");
            var svgContent = message.GetString("svgContent");
            if (string.IsNullOrEmpty(action) || string.IsNullOrEmpty(svgContent)) return;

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
                else if ((action == "copyPng" || action == "copySvg") && TryTakePendingCopyRequest())
                {
                    // Edit > Copy Diagram Image (High-DPI) / Ctrl+Shift+C: scale, transparency and
                    // format from the High-DPI Copy Options (MainWindow.Clipboard.cs)
                    _ = CopyDiagramWithOptionsAsync(svgContent);
                }
                else if (action == "copyPng" || action == "copyAsImage")
                {
                    // Light-theme SVG from the page, rasterized at 2x on white (MainWindow.Clipboard.cs)
                    _ = CopyDiagramToClipboardAsync(svgContent, DiagramClipboardFormat.Png);
                }
                else if (action == "copySvg")
                {
                    _ = CopyDiagramToClipboardAsync(svgContent, DiagramClipboardFormat.Svg);
                }
            });
        }

        /// <summary>
        /// Runs host shortcuts forwarded from the preview. WebView2 swallows keys, so the
        /// window's keyboard accelerators don't fire while the preview has focus.
        /// </summary>
        private void HandleForwardedKey(KeyboardEventMessage key)
        {
            var noModifiers = !key.CtrlKey && !key.ShiftKey && !key.AltKey;
            switch (key.Key)
            {
                case "F11" when key.CtrlKey && !key.ShiftKey && !key.AltKey:
                    DispatcherQueue.TryEnqueue(() => ToggleFullScreen_Click(this, new RoutedEventArgs()));
                    break;

                case "F11" when noModifiers:
                    // Focus Mode (MainWindow.FocusMode.cs)
                    DispatcherQueue.TryEnqueue(ToggleFocusMode);
                    break;

                case "T" when key.CtrlKey && key.ShiftKey && !key.AltKey:
                    // Reopen Closed Tab (MainWindow.TabCommands.cs)
                    DispatcherQueue.TryEnqueue(() => _ = ReopenClosedTabAsync());
                    break;

                case "Backslash" when key.CtrlKey && !key.ShiftKey && !key.AltKey:
                    // Split Compare (MainWindow.SplitCompare.cs)
                    DispatcherQueue.TryEnqueue(ToggleSplitCompare);
                    break;

                case "P" when key.CtrlKey && !key.ShiftKey && !key.AltKey:
                    DispatcherQueue.TryEnqueue(ShowQuickOpen);
                    break;

                case "P" when key.CtrlKey && key.ShiftKey && !key.AltKey:
                    // Command Palette (MainWindow.CommandPalette.cs)
                    DispatcherQueue.TryEnqueue(ToggleCommandPalette);
                    break;

                case "X" when key.CtrlKey && key.ShiftKey && !key.AltKey:
                    // Plugin Manager (MainWindow.Plugins.cs)
                    DispatcherQueue.TryEnqueue(() => _ = OpenPluginManagerAsync());
                    break;

                case "F" when key.CtrlKey && key.ShiftKey && !key.AltKey:
                    DispatcherQueue.TryEnqueue(ShowWorkspaceSearch);
                    break;

                case "K" when key.CtrlKey && !key.ShiftKey && !key.AltKey:
                    // Insert Mermaid Template / Snippet (MainWindow.Snippets.cs)
                    DispatcherQueue.TryEnqueue(() => _ = ShowSnippetPickerAsync());
                    break;

                case "Escape":
                    DispatcherQueue.TryEnqueue(ExitFullScreenOrPresentation);
                    break;

                case "F5" when key.CtrlKey && !key.ShiftKey && !key.AltKey:
                    DispatcherQueue.TryEnqueue(() => RefreshPreview_Click(this, new RoutedEventArgs()));
                    break;

                case "F5" when key.AltKey && !key.CtrlKey && !key.ShiftKey:
                    // v2.0: Start Walkthrough of the diagram at the caret (MainWindow.Walkthrough.cs)
                    DispatcherQueue.TryEnqueue(() => ToggleWalkthrough());
                    break;

                case "F5" when noModifiers:
                    // Presentation Mode from slide 1 (MainWindow.Presentation.cs)
                    DispatcherQueue.TryEnqueue(() => TogglePresentationMode(false));
                    break;

                case "F5" when key.ShiftKey && !key.CtrlKey && !key.AltKey:
                    // Present from the slide containing the caret line
                    DispatcherQueue.TryEnqueue(() => TogglePresentationMode(true));
                    break;

                case "F7" when noModifiers:
                    DispatcherQueue.TryEnqueue(() => CheckSyntax_Click(this, new RoutedEventArgs()));
                    break;

                // v2.1 (MainWindow.V210Insights.cs): Lint & Health, Check Workspace Links, Insights Dock
                case "F7" when key.ShiftKey && !key.CtrlKey && !key.AltKey:
                    DispatcherQueue.TryEnqueue(RunLintAndShowProblems);
                    break;

                case "F7" when key.AltKey && !key.CtrlKey && !key.ShiftKey:
                    DispatcherQueue.TryEnqueue(CheckWorkspaceLinks);
                    break;

                case "Q" when key.CtrlKey && key.ShiftKey && !key.AltKey:
                    DispatcherQueue.TryEnqueue(ToggleInsightsDock);
                    break;

                case "F8" when noModifiers:
                    DispatcherQueue.TryEnqueue(CyclePanelLayout);
                    break;

                case "Tab" when key.CtrlKey && !key.AltKey:
                    DispatcherQueue.TryEnqueue(() => CycleTabsFromPreview(backwards: key.ShiftKey));
                    break;

                case "C" when key.CtrlKey && key.ShiftKey:
                    DispatcherQueue.TryEnqueue(() => CopyAsImage_Click(this, new RoutedEventArgs()));
                    break;

                case "G" when key.CtrlKey && key.ShiftKey && !key.AltKey:
                    // Git Diagram Diff & Timeline (MainWindow.DiagramHistory.cs)
                    DispatcherQueue.TryEnqueue(ToggleDiagramHistory);
                    break;

                case "M" when key.CtrlKey && key.ShiftKey && !key.AltKey:
                    // Canvas Edit toolbar (MainWindow.CanvasEdit.cs)
                    DispatcherQueue.TryEnqueue(ToggleCanvasEdit);
                    break;

                case "A" when key.CtrlKey && key.ShiftKey && !key.AltKey:
                    // AI Copilot panel (MainWindow.AiCopilot.cs)
                    DispatcherQueue.TryEnqueue(ToggleAiCopilot);
                    break;

                case "B" when key.CtrlKey && key.ShiftKey && !key.AltKey:
                    // Workspace Explorer (MainWindow.WorkspaceExplorer.cs)
                    DispatcherQueue.TryEnqueue(ToggleWorkspaceExplorer);
                    break;

                case "N" when key.CtrlKey && key.ShiftKey && !key.AltKey:
                    // Modern Diagram Studio (MainWindow.DiagramStudio.cs)
                    DispatcherQueue.TryEnqueue(() => _ = ShowModernDiagramStudioAsync());
                    break;

                // v1.8 Tool Drawer (MainWindow.ToolDrawer.cs), LAN Co-Edit (MainWindow.CoEdit.cs)
                case "L" when key.CtrlKey && key.ShiftKey && !key.AltKey:
                    DispatcherQueue.TryEnqueue(() => ToggleToolDrawer(ToolDrawerTab.Style));
                    break;

                case "K" when key.CtrlKey && key.ShiftKey && !key.AltKey:
                    DispatcherQueue.TryEnqueue(() => ToggleToolDrawer(ToolDrawerTab.Icons));
                    break;

                case "U" when key.CtrlKey && key.ShiftKey && !key.AltKey:
                    DispatcherQueue.TryEnqueue(() => ShowToolDrawer(ToolDrawerTab.Publish));
                    break;

                case "H" when key.CtrlKey && key.ShiftKey && !key.AltKey:
                    DispatcherQueue.TryEnqueue(ShowCoEditPopover);
                    break;

                // Posted by the page only while a drill trail is active (Alt+Left/Right/Up, MainWindow.SubDiagrams.cs)
                case "DrillBack":
                    DispatcherQueue.TryEnqueue(() => _ = DrillNavigateAsync(DrillAction.Back));
                    break;

                case "DrillForward":
                    DispatcherQueue.TryEnqueue(() => _ = DrillNavigateAsync(DrillAction.Forward));
                    break;

                case "DrillUp":
                    DispatcherQueue.TryEnqueue(() => _ = DrillNavigateAsync(DrillAction.Up));
                    break;

                case "Z" when key.CtrlKey && !key.AltKey:
                    // Forwarded by the page only while Canvas Edit is on
                    DispatcherQueue.TryEnqueue(CanvasUndo);
                    break;

                case "Y" when key.CtrlKey && !key.AltKey:
                    DispatcherQueue.TryEnqueue(CanvasRedo);
                    break;

                case "O" when key.CtrlKey && key.ShiftKey && !key.AltKey:
                    DispatcherQueue.TryEnqueue(ToggleOutline);
                    break;

                case "E" when key.CtrlKey && key.ShiftKey && !key.AltKey:
                    DispatcherQueue.TryEnqueue(() => RunExport(Services.Export.ExportFormat.Pdf));
                    break;

                case "=" when key.CtrlKey && !key.AltKey:
                    DispatcherQueue.TryEnqueue(() => StepZoom(ZoomTarget.Preview, 1));
                    break;

                case "-" when key.CtrlKey && !key.AltKey:
                    DispatcherQueue.TryEnqueue(() => StepZoom(ZoomTarget.Preview, -1));
                    break;

                case "0" when key.CtrlKey && !key.AltKey:
                    DispatcherQueue.TryEnqueue(() => StepZoom(ZoomTarget.Preview, 0));
                    break;
            }
        }

        /// <summary>
        /// Plain-string messages from older page/script versions.
        /// </summary>
        private void HandleLegacyWebMessage(string? text)
        {
            switch (text)
            {
                case "MermaidReady":
                    _logger.LogInformation("Received legacy MermaidReady message");
                    OnWebViewReady();
                    break;

                case "F11_PRESSED":
                    HandleForwardedKey(new KeyboardEventMessage { Type = WebMessageTypes.KeyPress, Key = "F11" });
                    break;

                case "ESCAPE_PRESSED":
                    HandleForwardedKey(new KeyboardEventMessage { Type = WebMessageTypes.KeyPress, Key = "Escape" });
                    break;

                default:
                    _logger.LogDebug($"Ignoring legacy WebView2 message: {Truncate(text, 200)}");
                    break;
            }
        }

        private void ExitFullScreenOrPresentation()
        {
            if (_isFullScreen)
            {
                ToggleFullScreen_Click(this, new RoutedEventArgs());
            }
            else if (TryExitWalkthroughOnEscape())
            {
                // v2.0: Walkthrough goes first, then Presentation, Diagram History, Focus Mode
            }
            else if (TryExitPresentationOnEscape())
            {
                // Presentation Mode (slides) goes first, then Diagram History, then Focus Mode
            }
            else if (TryExitDiagramHistoryOnEscape())
            {
                // Git Diagram Diff & Timeline closed (MainWindow.DiagramHistory.cs)
            }
            else if (TryCloseInsightsDockOnEscape())
            {
                // v2.1 Insights Dock closed while it had focus (MainWindow.V210Insights.cs)
            }
            else if (_isPresentationMode)
            {
                // Focus Mode: only when no dialog, overlay or Find bar should take Esc first
                TryExitFocusModeOnEscape();
            }
        }

        /// <summary>
        /// Shortens untrusted text for logging, replacing any SVG markup with a size placeholder.
        /// </summary>
        private static string Truncate(string? text, int maxLength) => LogSanitizer.Sanitize(text, maxLength);

        #endregion

        #region Live preview (editor TextChanged + debounce)

        private void InitializeLivePreview()
        {
            _previewDebounceTimer = new DispatcherTimer();
            _previewDebounceTimer.Tick += PreviewDebounceTimer_Tick;
            CodeEditor.TextChanged += CodeEditor_TextChanged;
        }

        /// <summary>
        /// Loads text into the editor without treating it as a user edit (no dirty flag, no
        /// debounced render — callers render immediately via <see cref="UpdatePreview"/>).
        /// </summary>
        private void SetEditorTextProgrammatically(string text)
        {
            _programmaticEditorText = text;
            CodeEditor.Text = text;
        }

        private void CodeEditor_TextChanged(TextControlBoxNS.TextControlBox sender)
        {
            try
            {
                if (_programmaticEditorText != null)
                {
                    var text = CodeEditor.Text;
                    if (string.Equals(text, _programmaticEditorText, StringComparison.Ordinal))
                    {
                        return; // Programmatic load (file open / reload / tab switch)
                    }
                    _programmaticEditorText = null; // First real edit since the load
                }

                // Typing marks the active tab dirty immediately; content is synced to the tab
                // when the (debounced) preview render reads the editor text.
                var activeTab = _tabService.ActiveTab;
                if (activeTab != null && !activeTab.IsDirty)
                {
                    _tabService.MarkDirty(activeTab.Id, true);
                    UpdateTabDirtyIndicator(activeTab.Id);
                }

                SchedulePreviewRender();

                // Diagram History with After = working tree follows the edits (MainWindow.DiagramHistory.cs)
                OnEditorTextChangedForDiagramHistory();
            }
            catch (Exception ex)
            {
                _logger.LogError($"Error handling editor text change: {ex.Message}", ex);
            }
        }

        /// <summary>
        /// Debounces preview renders while typing: renders after the user pauses, but at least
        /// once per max-wait interval during continuous typing; large documents wait longer.
        /// </summary>
        private void SchedulePreviewRender()
        {
            if (_previewDebounceTimer == null) return;

            // Size tier from the last synced content: avoids copying the whole editor text on
            // every keystroke and is accurate to within one render cycle.
            var approximateLength = _tabService.ActiveTab?.EditorContent.Length ?? _lastPreviewedCode?.Length ?? 0;
            var delay = _previewRenderScheduler.NotifyChange(Environment.TickCount64, approximateLength);
            _previewDebounceTimer.Stop();
            _previewDebounceTimer.Interval = delay > TimeSpan.Zero ? delay : TimeSpan.FromMilliseconds(1);
            _previewDebounceTimer.Start();
        }

        private void CancelPendingPreviewRender()
        {
            _previewDebounceTimer?.Stop();
            _previewRenderScheduler.Reset();
        }

        private async void PreviewDebounceTimer_Tick(object? sender, object e)
        {
            _previewDebounceTimer?.Stop();
            try
            {
                await UpdatePreview();
            }
            catch (Exception ex)
            {
                _logger.LogError($"Debounced preview render failed: {ex.Message}", ex);
            }
        }

        private void SyncActiveTabContent(string code)
        {
            var activeTab = _tabService.ActiveTab;
            if (activeTab != null && !string.Equals(activeTab.EditorContent, code, StringComparison.Ordinal))
            {
                _tabService.UpdateTabContent(activeTab.Id, code);
            }
        }

        #endregion

        #region Rendering

        /// <summary>
        /// Renders the editor content immediately (file open, tab switch, refresh, and the
        /// debounced live preview). Skipped while the preview panel is hidden; the render is
        /// deferred until the preview is shown again.
        /// </summary>
        private async Task UpdatePreview()
        {
            // An explicit render supersedes any pending debounced render
            CancelPendingPreviewRender();

            try
            {
                if (PreviewBrowser?.CoreWebView2 == null)
                {
                    _logger.LogDebug("WebView not initialized yet");
                    return;
                }

                var code = CodeEditor.Text;
                SyncActiveTabContent(code);

                if (code == _lastPreviewedCode)
                {
                    return; // Skip if the code hasn't changed
                }

                // When no file is loaded, use empty extension to let content detection work
                var fileExtension = !string.IsNullOrEmpty(_currentFilePath)
                    ? Path.GetExtension(_currentFilePath).TrimStart('.')
                    : string.Empty;

                if (!IsPreviewVisible && !_forcePreviewRenderForExport)
                {
                    // Editor Only: skip the WebView render until the preview is shown again, but
                    // keep the detected content type and export state current.
                    _previewRenderDeferred = true;
                    _renderTracker.Invalidate(_tabService.ActiveTab?.Id ?? Guid.Empty);
                    if (!string.IsNullOrWhiteSpace(code))
                    {
                        // Detection results are cached by content: unchanged text is not re-scanned
                        var detected = _contentTypeDetector.DetectContentType(code, fileExtension);
                        if (detected != ContentType.Unknown)
                        {
                            _currentContentType = detected;
                            UpdateExportContent(code);
                        }
                    }
                    _logger.LogDebug("Preview hidden; render deferred until it is shown");
                    return;
                }
                _previewRenderDeferred = false;

                var ticket = _renderTracker.Begin(_tabService.ActiveTab?.Id ?? Guid.Empty);

                // If the editor is empty, clear the preview (and its click-to-navigate markers)
                if (string.IsNullOrWhiteSpace(code))
                {
                    await ClearPreviewAsync(ticket);
                    _lastPreviewedCode = code;
                    return;
                }

                // Create rendering context (content type detection is cached by exact content,
                // so unchanged text is not re-scanned)
                var context = new RenderingContext
                {
                    FileExtension = fileExtension,
                    FilePath = _currentFilePath,
                    EnableMermaidInMarkdown = true,
                    Theme = PreviewTheme, // App theme (View > Theme), or light while exporting PDF/HTML
                    StyleSettings = _styleSettingsService.LoadSettings()
                };

                // Use orchestrator to render content
                var renderResult = await _renderingOrchestrator.RenderAsync(code, context);

                if (!_renderTracker.IsCurrent(ticket))
                {
                    _logger.LogDebug($"Render {ticket.RenderId} superseded before script execution");
                    return;
                }

                if (!renderResult.Success)
                {
                    _logger.LogError($"Rendering failed: {renderResult.ErrorMessage}");
                    return;
                }

                _currentContentType = renderResult.DetectedContentType;
                _logger.LogDebug($"Detected content type: {_currentContentType}");

                CheckForSyntaxIssues(code);

                // Execute appropriate JavaScript rendering based on content type
                var rendered = await ExecuteRenderingScript(code, renderResult.DetectedContentType, context, ticket);

                // Only mark as previewed if the render actually executed
                if (!rendered)
                {
                    return;
                }

                UpdateExportContent(code);
                _lastPreviewedCode = code;
            }
            catch (Exception ex)
            {
                _logger.LogError($"Error in UpdatePreview: {ex.Message}", ex);
            }
        }

        /// <summary>
        /// Keeps the export ViewModel in sync with the previewed content so the export menu is enabled.
        /// </summary>
        private void UpdateExportContent(string code)
        {
            EnsureMarkdownToWordInitialized();
            if (_markdownToWordViewModel == null) return;

            if (_currentContentType == ContentType.Markdown || _currentContentType == ContentType.MarkdownWithMermaid)
            {
                _markdownToWordViewModel.UpdateMarkdownContent(code);
            }
            else if (_currentContentType == ContentType.Mermaid)
            {
                // Wrap Mermaid diagram in Markdown format for export
                var wrappedContent = $"# Mermaid Diagram\n\n```mermaid\n{code}\n```";
                _markdownToWordViewModel.UpdateMarkdownContent(wrappedContent);
            }
        }

        private async Task<bool> ExecuteRenderingScript(string content, ContentType contentType, RenderingContext context, RenderTicket? ticket = null)
        {
            // Check if WebView is ready
            if (!_isWebViewReady)
            {
                _logger.LogDebug("WebView not ready yet, skipping render");
                return false;
            }

            var renderTicket = ticket ?? _renderTracker.Begin(_tabService.ActiveTab?.Id ?? Guid.Empty);
            var theme = context.Theme.ToString().ToLower();
            var renderOptionsJson = BuildRenderOptionsJson(content, contentType, renderTicket);

            // The document text is JSON-encoded exactly once: by the renderer's script generator,
            // or here only when falling back to the inline script.
            string script;

            switch (contentType)
            {
                case ContentType.Mermaid:
                    var mermaidRenderer = _renderingOrchestrator.GetRenderer(ContentType.Mermaid) as MermaidRenderer;
                    script = mermaidRenderer?.GenerateRenderScript(content, theme, renderOptionsJson)
                        ?? $"if (window.renderMermaid) {{ window.renderMermaid({JsonSerializer.Serialize(content)}, '{theme}', {renderOptionsJson}); }}";
                    break;

                case ContentType.Markdown:
                case ContentType.MarkdownWithMermaid:
                    var markdownRenderer = _renderingOrchestrator.GetRenderer(ContentType.Markdown) as MarkdownRenderer;
                    var enableMermaid = contentType == ContentType.MarkdownWithMermaid || context.EnableMermaidInMarkdown;
                    // Reuse the settings already loaded for this render's context
                    var styleSettings = context.StyleSettings ?? _styleSettingsService.LoadSettings();
                    script = markdownRenderer?.GenerateRenderScript(content, enableMermaid, theme, styleSettings, context.FilePath, renderOptionsJson)
                        ?? $"if (window.renderMarkdown) {{ window.renderMarkdown({JsonSerializer.Serialize(content)}, {enableMermaid.ToString().ToLower()}, '{theme}', null, {JsonSerializer.Serialize(context.FilePath)}, {renderOptionsJson}); }}";
                    break;

                default:
                    _logger.LogWarning($"Unknown content type: {contentType}, defaulting to Mermaid");
                    script = $"if (window.renderMermaid) {{ window.renderMermaid({JsonSerializer.Serialize(content)}, '{theme}', {renderOptionsJson}); }}";
                    break;
            }

            try
            {
                // Starts the (queued, async) render in the page; completion arrives as a
                // 'renderComplete' message carrying this render ID.
                await PreviewBrowser.ExecuteScriptAsync(script);

                // Hide loading overlay now that content is rendering
                PreviewLoadingOverlay.Visibility = Visibility.Collapsed;
                return true;
            }
            catch (Exception ex)
            {
                _logger.LogError($"Error executing render script: {ex.Message}", ex);
                return false;
            }
        }

        /// <summary>
        /// Clears the preview and supersedes any in-flight render, dropping stale scroll markers
        /// and click-to-navigate data.
        /// </summary>
        private async Task ClearPreviewAsync(RenderTicket? ticket = null)
        {
            var clearTicket = ticket ?? _renderTracker.Invalidate(_tabService.ActiveTab?.Id ?? Guid.Empty);
            ClearDiagnostics();
            UpdateDiagramCopyCommands(false);
            if (PreviewBrowser?.CoreWebView2 == null) return;

            try
            {
                await PreviewBrowser.ExecuteScriptAsync(
                    $"if (window.clearPreview) {{ window.clearPreview({clearTicket.RenderId}); }} " +
                    "else { var c = document.getElementById('content-container'); if (c) { c.innerHTML = ''; } }");
            }
            catch (Exception ex)
            {
                _logger.LogWarning($"Failed to clear preview: {ex.Message}");
            }
        }

        /// <summary>
        /// Renders every deferred (off-screen) diagram before an export reads the preview DOM.
        /// Returns false if the renderer is unavailable or did not finish within the timeout.
        /// </summary>
        private async Task<bool> EnsureAllDiagramsRenderedAsync()
        {
            if (!_isWebViewReady || PreviewBrowser?.CoreWebView2 == null) return false;

            var requestId = ++_nextDiagramRequestId;
            var completion = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            _pendingDiagramRequests[requestId] = completion;
            try
            {
                await PreviewBrowser.ExecuteScriptAsync(
                    $"if (window.renderAllPendingDiagrams) {{ window.renderAllPendingDiagrams({requestId}); }} " +
                    $"else {{ window.chrome.webview.postMessage({{ type: 'allDiagramsRendered', requestId: {requestId}, success: true }}); }}");

                var finished = await Task.WhenAny(completion.Task, Task.Delay(PendingDiagramsTimeout));
                if (finished != completion.Task)
                {
                    _logger.LogWarning("Timed out waiting for deferred diagrams to render");
                    return false;
                }
                return await completion.Task;
            }
            catch (Exception ex)
            {
                _logger.LogWarning($"Failed to render deferred diagrams: {ex.Message}");
                return false;
            }
            finally
            {
                _pendingDiagramRequests.Remove(requestId);
            }
        }

        private void OnRenderingStateChanged(object? sender, RenderingStateChangedEventArgs e)
        {
            _logger.LogDebug($"Rendering state changed: {e.State}");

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

        #endregion
    }
}
