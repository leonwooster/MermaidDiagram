// App.CliExport.cs
// Headless export from the command line, without showing a window:
//   MermaidDiagramApp.exe --export <file.md|file.mmd|folder> --format <html|svg|png|pdf|deck|pptx|pack> [--output <path>]
//                         [--diagrams-only] [--theme <preset>] [--watch] [--pack-folder]
// The app is a WinExe, so it attaches to the parent console (AttachConsole) to print progress and
// the summary. Exit codes: 0 = everything exported, 1 = something failed (or nothing to export),
// 2 = invalid command line. HTML needs no browser engine (Mermaid is inlined from the bundled
// mermaid.min.js); SVG, PDF (and PNG, rasterized from the SVG) use a hidden WebView2 parented to a
// window that is never activated. Parsing lives in CliExportOptionsParser, the export in
// BatchExportService (the same pipeline as File > Batch Export Workspace…). With --watch (v1.6) the
// process keeps running after the first export and re-exports each changed file
// (ExternalFileWatchService, which skips the output folder) until Ctrl+C; the hidden renderer is
// reused for the whole session.

using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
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
                // --pack-folder: a {stem}.pack folder instead of {stem}.pack.zip
                var request = parsed.ToRequest()! with { PackAsFolder = parsed.PackAsFolder };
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

                if (parsed.Watch)
                {
                    // A format that needs the renderer can't be watched without it
                    if (renderer == null && request.Format is not (BatchExportFormat.Html or BatchExportFormat.Deck))
                    {
                        Console.Error.WriteLine("--watch stopped: the diagram renderer is not available.");
                        exitCode = CliExportOptionsParser.ExitExportFailed;
                    }
                    else
                    {
                        exitCode = await RunCliWatchLoopAsync(request, new BatchExportService(exporter), summary);
                    }
                }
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

        /// <summary>
        /// <c>--watch</c>: re-exports each changed input file (one at a time) until Ctrl+C, or until the
        /// root input is deleted (exit 1). Returns 0 when the last run of every path succeeded, else 1.
        /// </summary>
        private async Task<int> RunCliWatchLoopAsync(BatchExportRequest request, BatchExportService service, BatchExportSummary firstRun)
        {
            var inputIsFile = File.Exists(request.InputPath);
            var outputRoot = BatchExportService.ResolveOutputRoot(request, out _);
            var baseFolder = inputIsFile ? Path.GetDirectoryName(request.InputPath) ?? string.Empty : request.InputPath;

            // Last outcome per source path (the exit code reflects the latest run of every path)
            var lastResults = new ConcurrentDictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
            foreach (var item in firstRun.Items)
            {
                lastResults.AddOrUpdate(item.SourcePath, item.Success || item.Skipped, (_, ok) => ok && (item.Success || item.Skipped));
            }

            var stopped = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
            var exportGate = new SemaphoreSlim(1, 1);
            ConsoleCancelEventHandler onCancel = (_, e) =>
            {
                e.Cancel = true;
                stopped.TrySetResult(CliExportOptionsParser.ExitSuccess);
            };

            using var watcher = new ExternalFileWatchService();
            watcher.Changed += (_, change) => _ = HandleCliWatchChangeAsync(change);

            Console.CancelKeyPress += onCancel;
            try
            {
                if (inputIsFile)
                {
                    watcher.WatchFiles(new[] { request.InputPath });
                    var text = await File.ReadAllTextAsync(request.InputPath);
                    watcher.SetKnownHash(request.InputPath, ContentHasher.Hash(text));
                }
                else if (!watcher.WatchFolder(request.InputPath, BatchExportService.IsExportablePath, excludeDirectory: outputRoot))
                {
                    Console.Error.WriteLine($"Can't watch {request.InputPath}.");
                    return CliExportOptionsParser.ExitExportFailed;
                }

                Console.Out.WriteLine($"Watching {request.InputPath} for changes. Press Ctrl+C to stop.");
                _logger.Log(LogLevel.Information, $"--watch started on {request.InputPath}");

                var stopCode = await stopped.Task;
                await exportGate.WaitAsync();   // let a running export finish
                exportGate.Release();
                if (stopCode != CliExportOptionsParser.ExitSuccess) return stopCode;

                Console.Out.WriteLine("Stopped watching.");
                return lastResults.Values.All(ok => ok) ? CliExportOptionsParser.ExitSuccess : CliExportOptionsParser.ExitExportFailed;
            }
            finally
            {
                Console.CancelKeyPress -= onCancel;
                _logger.Log(LogLevel.Information, "--watch stopped");
            }

            async Task HandleCliWatchChangeAsync(ExternalFileChange change)
            {
                var stamp = DateTime.Now.ToString("HH:mm:ss", CultureInfo.InvariantCulture);
                var relative = DescribeWatchPath(baseFolder, change.Path);
                if (change.Kind == FileChangeKind.Deleted)
                {
                    Console.Out.WriteLine($"[{stamp}] {relative} was deleted (outputs kept)");
                    if (string.Equals(Path.GetFullPath(change.Path), Path.GetFullPath(request.InputPath), StringComparison.OrdinalIgnoreCase))
                    {
                        stopped.TrySetResult(CliExportOptionsParser.ExitExportFailed);
                    }
                    lastResults.TryRemove(change.Path, out _);
                    return;
                }

                await exportGate.WaitAsync();
                try
                {
                    if (stopped.Task.IsCompleted) return;
                    var summary = await service.ExportAsync(request with { IncludeOnly = new[] { change.Path } });
                    var ok = summary.FailedCount == 0;
                    lastResults[change.Path] = ok;
                    foreach (var item in summary.Items)
                    {
                        var output = item.OutputPath == null ? string.Empty : DescribeWatchPath(baseFolder, item.OutputPath);
                        Console.Out.WriteLine(item.Success || item.Skipped
                            ? $"[{stamp}] {relative} → {output} ✓"
                            : $"[{stamp}] {relative} ✗ {item.ErrorMessage}");
                    }
                    if (summary.Items.Count == 0) Console.Out.WriteLine($"[{stamp}] {relative}: nothing to export");
                }
                catch (Exception ex)
                {
                    lastResults[change.Path] = false;
                    Console.Out.WriteLine($"[{stamp}] {relative} ✗ {ex.Message}");
                    _logger.Log(LogLevel.Warning, $"--watch export of {change.Path} failed: {ex.Message}", ex);
                }
                finally
                {
                    exportGate.Release();
                }
            }
        }

        /// <summary>A path relative to the watched folder when it is inside it, else the full path.</summary>
        private static string DescribeWatchPath(string baseFolder, string path)
        {
            try
            {
                var relative = Path.GetRelativePath(baseFolder, path);
                return relative.StartsWith("..", StringComparison.Ordinal) || Path.IsPathRooted(relative) ? path : relative;
            }
            catch (Exception)
            {
                return path;
            }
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
        /// <paramref name="separatorOnStdout"/> false puts the blank separator line on stderr
        /// (--diff-pr writes its report to stdout).
        /// </summary>
        private static void AttachToParentConsole(bool separatorOnStdout = true)
        {
            try
            {
                if (!OperatingSystem.IsWindows()) return;
                AttachConsole(AttachParentProcess);

                var stdout = new StreamWriter(Console.OpenStandardOutput()) { AutoFlush = true };
                var stderr = new StreamWriter(Console.OpenStandardError()) { AutoFlush = true };
                Console.SetOut(stdout);
                Console.SetError(stderr);
                (separatorOnStdout ? Console.Out : Console.Error).WriteLine();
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
