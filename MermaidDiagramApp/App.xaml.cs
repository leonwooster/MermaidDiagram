using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices.WindowsRuntime;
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
            Services = ConfigureServices();
            _logger = LoggingService.Instance.GetLogger<App>();
        }

        /// <summary>
        /// Invoked when the application is launched.
        /// </summary>
        /// <param name="args">Details about the launch request and process.</param>
        protected override void OnLaunched(Microsoft.UI.Xaml.LaunchActivatedEventArgs args)
        {
            _logger.Log(LogLevel.Information, "Application launching");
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
            _window.Activate();
            _logger.Log(LogLevel.Information, "Main window activated");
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

            // Math expression extraction (fully qualified to avoid importing the
            // MermaidDiagramApp.Services.Math namespace, which would shadow System.Math)
            services.AddSingleton<MermaidDiagramApp.Services.Math.IMathExpressionExtractor, MermaidDiagramApp.Services.Math.MathExpressionExtractor>();

            // Clipboard
            services.AddSingleton<IClipboardService, ClipboardService>();

            // Tab management
            services.AddSingleton<ITabService, TabService>();

            // Diagram zoom & export
            services.AddSingleton<IZoomPanelService, ZoomPanelService>();
            services.AddSingleton<IDiagramExportService, DiagramExportService>();
            services.AddTransient<ViewModels.ZoomPanelViewModel>();

            // ViewModel
            services.AddTransient<ViewModels.MainWindowViewModel>();

            return services.BuildServiceProvider();
        }

        private void InitializeLogging()
        {
            var config = new LoggingConfiguration
            {
                MinimumLevel = LogLevel.Debug,
                CustomLogDirectory = System.IO.Path.Combine(MermaidDiagramApp.Services.AppEnvironment.LocalDataPath, "Logs"),
                LogFileName = "app.log",
                FileSizeLimitBytes = 2 * 1024 * 1024,
                MaxRetainedFiles = 5
            };

            LoggingService.Instance.Initialize(config);
        }
    }
}
