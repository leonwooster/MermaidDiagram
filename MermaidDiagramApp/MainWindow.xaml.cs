// MainWindow.xaml.cs
// Core partial class file for MainWindow. Contains constructor, field/property declarations,
// initialization orchestration (MainWindow_Loaded), window lifecycle (MainWindow_Closed),
// window state restoration, syntax issue checking, and WinRT interop helpers.
//
// Partial class files by concern:
//   MainWindow.WebView.cs       — WebView2 initialization, JSON message bridge, live preview, rendering
//   MainWindow.UI.cs            — New diagram templates, fullscreen/presentation, menu/toolbar handlers
//   MainWindow.FileOps.cs       — File open/save/close, recent files, dialog utilities
//   MainWindow.Export.cs        — SVG/PNG export, Mermaid.js update management, about/log handlers
//   MainWindow.RenderMode.cs    — Render mode overrides, zoom/pan controls, content type indicators
//   MainWindow.Builder.cs       — Visual builder panel visibility and canvas wiring
//   MainWindow.FindReplace.cs   — Find & Replace bar above the editor (Ctrl+F / Ctrl+H / F3)
//   MainWindow.Outline.cs       — Collapsible Markdown outline rail (Ctrl+Shift+O)
//   MainWindow.ViewLayout.cs    — Remembers the Outline / panel layout toggles across launches
//   MainWindow.ScrollSync.cs    — Click-to-sync, continuous Sync Scroll (View > Sync Scroll) and scroll-to-line
//   MainWindow.MarkdownToWord.cs — Markdown-to-Word export dialogs and progress
//   MainWindow.CommandLine.cs   — Opening files from the command line / Explorer / other instances
//   MainWindow.Session.cs       — Session restore (Data\session.json) and the unsaved-changes prompt on close
//   MainWindow.FileWatch.cs     — Live reload of all open files changed on disk, per-tab conflict InfoBar
//   MainWindow.Theme.cs         — System / Light / Dark theme, preview zoom and editor font size, status notes
//   MainWindow.Clipboard.cs     — Copy as Image, per-diagram Copy PNG (2x) / Copy SVG
//   MainWindow.Workspace.cs     — Open Folder workspace, Files | Outline sidebar switcher
//   MainWindow.QuickOpen.cs     — Quick Open (Ctrl+P) and Search in Workspace (Ctrl+Shift+F)
//   MainWindow.Diagnostics.cs   — Click-to-jump Mermaid syntax error diagnostics
//   MainWindow.FocusMode.cs     — Focus / Presentation Mode (F11)
//   MainWindow.AppUpdate.cs     — GitHub release update check (Help > Check for App Updates…)
//   MainWindow.Snippets.cs      — Mermaid template / custom snippet picker (Ctrl+K), Save Selection as Snippet
//   MainWindow.GitDiff.cs       — Git status badges in the Files sidebar, Compare with HEAD / Saved File
//   MainWindow.BatchExport.cs   — File > Batch Export Workspace… (HTML / SVG / PNG / PDF / slide deck)
//   MainWindow.TabCommands.cs   — Tab context menu, middle-click close, Reopen Closed Tab (Ctrl+Shift+T)
//   MainWindow.SplitCompare.cs  — Split Compare (Ctrl+\): another tab or a reference file beside the document
//   MainWindow.ThemeStudio.cs   — Theme Studio dialog, diagram theme presets, export theme config
//   MainWindow.Inspector.cs     — Click-to-jump Diagram Inspector popover (rename, click links)
//   MainWindow.DiagramIndex.cs  — Diagrams sidebar view: every Mermaid diagram in the workspace
//   MainWindow.Presentation.cs  — Presentation Mode (F5 / Shift+F5): slides on top of Focus Mode
//   MainWindow.SlideDeckExport.cs — File > Export Slide Deck (HTML)…

using System;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using WinRT;
using MermaidDiagramApp.ViewModels;
using MermaidDiagramApp.Services;
using MermaidDiagramApp.Services.Logging;
using MermaidDiagramApp.Services.Rendering;
using MermaidDiagramApp.Models;
using Microsoft.UI.Windowing;
using Microsoft.UI;

namespace MermaidDiagramApp
{
    /// <summary>
    /// Main application window. Split across partial class files by concern.
    /// </summary>
    public sealed partial class MainWindow : Window
    {
        private bool _isWebViewReady = false;
        private string? _lastPreviewedCode = "";
        private bool _isFullScreen = false;
        private bool _isPresentationMode = false;
        private bool _isPanModeEnabled = false;
        private bool _isBuilderVisible = false;
        private readonly MermaidLinter _linter;
        private Version? _mermaidVersion;
        private readonly ILogger _logger;
        
        // Rendering orchestration components
        private readonly RenderingOrchestrator _renderingOrchestrator;
        private readonly IContentTypeDetector _contentTypeDetector;
        private readonly ContentRendererFactory _rendererFactory;
        private ContentType _currentContentType = ContentType.Unknown;
        private string _currentFilePath = string.Empty;
        private readonly MarkdownStyleSettingsService _styleSettingsService;
        private readonly DiagramFileService _diagramFileService;
        private readonly RecentFilesService _recentFilesService;
        private readonly IFileOperationsService _fileOperationsService;
        private readonly ISearchService _searchService;
        private readonly IMermaidUpdateService _mermaidUpdateService;
        private readonly IExportService _exportService;
        private readonly IZoomPanelService _zoomPanelService;
        private readonly IDiagramExportService _diagramExportService;
        private readonly ITabService _tabService;
        private readonly IClipboardService _clipboardService;

        /// <summary>
        /// Set by the first Loaded event; Loaded can fire again (e.g. when the content is
        /// re-attached), which must not re-run WebView2 initialization or re-wire handlers.
        /// </summary>
        private bool _isWindowLoaded;

        /// <summary>
        /// Set as the last statement of the constructor. XAML initial state (SelectedIndex, IsChecked,
        /// IsSelected, IsOn, Value, Text) raises SelectionChanged / Checked / Toggled / ValueChanged /
        /// TextChanged synchronously inside InitializeComponent(), before later named controls and the
        /// constructor body exist; every such handler wired in MainWindow.xaml returns early until this
        /// is true (v2.0.1 startup crash fix, E_XAMLPARSEFAILED 0x802B000A). Pinned by XamlStartupSafetyTests.
        /// </summary>
        private bool _isWindowInitialized;

        /// <summary>
        /// Set once the window has closed; late callbacks (file watcher, timers) check it.
        /// </summary>
        private bool _isClosed;

        /// <summary>
        /// Gets the MainWindowViewModel for data binding and command routing.
        /// WinUI 3 Window doesn't have DataContext, so we expose it as a property.
        /// </summary>
        public MainWindowViewModel ViewModel { get; }

        public DiagramBuilderViewModel BuilderViewModel { get; }

        public MainWindow(
            MainWindowViewModel viewModel,
            RenderingOrchestrator renderingOrchestrator,
            IContentTypeDetector contentTypeDetector,
            ContentRendererFactory rendererFactory,
            DiagramFileService diagramFileService,
            RecentFilesService recentFilesService,
            MarkdownStyleSettingsService styleSettingsService,
            MermaidLinter linter,
            ILogger logger,
            IFileOperationsService fileOperationsService,
            ISearchService searchService,
            IMermaidUpdateService mermaidUpdateService,
            IExportService exportService,
            IZoomPanelService zoomPanelService,
            IDiagramExportService diagramExportService,
            ITabService tabService,
            IClipboardService clipboardService)
        {
            this.InitializeComponent();

            // v2.0.2: closed InfoBars collapse so their margins don't leave blank bands (e.g. above the menu bar)
            InitializeInfoBarLayoutSync();

            // Store ViewModel
            ViewModel = viewModel ?? throw new ArgumentNullException(nameof(viewModel));

            // Store injected services
            _renderingOrchestrator = renderingOrchestrator ?? throw new ArgumentNullException(nameof(renderingOrchestrator));
            _contentTypeDetector = contentTypeDetector ?? throw new ArgumentNullException(nameof(contentTypeDetector));
            _rendererFactory = rendererFactory ?? throw new ArgumentNullException(nameof(rendererFactory));
            _diagramFileService = diagramFileService ?? throw new ArgumentNullException(nameof(diagramFileService));
            _recentFilesService = recentFilesService ?? throw new ArgumentNullException(nameof(recentFilesService));
            _styleSettingsService = styleSettingsService ?? throw new ArgumentNullException(nameof(styleSettingsService));
            _linter = linter ?? throw new ArgumentNullException(nameof(linter));
            _logger = logger ?? throw new ArgumentNullException(nameof(logger));
            _fileOperationsService = fileOperationsService ?? throw new ArgumentNullException(nameof(fileOperationsService));
            _searchService = searchService ?? throw new ArgumentNullException(nameof(searchService));
            _mermaidUpdateService = mermaidUpdateService ?? throw new ArgumentNullException(nameof(mermaidUpdateService));
            _exportService = exportService ?? throw new ArgumentNullException(nameof(exportService));
            _zoomPanelService = zoomPanelService ?? throw new ArgumentNullException(nameof(zoomPanelService));
            _diagramExportService = diagramExportService ?? throw new ArgumentNullException(nameof(diagramExportService));
            _tabService = tabService ?? throw new ArgumentNullException(nameof(tabService));
            _clipboardService = clipboardService ?? throw new ArgumentNullException(nameof(clipboardService));

            // Wire ViewModel callback delegates to MainWindow UI methods
            ViewModel.RequestNewDiagram = diagramType => NewDiagram(diagramType);
            ViewModel.RequestOpenFile = () => Open_Click(this, new RoutedEventArgs());
            ViewModel.RequestSaveFile = () => Save_Click(this, new RoutedEventArgs());
            ViewModel.RequestExportSvg = () => ExportSvg_Click(this, new RoutedEventArgs());
            ViewModel.RequestExportPng = () => ExportPng_Click(this, new RoutedEventArgs());
            ViewModel.RequestFind = () => Find_Click(this, new RoutedEventArgs());
            ViewModel.RequestCheckSyntax = () => CheckSyntax_Click(this, new RoutedEventArgs());
            ViewModel.RequestExit = () => Exit_Click(this, new RoutedEventArgs());

            BuilderViewModel = new DiagramBuilderViewModel();
            BuilderPanel.DataContext = BuilderViewModel;
            BuilderViewModel.PropertyChanged += DiagramBuilderViewModel_PropertyChanged;

            // Subscribe to rendering state changes
            _renderingOrchestrator.RenderingStateChanged += OnRenderingStateChanged;

            CodeEditor.EnableSyntaxHighlighting = true;
            CodeEditor.SelectSyntaxHighlightingById(TextControlBoxNS.SyntaxHighlightID.Markdown);
            
            if (this.Content is FrameworkElement content)
            {
                content.Loaded += MainWindow_Loaded;
            }
            this.Closed += MainWindow_Closed;
            
            // Add keyboard event handler to PreviewBrowser to handle Escape key when WebView has focus
            PreviewBrowser.KeyDown += PreviewBrowser_KeyDown;
            
            _ = CheckForMermaidUpdatesAsync();
            _ = CheckForAppUpdatesOnStartupAsync();
            UpdateBuilderVisibility(); // Ensure builder is hidden on startup
            
            // Restore window state on startup
            _ = RestoreWindowStateAsync();
            
            // Initialize synchronized scrolling
            InitializeSynchronizedScrolling();

            // Live preview: editor TextChanged marks the tab dirty and debounces preview renders
            InitializeLivePreview();
            
            // Initialize zoom panel wiring
            InitializeZoomPanel();

            // Tab strip scrolling, mouse wheel, overflow menu and drag-and-drop reordering
            InitializeTabStrip();

            // Find & Replace bar and outline rail
            InitializeFindReplace();
            InitializeOutline();

            // Workspace folder (Files sidebar view), Quick Open (Ctrl+P) and Search in Workspace (Ctrl+Shift+F)
            InitializeWorkspace();
            InitializeQuickOpen();

            // Saved Outline / panel layout toggles, applied before any file is opened
            RestoreViewLayout();

            // Theme (whole window, title bar, editor, preview background), preview zoom and editor
            // font size, applied before the window is shown so nothing flashes or jumps
            InitializeThemeAndZoom();

            // Watch every open file for external changes; session save triggers + close guard
            InitializeFileWatching();
            InitializeSession();
            InitializeExportUi();

            // v1.5: diagram theme presets (before the first render), tab commands / Reopen Closed Tab,
            // Split Compare and the Diagram Inspector toggle
            InitializeThemeStudio();
            InitializeTabCommands();
            InitializeSplitCompare();
            InitializeInspector();

            // v1.6: High-DPI copy options menu, Watch & Auto-Export scheduler
            InitializeCopyOptions();
            InitializeAutoExport();

            // Create an initial Untitled tab if none exist
            if (_tabService.Tabs.Count == 0)
            {
                var untitledTab = _tabService.AddTab(string.Empty, string.Empty, ContentType.Unknown);
                _tabService.SetActiveTab(untitledTab.Id);
                SyncTabBarFromService();
            }

            // Last: XAML state-change handlers may run from here on (see _isWindowInitialized)
            _isWindowInitialized = true;
        }

        private async void MainWindow_Loaded(object sender, RoutedEventArgs e)
        {
            // Guard against double initialization if Loaded is raised more than once
            if (_isWindowLoaded) return;
            _isWindowLoaded = true;
            if (sender is FrameworkElement root)
            {
                root.Loaded -= MainWindow_Loaded;
            }

            try
            {
                // Populate recent files menu and wire builder before WebView2 init
                // so the UI shell is interactive immediately
                PopulateRecentFilesMenu();
                InitializeBuilderWiring();

                // v1.7 AI Copilot panel state + legacy key migration on the thread pool (MainWindow.AiCopilot.cs)
                InitializeAiCopilot();

                // v1.8 Tool Drawer / drill-down / style inspector, icon packs + publish, co-edit + snapshots
                InitializeSubDiagramsAndStyle();
                InitializeIconPacksAndPublish();
                InitializeCoEditAndSnapshot();

                // v1.9 plugins (discovery + registry; web plugins load when the page posts pluginRuntimeReady),
                // then the Command Palette, plugin menus and draw.io flows (MainWindow.Plugins/CommandPalette/Drawio.cs)
                InitializePlugins();
                InitializeCommandPaletteAndDrawio();

                // v2.1 Insights Dock: Problems / Links / Changes, lint hotspots (MainWindow.V210Insights.cs)
                InitializeInsightsDock();

                // XamlRoot is now available, so command-line files may show dialogs. They load
                // into the editor right away, in parallel with the WebView2 initialization below.
                _contentLoadedTcs.TrySetResult();

                // Reopen the last session's tabs first; requested files wait for it, then open on top
                _ = RestoreSessionAsync();

                // Drop recent files that no longer exist, off the UI thread
                _ = RefreshRecentFilesAsync();

                await InitializeWebViewAsync();
            }
            catch (Exception ex)
            {
                _logger.LogError($"Error during window initialization: {ex.Message}", ex);
                _contentLoadedTcs.TrySetResult();
                _sessionRestoredTcs.TrySetResult();
            }
        }

        private void MainWindow_Closed(object sender, WindowEventArgs args)
        {
            if (_isClosed) return;
            _isClosed = true;

            // Focus Mode is full screen: put the normal window back so its size and position are saved
            ExitFocusModeBeforeClose();

            // An in-flight AI Copilot request is cancelled with the window
            CleanupAiCopilot();

            // Save window state before tearing anything down
            try
            {
                var appWindow = GetAppWindowForCurrentWindow();
                WindowStateManager.SaveWindowState(appWindow);
            }
            catch (Exception ex)
            {
                _logger.LogWarning($"Failed to save window state: {ex.Message}");
            }

            // Outline / panel layout toggles (also saved on every change); picks up splitter drags
            SaveViewLayout(captureSplitWidths: true);

            // Open tabs (session.json) from cached values, plus zoom / font size, before teardown
            SaveSessionNow();
            SaveEditorViewSettings();

            try
            {
                CleanupOnClose();
            }
            catch (Exception ex)
            {
                _logger.LogWarning($"Error during window cleanup: {ex.Message}");
            }

            // The background log writer is flushed and stopped by App after this handler
            _logger.LogInformation("Main window resources released");
        }

        /// <summary>
        /// Stops timers and the file watcher, detaches WebView2 and service event handlers, and
        /// releases anyone still waiting on the renderer.
        /// </summary>
        private void CleanupOnClose()
        {
            // Timers
            if (_previewDebounceTimer != null)
            {
                _previewDebounceTimer.Stop();
                _previewDebounceTimer.Tick -= PreviewDebounceTimer_Tick;
            }
            _clipboardStatusTimer?.Stop();
            _statusNoteTimer?.Stop();
            CleanupSession();
            CleanupThemeAndZoom();
            CleanupFocusMode();
            CleanupWorkspace();
            CleanupSynchronizedScrolling();
            CleanupBatchExport();
            CleanupThemeStudio();
            CleanupTabCommands();
            CleanupSplitCompare();
            CleanupAutoExport();
            CleanupDiagramHistory();
            StopCoEditOnClose();
            // v1.9: kill sidecars, unload the plugin runtime, then end the draw.io bridge
            CleanupPlugins();
            CleanupDrawio();

            // File watcher and pending reloads
            ShutdownFileWatching();

            // WebView2 subscriptions
            if (PreviewBrowser != null)
            {
                PreviewBrowser.NavigationCompleted -= PreviewBrowser_NavigationCompleted;
                PreviewBrowser.KeyDown -= PreviewBrowser_KeyDown;
                if (PreviewBrowser.CoreWebView2 != null)
                {
                    PreviewBrowser.CoreWebView2.WebMessageReceived -= CoreWebView2_WebMessageReceived;
                    PreviewBrowser.CoreWebView2.FrameNavigationStarting -= PreviewBrowser_FrameNavigationStarting;
                }
            }

            // Pending export waits
            foreach (var pending in _pendingDiagramRequests.Values)
            {
                pending.TrySetResult(false);
            }
            _pendingDiagramRequests.Clear();

            // Editor, service and view-model subscriptions
            CleanupFindReplace();
            CleanupOutline();
            CodeEditor.TextChanged -= CodeEditor_TextChanged;
            CodeEditor.PointerPressed -= CodeEditor_PointerPressed;
            _renderingOrchestrator.RenderingStateChanged -= OnRenderingStateChanged;
            _zoomPanelService.StateChanged -= OnZoomPanelStateChanged;
            _tabService.ActiveTabChanged -= OnActiveTabChangedForZoomPanel;
            BuilderViewModel.PropertyChanged -= DiagramBuilderViewModel_PropertyChanged;
            if (_markdownToWordViewModel != null)
            {
                _markdownToWordViewModel.PropertyChanged -= MarkdownToWordViewModel_PropertyChanged;
            }

            // Unblock anything still waiting for the window content
            _contentLoadedTcs.TrySetResult();
        }

        /// <summary>A service from the app's DI container (App.ConfigureServices), or null outside the app.</summary>
        private static T? ResolveAppService<T>() where T : class
        {
            try
            {
                return App.Services?.GetService(typeof(T)) as T;
            }
            catch (Exception)
            {
                return null;
            }
        }

        private void CheckForSyntaxIssues(string code)
        {
            if (_mermaidVersion == null) return;

            // Only lint pure Mermaid content, not Markdown
            if (_currentContentType == ContentType.Markdown || _currentContentType == ContentType.MarkdownWithMermaid)
            {
                LinterInfoBar.IsOpen = false;
                return;
            }

            var issues = _linter.Lint(code, _mermaidVersion);
            if (issues.Any())
            {
                var issue = issues.First(); // For now, just handle the first issue
                LinterInfoBar.Message = issue.Description;

                var fixButton = new Button { Content = "Fix it" };
                fixButton.Click += (s, args) =>
                {
                    CodeEditor.Text = issue.ProposeFix(CodeEditor.Text);
                    LinterInfoBar.IsOpen = false;
                };
                LinterInfoBar.ActionButton = fixButton;
                LinterInfoBar.IsOpen = true;
            }
            else
            {
                LinterInfoBar.IsOpen = false;
            }
        }

        private AppWindow GetAppWindowForCurrentWindow()
        {
            IntPtr hWnd = WinRT.Interop.WindowNative.GetWindowHandle(this);
            WindowId myWndId = Win32Interop.GetWindowIdFromWindow(hWnd);
            return AppWindow.GetFromWindowId(myWndId);
        }

        private async Task RestoreWindowStateAsync()
        {
            try
            {
                var windowState = await WindowStateManager.LoadWindowStateAsync();
                if (windowState != null)
                {
                    var appWindow = GetAppWindowForCurrentWindow();
                    
                    // Restore position and size
                    appWindow.MoveAndResize(new Windows.Graphics.RectInt32
                    {
                        X = windowState.X,
                        Y = windowState.Y,
                        Width = windowState.Width,
                        Height = windowState.Height
                    });
                    
                    // Restore maximized state
                    if (windowState.IsMaximized && appWindow.Presenter is OverlappedPresenter presenter)
                    {
                        presenter.Maximize();
                    }
                }
            }
            catch (Exception ex)
            {
                _logger.LogError($"Failed to restore window state: {ex.Message}", ex);
            }
        }

        [ComImport, Guid("3E68D4BD-7135-4D10-8018-9FB6D9F33FA1"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        public interface IInitializeWithWindow
        {
            void Initialize([In] IntPtr hwnd);
        }

        public static class WinRT_InterOp
        {
            public static void InitializeWithWindow(object target, object window)
            {
                var window_hwnd = WinRT.Interop.WindowNative.GetWindowHandle(window);
                var initializeWithWindow = target.As<IInitializeWithWindow>();
                initializeWithWindow.Initialize(window_hwnd);
            }

        }
    }
}
