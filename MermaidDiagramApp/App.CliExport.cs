// App.CliExport.cs
// Headless export from the command line, without showing a window:
//   MermaidDiagramApp.exe --export <file.md|file.mmd|folder> --format <html|svg|png|pdf> [--output <path>] [--diagrams-only]
// The app is a WinExe, so it attaches to the parent console (AttachConsole) to print progress and
// the summary. Exit codes: 0 = everything exported, 1 = something failed (or nothing to export),
// 2 = invalid command line. HTML needs no browser engine (Mermaid is inlined from the bundled
// mermaid.min.js); SVG, PDF (and PNG, rasterized from the SVG) use a hidden WebView2 parented to a
// window that is never activated. Parsing lives in CliExportOptionsParser, the export in
// BatchExportService (the same pipeline as File > Batch Export Workspace…).

using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml;
using MermaidDiagramApp.Services;
using MermaidDiagramApp.Services.Export;
using MermaidDiagramApp.Services.Logging;

namespace MermaidDiagramApp
{
    public partial class App
    {
        private const int AttachParentProcess = -1;

        /// <summary>If the process exit stalls after Exit(), end it anyway so CI never hangs.</summary>
        private static readonly TimeSpan CliExitGracePeriod = TimeSpan.FromSeconds(5);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool AttachConsole(int processId);

        /// <summary>
        /// Handles <c>--export</c>: returns false for a normal launch (nothing happens); true when the
        /// command line asked for a headless export, which then runs and exits the process.
        /// </summary>
        private bool TryRunCliExport()
        {
            string[] args;
            try
            {
                args = Environment.GetCommandLineArgs();
            }
            catch (Exception)
            {
                return false;
            }

            var parsed = CliExportOptionsParser.Parse(args, Environment.CurrentDirectory, skipFirstArgument: true);
            if (!parsed.IsExportMode) return false;

            AttachToParentConsole();
            _logger.Log(LogLevel.Information, "Headless export requested (--export)");

            if (!parsed.IsValid)
            {
                Console.Error.WriteLine(parsed.ErrorMessage);
                _logger.Log(LogLevel.Warning, $"Invalid --export command line: {parsed.ErrorMessage}");
                ExitCli(parsed.ExitCode);
                return true;
            }

            // --theme: a preset id, short name or display name; omitted = the built-in default (v1.4 output)
            if (!CliExportOptionsParser.TryResolveTheme(parsed.ThemePreset, Services.GetService<ThemePresetService>() ?? new ThemePresetService(), out var themePreset, out var themeError))
            {
                Console.Error.WriteLine(themeError);
                _logger.Log(LogLevel.Warning, $"Invalid --theme: {themeError}");
                ExitCli(CliExportOptionsParser.ExitUsageError);
                return true;
            }

            _ = RunCliExportAsync(parsed, MermaidThemeConfigBuilder.ForExport(themePreset));
            return true;
        }

        private async Task RunCliExportAsync(CliExportParseResult parsed, MermaidThemeConfig theme)
        {
            var exitCode = CliExportOptionsParser.ExitExportFailed;
            Window? hostWindow = null;
            OffscreenWebView2Renderer? renderer = null;
            try
            {
                var request = parsed.ToRequest()!;
                var formatName = request.Format.ToString().ToUpperInvariant();
                Console.Out.WriteLine($"Exporting {request.InputPath} as {formatName}{(request.DiagramsOnly ? " (diagrams only)" : string.Empty)}…");

                var mermaidScriptPath = BatchExportHost.ResolveMermaidScriptPath(
                    Services.GetService<IMermaidUpdateService>()?.ResolveMermaidScript().ScriptPath);
                var mermaidScript = request.Format is BatchExportFormat.Html or BatchExportFormat.Pdf or BatchExportFormat.Deck
                    ? BatchExportHost.LoadMermaidScript(mermaidScriptPath)
                    : null;

                // HTML and slide decks are built headlessly (diagrams render on load from the inlined script)
                if (request.Format is not (BatchExportFormat.Html or BatchExportFormat.Deck))
                {
                    try
                    {
                        // Never activated, so nothing is shown; it only parents the hidden WebView2
                        hostWindow = new Window { Title = "MermaidDiagramApp export" };
                        renderer = await OffscreenWebView2Renderer.CreateAsync(
                            WinRT.Interop.WindowNative.GetWindowHandle(hostWindow), mermaidScriptPath, _logger);
                    }
                    catch (Exception ex)
                    {
                        _logger.Log(LogLevel.Warning, $"Headless WebView2 renderer unavailable: {ex.Message}", ex);
                        Console.Error.WriteLine(
                            $"The WebView2 renderer is not available ({ex.Message}), so {formatName} files can't be produced headlessly. " +
                            "Install the Microsoft Edge WebView2 Runtime, use --format html, or use File > Batch Export Workspace… in the app.");
                    }
                }

                var diagramExport = Services.GetRequiredService<IDiagramExportService>();
                var exporter = BatchExportHost.CreateExporter(sourceFolder => new BatchExportRenderers
                {
                    MermaidScript = mermaidScript,
                    Theme = theme,
                    RenderMermaidSvgAsync = renderer == null ? null : renderer.RenderMermaidSvgAsync,
                    RasterizeSvgToPngAsync = renderer == null
                        ? null
                        : (svg, ct) => diagramExport.RasterizeSvgToPngAsync(svg, DocumentExportService.DefaultPngScale, theme.Background),
                    PrintHtmlToPdfAsync = renderer == null
                        ? null
                        : (html, outputPath, ct) => renderer.PrintHtmlToPdfAsync(html, outputPath, sourceFolder, ct)
                });

                var progress = new ConsoleExportProgress();
                var summary = await new BatchExportService(exporter).ExportAsync(request, progress);

                Console.Out.WriteLine(CliExportOptionsParser.FormatSummary(summary));
                exitCode = CliExportOptionsParser.GetExitCode(summary);
                if (exitCode != CliExportOptionsParser.ExitSuccess)
                {
                    Console.Error.WriteLine(summary.FailedCount > 0
                        ? $"Export finished with {summary.FailedCount} failure(s)."
                        : "Nothing was exported.");
                }
                _logger.Log(LogLevel.Information,
                    $"Headless export finished: {summary.SucceededCount} exported, {summary.FailedCount} failed, {summary.SkippedCount} skipped (exit code {exitCode})");
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine($"Export failed: {ex.Message}");
                _logger.Log(LogLevel.Error, $"Headless export failed: {ex.Message}", ex);
                exitCode = CliExportOptionsParser.ExitExportFailed;
            }
            finally
            {
                renderer?.Dispose();
                try
                {
                    hostWindow?.Close();
                }
                catch (Exception)
                {
                    // Never activated; nothing to clean up visually
                }
            }

            ExitCli(exitCode);
        }

        /// <summary>Flushes the console and the log, sets the process exit code and ends the app.</summary>
        private void ExitCli(int exitCode)
        {
            try
            {
                Console.Out.Flush();
                Console.Error.Flush();
            }
            catch (Exception)
            {
                // No console attached
            }

            Environment.ExitCode = exitCode;
            LoggingService.Instance.Shutdown();

            // Safety net: if the XAML runtime doesn't wind down promptly, end the process anyway
            _ = Task.Run(async () =>
            {
                await Task.Delay(CliExitGracePeriod);
                Environment.Exit(exitCode);
            });
            Exit();
        }

        /// <summary>
        /// A WinExe has no console: attach to the one of the shell that started us so stdout/stderr
        /// show up in the terminal (redirected handles, e.g. in CI, are inherited as they are).
        /// </summary>
        private static void AttachToParentConsole()
        {
            try
            {
                if (!OperatingSystem.IsWindows()) return;
                AttachConsole(AttachParentProcess);

                var stdout = new StreamWriter(Console.OpenStandardOutput()) { AutoFlush = true };
                var stderr = new StreamWriter(Console.OpenStandardError()) { AutoFlush = true };
                Console.SetOut(stdout);
                Console.SetError(stderr);
                Console.Out.WriteLine();
            }
            catch (Exception)
            {
                // Started without a console (Explorer, shortcut): output goes to the log only
            }
        }

        /// <summary>"[3/12] docs\guide.md" lines as outputs complete.</summary>
        private sealed class ConsoleExportProgress : IProgress<BatchExportProgress>
        {
            public void Report(BatchExportProgress value)
            {
                if (value.Total <= 0 || value.CurrentFile == null) return;
                try
                {
                    Console.Out.WriteLine($"[{value.Completed}/{value.Total}] {value.CurrentFile}");
                }
                catch (Exception)
                {
                    // Console closed
                }
            }
        }
    }
}
