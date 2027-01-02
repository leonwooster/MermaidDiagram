using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Data;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Navigation;
using Windows.ApplicationModel;
using Windows.ApplicationModel.Activation;
using Windows.Foundation;
using Windows.Foundation.Collections;
using MermaidDiagramApp.Services;
using MermaidDiagramApp.Services.Logging;
using MermaidDiagramApp.Services.Rendering;
using Windows.Storage;

// To learn more about WinUI, the WinUI project structure,
// and more about our project templates, see: http://aka.ms/winui-project-info.

namespace MermaidDiagramApp
{
    /// <summary>
    /// Provides application-specific behavior to supplement the default Application class.
    /// </summary>
    public partial class App : Application
    {
        private Window? _window;
        private readonly ILogger _logger;

        /// <summary>
        /// Gets the application-wide service provider for dependency injection.
        /// </summary>
        public static IServiceProvider Services { get; private set; } = null!;

        /// <summary>
        /// Initializes the singleton application object.  This is the first line of authored code
        /// executed, and as such is the logical equivalent of main() or WinMain().
        /// </summary>
        public App()
        {
            InitializeComponent();
            InitializeLogging();
            _logger = LoggingService.Instance.GetLogger<App>();
            HookUnhandledExceptionLogging();
            Services = ConfigureServices();
        }

        /// <summary>
        /// Invoked when the application is launched.
        /// </summary>
        /// <param name="args">Details about the launch request and process.</param>
        protected override void OnLaunched(Microsoft.UI.Xaml.LaunchActivatedEventArgs args)
        {
            // Startup failures (e.g. a XamlParseException from MainWindow.InitializeComponent) are
            // logged in full and flushed before the crash, so Data\Logs\app.log always shows the cause
            try
            {
                _logger.Log(LogLevel.Information, "Application launching");
                _logger.Log(LogLevel.Information, MermaidDiagramApp.Services.PackageIdentity.DescribeEdition(
                    MermaidDiagramApp.Services.PackageIdentity.Current, MermaidDiagramApp.Services.AppStoragePaths.Current.DataRootKind));

                // CLI headless modes (no window): "--diff-pr …" writes a PR diagram diff / drift report
                // (App.CliPrDiff.cs; checked first so "--diff-pr … --export" is rejected by its parser),
                // "--export <file|folder> --format <html|svg|png|pdf>" exports (App.CliExport.cs).
                // Any other command line is a normal launch.
                if (TryRunCliPrDiff()) return; if (TryRunCliExport()) return;

                var startupArgs = GetStartupArguments();

                // Single instance: if the app is already running, hand the files to it (new tab in the
                // existing window) and exit. Plain launches without files keep opening a new window.
                var singleInstance = new SingleInstanceService(_logger);
                if (!singleInstance.TryClaimPrimary()
                    && startupArgs.HasFileRequests
                    && !startupArgs.NewWindow
                    && singleInstance.TryForwardToPrimary(startupArgs.RequestedPaths))
                {
                    _logger.Log(LogLevel.Information, "Files forwarded to the running instance; exiting");
                    singleInstance.Dispose();
                    Exit();
                    return;
                }

                var viewModel = Services.GetRequiredService<ViewModels.MainWindowViewModel>();
                _window = new MainWindow(
                    viewModel,
                    Services.GetRequiredService<RenderingOrchestrator>(),
                    Services.GetRequiredService<IContentTypeDetector>(),
                    Services.GetRequiredService<ContentRendererFactory>(),
                    Services.GetRequiredService<DiagramFileService>(),
                    Services.GetRequiredService<RecentFilesService>(),
                    Services.GetRequiredService<MarkdownStyleSettingsService>(),
                    Services.GetRequiredService<MermaidLinter>(),
                    Services.GetRequiredService<ILogger>(),
                    Services.GetRequiredService<IFileOperationsService>(),
                    Services.GetRequiredService<ISearchService>(),
                    Services.GetRequiredService<IMermaidUpdateService>(),
                    Services.GetRequiredService<IExportService>(),
                    Services.GetRequiredService<IZoomPanelService>(),
                    Services.GetRequiredService<IDiagramExportService>(),
                    Services.GetRequiredService<ITabService>(),
                    Services.GetRequiredService<IClipboardService>()
                );

                // Only the primary instance's window (not --new-window) restores and saves the session,
                // so a second window never overwrites the user's open tabs
                ((MainWindow)_window).ConfigureSession(
                    singleInstance.IsPrimary && !startupArgs.NewWindow,
                    startupArgs.FilePaths);

                _window.Activate();
                _logger.Log(LogLevel.Information, "Main window activated");

                // Flush and stop the background log writer when the window closes
                _window.Closed += (s, e) =>
                {
                    _logger.Log(LogLevel.Information, "Main window closed; shutting down");
                    LoggingService.Instance.Shutdown();
                };

                var mainWindow = (MainWindow)_window;
                if (singleInstance.IsPrimary)
                {
                    singleInstance.FilesReceived += (s, paths) =>
                    {
                        var request = CommandLineFileArguments.ParseForwardedPaths(paths, Environment.CurrentDirectory);
                        mainWindow.DispatcherQueue.TryEnqueue(() => mainWindow.OpenExternalFiles(request, bringToFront: true));
                    };
                    singleInstance.StartListening();
                    _window.Closed += (s, e) => singleInstance.Dispose();
                }

                if (startupArgs.HasFileRequests)
                {
                    _logger.Log(LogLevel.Information, $"Opening {startupArgs.RequestedPaths.Count} file(s) from command line");
                    mainWindow.OpenExternalFiles(startupArgs, bringToFront: false);
                }
            }
            catch (Exception ex)
            {
                LogFatalException("OnLaunched / MainWindow startup", ex, reportedMessage: null, isTerminating: true);
                throw;
            }
        }

        /// <summary>
        /// Logs every unhandled exception with its type, HRESULT, message, inner exceptions and stack
        /// trace (CrashReportFormatter), flushing app.log synchronously when the process is going down.
        /// </summary>
        private void HookUnhandledExceptionLogging()
        {
            // UI thread (XAML, event handlers). Not marked handled: WinUI still ends the app as before.
            this.UnhandledException += (s, e) =>
                LogFatalException("Application.UnhandledException (UI thread)", e.Exception, e.Message, isTerminating: !e.Handled);

            // Any other thread
            AppDomain.CurrentDomain.UnhandledException += (s, e) =>
                LogFatalException("AppDomain.UnhandledException", e.ExceptionObject as Exception,
                    e.ExceptionObject is Exception ? null : e.ExceptionObject?.ToString(), e.IsTerminating);

            // Faulted fire-and-forget tasks (not fatal in .NET 8): logged, then written to disk
            TaskScheduler.UnobservedTaskException += (s, e) =>
                LogFatalException("TaskScheduler.UnobservedTaskException", e.Exception, reportedMessage: null, isTerminating: false);
        }

        /// <summary>
        /// Writes a crash report to app.log. When <paramref name="isTerminating"/> the log writer is
        /// flushed and stopped (Shutdown) so nothing queued is lost; otherwise it is only flushed.
        /// Never throws: it runs inside crash handlers.
        /// </summary>
        private void LogFatalException(string source, Exception? exception, string? reportedMessage, bool isTerminating)
        {
            try
            {
                _logger.Log(isTerminating ? LogLevel.Critical : LogLevel.Error,
                    CrashReportFormatter.Format(source, exception, reportedMessage, isTerminating));
            }
            catch
            {
                // Logging must not replace the original failure
            }

            try
            {
                if (isTerminating)
                {
                    LoggingService.Instance.Shutdown();
                }
                else
                {
                    LoggingService.Instance.Flush(TimeSpan.FromSeconds(2));
                }
            }
            catch
            {
                // Best effort
            }
        }

        /// <summary>
        /// Collects files to open at startup: MSIX file activation (double-click on an associated
        /// file in a packaged install) or command-line arguments (unpackaged/portable build,
        /// HKCU file association, or manual "MermaidDiagramApp.exe file.md").
        /// </summary>
        private CommandLineParseResult GetStartupArguments()
        {
            try
            {
                var activation = Microsoft.Windows.AppLifecycle.AppInstance.GetCurrent().GetActivatedEventArgs();
                if (activation.Kind == Microsoft.Windows.AppLifecycle.ExtendedActivationKind.File
                    && activation.Data is IFileActivatedEventArgs fileArgs)
                {
                    var paths = fileArgs.Files
                        .Select(item => item.Path)
                        .Where(path => !string.IsNullOrEmpty(path))
                        .ToList();
                    return CommandLineFileArguments.ParseForwardedPaths(paths, Environment.CurrentDirectory);
                }
            }
            catch (Exception ex)
            {
                // Not available in every hosting mode; fall back to the raw command line.
                _logger.Log(LogLevel.Debug, $"Activation arguments unavailable: {ex.Message}");
            }

            try
            {
                var result = CommandLineFileArguments.Parse(
                    Environment.GetCommandLineArgs(), Environment.CurrentDirectory, skipFirstArgument: true);
                if (result.IgnoredSwitches.Count > 0)
                {
                    _logger.Log(LogLevel.Debug, $"Ignored command-line switches: {string.Join(" ", result.IgnoredSwitches)}");
                }
                return result;
            }
            catch (Exception ex)
            {
                _logger.Log(LogLevel.Warning, $"Failed to parse command line: {ex.Message}", ex);
                return CommandLineParseResult.Empty;
            }
        }

        /// <summary>
        /// Configures the DI container with all service registrations.
        /// </summary>
        internal static IServiceProvider ConfigureServices()
        {
            var services = new ServiceCollection();

            // Logging — ILogger registered as a factory-created singleton
            services.AddSingleton<ILogger>(LoggingService.Instance.GetLogger<App>());

            // Rendering
            services.AddSingleton<IContentTypeDetector, ContentTypeDetector>();
            services.AddSingleton<ContentRendererFactory>();
            services.AddSingleton<RenderingOrchestrator>();

            // File & State
            services.AddSingleton<DiagramFileService>();
            services.AddSingleton<RecentFilesService>();
            services.AddSingleton<MarkdownStyleSettingsService>();
            services.AddSingleton<ShortcutPreferencesService>();

            // Syntax
            services.AddTransient<MermaidSyntaxAnalyzer>();
            services.AddTransient<MermaidSyntaxFixer>();
            services.AddTransient<MermaidTextOptimizer>();
            services.AddSingleton<MermaidLinter>();

            // Keyboard
            services.AddSingleton<KeyboardShortcutManager>();

            // File Operations (wraps DiagramFileService, RecentFilesService, MermaidTextOptimizer)
            services.AddSingleton<IFileOperationsService, FileOperationsService>();

            // Search
            services.AddSingleton<ISearchService, SearchService>();

            // Mermaid Updates
            services.AddSingleton<IMermaidUpdateService, MermaidUpdateService>();

            // Export
            services.AddSingleton<IExportService, ExportService>();

            // Clipboard
            services.AddSingleton<IClipboardService, ClipboardService>();

            // Tab management
            services.AddSingleton<ITabService, TabService>();

            // Diagram zoom & export
            services.AddSingleton<IZoomPanelService, ZoomPanelService>();
            services.AddSingleton<IDiagramExportService, DiagramExportService>();
            services.AddTransient<ViewModels.ZoomPanelViewModel>();

            // v1.5: Theme Studio presets (Data\themes.json), Click to Inspect, Search option toggles,
            // sidebar view / workspace folder. Settings-backed services are created with their
            // portable stores; the pure v1.5 logic (SlideSplitter, MermaidElementLocator, …) is static.
            services.AddSingleton(_ => new ThemePresetService());
            services.AddSingleton(_ => new InspectorSettingsService());
            services.AddSingleton(_ => new SearchOptionsSettingsService());
            services.AddSingleton(_ => new WorkspaceSettingsService());

            // v1.6: Canvas Edit, Git Diagram Diff & Timeline, Generate from Folder, Watch & Auto-Export
            // and High-DPI copy settings, plus the Git history reader and the codebase generator
            services.AddSingleton(_ => new CanvasSettingsService());
            services.AddSingleton(_ => new GitHistorySettingsService());
            services.AddSingleton(_ => new GeneratorSettingsService());
            services.AddSingleton(_ => new AutoExportSettingsService());
            services.AddSingleton(_ => new DiagramCopySettingsService());
            services.AddSingleton(_ => new GitDiagramHistoryService());
            services.AddSingleton(_ => new CodebaseMermaidGeneratorService());

            // v1.7: AI Copilot (the API key lives only in the DPAPI-protected secret store, never in
            // settings.json), Workspace Explorer + cross-file links, Modern Diagram Studio and PR diff
            // settings. The legacy AI config migration runs at MainWindow startup (not here).
            services.AddSingleton<IAiSecretStore>(_ => AiSecretStoreFactory.CreateDefault());
            services.AddSingleton(_ => new AiCopilotSettingsService());
            services.AddSingleton(_ => new CrossFileLinkResolverService());
            services.AddSingleton(_ => new WorkspaceExplorerService());
            services.AddSingleton(_ => new WorkspaceExplorerSettingsService());
            services.AddSingleton(_ => new StudioSettingsService());
            services.AddSingleton(_ => new PrDiffSettingsService());

            // v1.8: sub-diagram drill-down, Visual Style Inspector + layout presets, icon & shape packs,
            // Direct Publish Sync (tokens only in the DPAPI-protected publish-secrets.dat, never in
            // settings.json or publish-targets.json) and LAN co-edit / commentable snapshot settings.
            services.AddSingleton(sp => new SubDiagramNavigationService(sp.GetRequiredService<CrossFileLinkResolverService>()));
            services.AddSingleton(_ => new SubDiagramSettingsService());
            services.AddSingleton(_ => new StyleInspectorSettingsService());
            services.AddSingleton(_ => new IconPackCatalogService());
            services.AddSingleton(_ => new LocalIconPackLoaderService());
            services.AddSingleton(_ => new IconPackSettingsService());
            services.AddSingleton<IPublishSecretStore>(_ => PublishSecretStoreFactory.CreateDefault());
            services.AddSingleton(_ => PublishMetadataService.CreateDefault());
            services.AddSingleton(_ => new PublishSettingsService());
            services.AddSingleton(_ => new CoEditSettingsService());

            // v1.9 Two-Tier Plugin SDK + Plugin Manager (MainWindow.Plugins.cs) and Command Palette
            // (MainWindow.CommandPalette.cs). Plugin state, secrets and data live under IAppStoragePaths.
            services.AddSingleton(_ => new PluginSettingsService());
            services.AddSingleton(_ => new PluginStateStore(AppStoragePaths.Current.PluginStateFile));
            services.AddSingleton<IPluginSecretStore>(_ => PluginSecretStoreFactory.CreateDefault(AppStoragePaths.Current.PluginSecretsFile));
            services.AddSingleton(_ => new PluginStorageService(AppStoragePaths.Current.PluginDataFolder));
            services.AddSingleton(_ => new PluginRegistry());
            services.AddSingleton(_ => new PluginRuntimeCoordinator());
            services.AddSingleton(sp => new CommandPaletteService(sp.GetRequiredService<PluginSettingsService>()));

            // v2.0 (spec §9.4): Plugin Marketplace listings (MainWindow.Marketplace.cs), the per-tab canvas
            // undo/redo journal (MainWindow.CanvasHybrid.cs), the walkthrough state machine (UI-thread owned,
            // MainWindow.Walkthrough.cs) and the host.plantuml service factory (MainWindow.PlantUml.cs).
            services.AddSingleton(_ => new MarketplaceCatalogService());
            services.AddSingleton(_ => new CanvasEditJournal());
            services.AddSingleton(_ => new WalkthroughController());
            services.AddSingleton<Func<IPlantUmlHostEnvironment, PlantUmlHostService>>(_ => environment => new PlantUmlHostService(environment));

            // v2.1 (spec §10.2): git history + local versions (MainWindow.V210History.cs), workspace link graph
            // (MainWindow.V210Workspace.cs), architecture linter (MainWindow.V210Lint.cs), Insights Dock settings and the
            // wiki round-trip adapters (MainWindow.V210Wiki.cs). Local versions live under IAppStoragePaths
            // (standalone Data\diagram-versions, Store edition LocalState\diagram-versions).
            services.AddSingleton(_ => new GitRepositoryService(new ProcessGitCommandRunner()));
            services.AddSingleton(_ => new LocalVersionStore(AppStoragePaths.Current.EnsureFolder(AppStoragePaths.Current.GetDataFile(LocalVersionStore.FolderName))));
            services.AddSingleton(sp => new WorkspaceLinkGraphService(
                sp.GetRequiredService<WorkspaceExplorerService>(),
                sp.GetRequiredService<SubDiagramNavigationService>(),
                sp.GetRequiredService<CrossFileLinkResolverService>()));
            services.AddSingleton(_ => new LintEngine());
            services.AddSingleton(_ => new InsightsSettingsService());
            services.AddSingleton(_ => new ConfluenceRoundTripAdapter());
            services.AddSingleton(_ => new NotionRoundTripAdapter());
            services.AddSingleton(_ => new JiraAdfRoundTripAdapter());

            // ViewModel
            services.AddTransient<ViewModels.MainWindowViewModel>();

            return services.BuildServiceProvider();
        }

        private void InitializeLogging()
        {
            var config = new LoggingConfiguration
            {
                // Release builds log Information and above (startup, renderer ready, Mermaid
                // source/version, warnings, errors); Debug builds also log the per-render detail.
                MinimumLevel = DefaultMinimumLogLevel,
                CustomLogDirectory = System.IO.Path.Combine(MermaidDiagramApp.Services.AppEnvironment.LocalDataPath, "Logs"),
                LogFileName = "app.log",
                FileSizeLimitBytes = 2 * 1024 * 1024,
                MaxRetainedFiles = 5
            };

            LoggingService.Instance.Initialize(config);

            // Safety net for exits that bypass the window Closed handler (e.g. Application.Exit
            // during a restart): write any queued log entries before the process ends.
            AppDomain.CurrentDomain.ProcessExit += (s, e) => LoggingService.Instance.Shutdown();
        }

#if DEBUG
        internal const LogLevel DefaultMinimumLogLevel = LogLevel.Debug;
#else
        internal const LogLevel DefaultMinimumLogLevel = LogLevel.Information;
#endif
    }
}
