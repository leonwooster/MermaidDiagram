// App.CliPrDiff.cs
// Headless PR diagram diff / drift check from the command line (v1.7), without showing a window:
//   MermaidDiagramApp.exe --diff-pr [<file|folder>] --base <ref> [--head <ref>] [--output <dir>]
//                         [--format markdown|json] [--fail-on-drift] [--svg]
//   MermaidDiagramApp.exe --diff-pr [<file|folder>] [--source-dir <dir> [--mode <m>] [--diagram <n>]]
//                         [--output <dir>] [--format markdown|json] [--svg]
// Exit codes (PrDiffExitCodes, which differ from --export): 0 = clean, 1 = invalid arguments or an
// execution error, 2 = drift (or diagram changes with --fail-on-drift). The report goes to stdout
// (so "> report.md" works) or to --output files; progress, warnings and the summary go to stderr.
// Parsing lives in CliPrDiffOptionsParser, the comparison in PrDiagramDiffService (git is run with
// an argument list, never a shell), the report in PrDiffReportBuilder, the file layout in
// PrDiffCliOutput. --svg renders the highlighted before/after sources with the same hidden
// WebView2 renderer as --export; without WebView2 it degrades to a warning (exit code unaffected).

using System;
using System.Collections.Generic;
using System.IO;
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
        /// <summary>
        /// Handles <c>--diff-pr</c>: returns false for any other command line (nothing happens); true
        /// when the PR diff / drift check was requested, which then runs and exits the process.
        /// </summary>
        private bool TryRunCliPrDiff()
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

            if (!CliExportOptionsParser.IsPrDiffCommand(args)) return false;

            // The report may go to stdout: keep it clean of the console separator line
            AttachToParentConsole(separatorOnStdout: false);
            _logger.Log(LogLevel.Information, "Headless PR diagram diff requested (--diff-pr)");

            var parsed = CliPrDiffOptionsParser.Parse(args, Environment.CurrentDirectory, skipFirstArgument: true);
            if (!parsed.IsValid)
            {
                Console.Error.WriteLine(parsed.ErrorMessage);
                Console.Error.WriteLine();
                Console.Error.WriteLine(CliPrDiffOptionsParser.UsageText);
                _logger.Log(LogLevel.Warning, $"Invalid --diff-pr command line: {LogSanitizer.Sanitize(parsed.ErrorMessage)}");
                ExitCli(PrDiffExitCodes.Error);
                return true;
            }

            if (parsed.ShowHelp)
            {
                Console.Out.WriteLine(CliPrDiffOptionsParser.UsageText);
                ExitCli(PrDiffExitCodes.Clean);
                return true;
            }

            _ = RunCliPrDiffAsync(parsed);
            return true;
        }

        private async Task RunCliPrDiffAsync(CliPrDiffParseResult parsed)
        {
            var exitCode = PrDiffExitCodes.Error;
            using var cancellation = new CancellationTokenSource();
            ConsoleCancelEventHandler onCancel = (_, e) =>
            {
                // Let the run unwind (git processes are killed) and exit 1 instead of a hard abort
                e.Cancel = true;
                cancellation.Cancel();
            };

            Console.CancelKeyPress += onCancel;
            try
            {
                var request = parsed.ToRequest()
                    ?? throw new InvalidOperationException("The --diff-pr command line has no path.");
                Console.Error.WriteLine(request.Mode == PrDiffMode.RefDiff
                    ? $"Comparing diagrams in {request.Path} from {request.BaseRef} to {request.HeadRef ?? "the working tree"}…"
                    : $"Checking diagram drift in {request.Path}…");

                var service = new PrDiagramDiffService(
                    new ProcessGitCommandRunner(),
                    Services.GetService<CodebaseMermaidGeneratorService>() ?? new CodebaseMermaidGeneratorService());
                var report = await service.RunAsync(request, new ConsoleErrorProgress(), cancellation.Token);

                if (cancellation.IsCancellationRequested)
                {
                    Console.Error.WriteLine("Cancelled.");
                    _logger.Log(LogLevel.Information, "--diff-pr cancelled (Ctrl+C)");
                    exitCode = PrDiffExitCodes.Error;
                }
                else
                {
                    foreach (var line in PrDiffCliOutput.DescribeProblems(report))
                    {
                        Console.Error.WriteLine(LogSanitizer.Sanitize(line));
                    }

                    exitCode = PrDiagramDiffService.GetExitCode(report, parsed.FailOnDrift);

                    var svgPaths = parsed.IncludeSvg && parsed.OutputDir != null
                        ? await RenderCliPrDiffSvgsAsync(report, parsed.OutputDir, cancellation.Token)
                        : null;
                    var options = new PrDiffReportOptions { SvgPaths = svgPaths, FailOnDrift = parsed.FailOnDrift };
                    var text = PrDiffCliOutput.BuildReport(report, parsed.Format, options);

                    if (parsed.OutputDir == null)
                    {
                        Console.Out.Write(text);
                        if (!text.EndsWith('\n')) Console.Out.WriteLine();
                    }
                    else
                    {
                        try
                        {
                            var written = PrDiffCliOutput.WriteReport(parsed.OutputDir, parsed.Format, text);
                            Console.Error.WriteLine($"Report written to {written}");
                        }
                        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or NotSupportedException)
                        {
                            Console.Error.WriteLine($"error: can't write the report to {parsed.OutputDir}: {LogSanitizer.Sanitize(ex.Message)}");
                            exitCode = PrDiffExitCodes.Error;
                        }
                    }

                    Console.Error.WriteLine(PrDiffCliOutput.FormatSummary(report, exitCode));
                    _logger.Log(LogLevel.Information,
                        $"--diff-pr finished: {report.Totals.DiagramsChanged} diagram(s) changed, {report.Totals.DriftCount} drifted, {report.Totals.ErrorCount} error(s) (exit code {exitCode})");
                }
            }
            catch (OperationCanceledException)
            {
                Console.Error.WriteLine("Cancelled.");
                exitCode = PrDiffExitCodes.Error;
            }
            catch (Exception ex)
            {
                var message = LogSanitizer.Sanitize(ex.Message);
                Console.Error.WriteLine($"error: the PR diagram diff failed: {message}");
                _logger.Log(LogLevel.Error, $"--diff-pr failed: {message}", ex);
                exitCode = PrDiffExitCodes.Error;
            }
            finally
            {
                Console.CancelKeyPress -= onCancel;
            }

            ExitCli(exitCode);
        }

        /// <summary>
        /// <c>--svg</c>: renders each changed diagram's highlighted before/after source into
        /// <c>{output}/diagrams/</c> and returns the <see cref="PrDiffReportOptions.SvgPaths"/> map.
        /// Without WebView2 (or when a diagram fails to render) it only warns: SVGs are an extra, so
        /// they never change the exit code.
        /// </summary>
        private async Task<IReadOnlyDictionary<string, string>?> RenderCliPrDiffSvgsAsync(PrDiffReport report, string outputDir, CancellationToken ct)
        {
            var jobs = PrDiffCliOutput.PlanSvgJobs(report);
            if (jobs.Count == 0) return null;

            Window? hostWindow = null;
            OffscreenWebView2Renderer? renderer = null;
            var paths = new Dictionary<string, string>(StringComparer.Ordinal);
            try
            {
                try
                {
                    var mermaidScriptPath = BatchExportHost.ResolveMermaidScriptPath(
                        Services.GetService<IMermaidUpdateService>()?.ResolveMermaidScript().ScriptPath);
                    // Never activated, so nothing is shown; it only parents the hidden WebView2
                    hostWindow = new Window { Title = "MermaidDiagramApp PR diff" };
                    renderer = await OffscreenWebView2Renderer.CreateAsync(
                        WinRT.Interop.WindowNative.GetWindowHandle(hostWindow), mermaidScriptPath, _logger);
                }
                catch (Exception ex)
                {
                    _logger.Log(LogLevel.Warning, $"Headless WebView2 renderer unavailable for --svg: {LogSanitizer.Sanitize(ex.Message)}", ex);
                    Console.Error.WriteLine(
                        $"warning: the WebView2 renderer is not available ({LogSanitizer.Sanitize(ex.Message)}), so the report has no SVG images. " +
                        "Install the Microsoft Edge WebView2 Runtime to use --svg.");
                    return null;
                }

                Console.Error.WriteLine($"Rendering {jobs.Count} SVG image(s)…");
                foreach (var job in jobs)
                {
                    ct.ThrowIfCancellationRequested();
                    try
                    {
                        var svg = await renderer.RenderMermaidSvgAsync(job.Code, ct);
                        if (string.IsNullOrWhiteSpace(svg)) continue;
                        PrDiffCliOutput.WriteFile(outputDir, job.RelativePath, svg);
                        paths[job.Key] = job.RelativePath;
                    }
                    catch (OperationCanceledException)
                    {
                        throw;
                    }
                    catch (Exception ex)
                    {
                        Console.Error.WriteLine($"warning: {job.RelativePath} was not rendered: {LogSanitizer.Sanitize(ex.Message)}");
                    }
                }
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

            return paths.Count == 0 ? null : paths;
        }

        /// <summary>Service progress lines on stderr (stdout may carry the report).</summary>
        private sealed class ConsoleErrorProgress : IProgress<string>
        {
            public void Report(string value)
            {
                if (string.IsNullOrWhiteSpace(value)) return;
                try
                {
                    Console.Error.WriteLine(LogSanitizer.Sanitize(value));
                }
                catch (Exception)
                {
                    // Console closed
                }
            }
        }
    }
}
