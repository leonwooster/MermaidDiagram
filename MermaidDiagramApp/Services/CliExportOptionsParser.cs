using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using MermaidDiagramApp.Models;

namespace MermaidDiagramApp.Services
{
    /// <summary>
    /// Parsed headless export command line. <paramref name="IsExportMode"/> is false for a normal
    /// GUI launch (no <c>--export</c>); then nothing else applies. In export mode an invalid
    /// command has <paramref name="IsValid"/> false, an actionable <paramref name="ErrorMessage"/>
    /// and <paramref name="ExitCode"/> <see cref="CliExportOptionsParser.ExitUsageError"/>.
    /// </summary>
    public sealed record CliExportParseResult(
        bool IsExportMode,
        bool IsValid,
        string? InputPath,
        BatchExportFormat Format,
        string? OutputPath,
        bool DiagramsOnly,
        string? ErrorMessage,
        int ExitCode,
        string? ThemePreset = null)
    {
        public static CliExportParseResult NotExportMode { get; } =
            new(false, false, null, BatchExportFormat.Html, null, false, null, CliExportOptionsParser.ExitSuccess);

        /// <summary>The batch export to run; null unless this is a valid export command.</summary>
        public BatchExportRequest? ToRequest() =>
            IsExportMode && IsValid && InputPath != null
                ? new BatchExportRequest(InputPath, Format, OutputPath, DiagramsOnly, ThemePreset)
                : null;
    }

    /// <summary>
    /// Pure parsing of the headless export switches:
    /// <c>--export &lt;input.md|input.mmd|folder&gt; --format &lt;html|svg|png|pdf|deck&gt; [--output &lt;path&gt;] [--diagrams-only] [--theme &lt;preset&gt;]</c>,
    /// with <c>-e</c>/<c>-f</c>/<c>-o</c>/<c>-t</c> aliases and <c>--name=value</c> forms. Paths are resolved
    /// against the given current directory; the file system checks are injectable for tests.
    /// </summary>
    public static class CliExportOptionsParser
    {
        public const int ExitSuccess = 0;

        /// <summary>The export ran but at least one file failed (or nothing could be exported).</summary>
        public const int ExitExportFailed = 1;

        /// <summary>The command line was invalid; nothing was exported.</summary>
        public const int ExitUsageError = 2;

        public const string UsageText =
            "Usage: MermaidDiagramApp.exe --export <file|folder> --format <html|svg|png|pdf|deck>\n" +
            "                             [--output <path>] [--diagrams-only] [--theme <preset>]\n" +
            "  -e, --export <path>     Markdown/Mermaid file or workspace folder to export\n" +
            "  -f, --format <format>   html, svg, png, pdf or deck (offline HTML slide deck)\n" +
            "  -o, --output <path>     Output folder (or file, for a single document)\n" +
            "      --diagrams-only     Export only the Mermaid diagrams of Markdown files\n" +
            "  -t, --theme <preset>    Diagram theme preset: id, short name or display name (default: default)";

        private static readonly string[] ExportNames = { "--export", "-e" };
        private static readonly string[] FormatNames = { "--format", "-f" };
        private static readonly string[] OutputNames = { "--output", "-o" };
        private static readonly string[] DiagramsOnlyNames = { "--diagrams-only" };
        private static readonly string[] ThemeNames = { "--theme", "-t" };

        /// <summary>True when the arguments ask for headless export (contain <c>--export</c>/<c>-e</c>).</summary>
        public static bool IsExportInvocation(IReadOnlyList<string>? args, bool skipFirstArgument = false)
        {
            if (args == null) return false;
            for (var i = skipFirstArgument ? 1 : 0; i < args.Count; i++)
            {
                var arg = Unquote(args[i]);
                if (arg == "--") return false;
                if (Matches(arg, ExportNames, out _)) return true;
            }
            return false;
        }

        public static CliExportParseResult Parse(
            IReadOnlyList<string>? args,
            string currentDirectory,
            bool skipFirstArgument = false,
            Func<string, bool>? fileExists = null,
            Func<string, bool>? directoryExists = null)
        {
            if (!IsExportInvocation(args, skipFirstArgument)) return CliExportParseResult.NotExportMode;

            fileExists ??= File.Exists;
            directoryExists ??= Directory.Exists;

            string? input = null;
            string? formatText = null;
            string? output = null;
            string? theme = null;
            var diagramsOnly = false;

            for (var i = skipFirstArgument ? 1 : 0; i < args!.Count; i++)
            {
                var arg = Unquote(args[i]);
                if (arg.Length == 0) continue;

                if (Matches(arg, DiagramsOnlyNames, out var inlineFlag))
                {
                    if (inlineFlag != null) return Invalid($"--diagrams-only does not take a value.");
                    diagramsOnly = true;
                    continue;
                }

                string optionName;
                ref string? target = ref input;
                if (Matches(arg, ExportNames, out var inline))
                {
                    optionName = "--export";
                }
                else if (Matches(arg, FormatNames, out inline))
                {
                    optionName = "--format";
                    target = ref formatText;
                }
                else if (Matches(arg, OutputNames, out inline))
                {
                    optionName = "--output";
                    target = ref output;
                }
                else if (Matches(arg, ThemeNames, out inline))
                {
                    optionName = "--theme";
                    target = ref theme;
                }
                else if (arg.StartsWith('-'))
                {
                    return Invalid($"Unknown option '{arg}'.");
                }
                else
                {
                    return Invalid($"Unexpected argument '{arg}'. Put the file or folder to export after --export.");
                }

                string? value = inline;
                if (value == null)
                {
                    if (i + 1 >= args.Count || IsOptionName(Unquote(args[i + 1])))
                    {
                        return Invalid($"{optionName} needs a value.");
                    }
                    value = Unquote(args[++i]);
                }

                if (string.IsNullOrWhiteSpace(value)) return Invalid($"{optionName} needs a value.");
                if (target != null) return Invalid($"{optionName} was given more than once.");
                target = value;
            }

            if (input == null) return Invalid("--export needs the Markdown/Mermaid file or folder to export.");

            var inputPath = TryResolve(input, currentDirectory);
            if (inputPath == null) return Invalid($"'{input}' is not a valid path.");

            var isFile = fileExists(inputPath);
            if (isFile)
            {
                if (!BatchExportService.IsExportablePath(inputPath))
                {
                    return Invalid($"'{Path.GetFileName(inputPath)}' can't be exported. Supported files: {string.Join(", ", BatchExportService.ExportableExtensions)}.");
                }
            }
            else if (!directoryExists(inputPath))
            {
                return Invalid($"'{input}' was not found ({inputPath}).");
            }

            string? outputPath = null;
            if (output != null)
            {
                outputPath = TryResolve(output, currentDirectory);
                if (outputPath == null) return Invalid($"'{output}' is not a valid output path.");
            }

            BatchExportFormat format;
            if (formatText != null)
            {
                if (!BatchExportService.TryParseFormat(formatText, out format))
                {
                    return Invalid($"Unsupported format '{formatText}'. Use html, svg, png, pdf or deck.");
                }
            }
            else if (outputPath == null || !BatchExportService.TryParseFormat(Path.GetExtension(outputPath), out format))
            {
                return Invalid("--format is required (html, svg, png, pdf or deck).");
            }

            return new CliExportParseResult(true, true, inputPath, format, outputPath, diagramsOnly, null, ExitSuccess, theme);
        }

        /// <summary>
        /// Resolves <c>--theme</c> against the presets (built-in slugs, ids, display names and custom
        /// presets from <c>themes.json</c>). No value → the built-in default (CLI output stays
        /// identical to v1.4 and never follows the GUI's active preset). An unknown value gives
        /// false and the "Unknown theme" message listing what is available (exit code 2).
        /// </summary>
        public static bool TryResolveTheme(string? themeValue, ThemePresetService presets, out ThemePreset preset, out string? errorMessage)
        {
            if (presets == null) throw new ArgumentNullException(nameof(presets));

            errorMessage = null;
            preset = ThemePresetService.DefaultPreset;
            if (string.IsNullOrWhiteSpace(themeValue)) return true;
            if (presets.TryResolve(themeValue, out preset)) return true;

            preset = ThemePresetService.DefaultPreset;
            errorMessage = presets.DescribeUnknownTheme(themeValue.Trim());
            return false;
        }

        /// <summary>Exit code for a finished export: 0 when something was exported and nothing failed.</summary>
        public static int GetExitCode(BatchExportSummary summary)
        {
            if (summary == null) throw new ArgumentNullException(nameof(summary));
            return summary.FailedCount == 0 && summary.SucceededCount > 0 ? ExitSuccess : ExitExportFailed;
        }

        /// <summary>One line per output plus a totals line, for the console.</summary>
        public static string FormatSummary(BatchExportSummary summary)
        {
            if (summary == null) throw new ArgumentNullException(nameof(summary));

            var lines = summary.Items.Select(item =>
                item.Skipped ? $"SKIP  {item.SourcePath}: {item.ErrorMessage}"
                : item.Success ? $"OK    {item.SourcePath} -> {item.OutputPath}"
                : $"FAIL  {item.SourcePath}: {item.ErrorMessage}").ToList();

            if (summary.TotalFiles == 0) lines.Add("No Markdown or Mermaid files found to export.");
            lines.Add($"Exported {summary.SucceededCount}, failed {summary.FailedCount}, skipped {summary.SkippedCount} ({summary.TotalFiles} file{(summary.TotalFiles == 1 ? "" : "s")}).");
            return string.Join(Environment.NewLine, lines);
        }

        private static CliExportParseResult Invalid(string message) =>
            new(true, false, null, BatchExportFormat.Html, null, false, message + "\n\n" + UsageText, ExitUsageError);

        /// <summary>Exact name (<c>--export</c>) or <c>--export=value</c> (long names only).</summary>
        private static bool Matches(string arg, string[] names, out string? inlineValue)
        {
            inlineValue = null;
            foreach (var name in names)
            {
                if (string.Equals(arg, name, StringComparison.OrdinalIgnoreCase)) return true;
                if (name.StartsWith("--", StringComparison.Ordinal)
                    && arg.StartsWith(name + "=", StringComparison.OrdinalIgnoreCase))
                {
                    inlineValue = Unquote(arg.Substring(name.Length + 1));
                    return true;
                }
            }
            return false;
        }

        private static bool IsOptionName(string arg) =>
            Matches(arg, ExportNames, out _) || Matches(arg, FormatNames, out _)
            || Matches(arg, OutputNames, out _) || Matches(arg, DiagramsOnlyNames, out _)
            || Matches(arg, ThemeNames, out _);

        private static string? TryResolve(string path, string currentDirectory)
        {
            try
            {
                var expanded = Environment.ExpandEnvironmentVariables(path);
                return GitWorkspaceStatusService.TryNormalizePath(
                    Path.IsPathFullyQualified(expanded) ? expanded : Path.Combine(currentDirectory, expanded));
            }
            catch (ArgumentException)
            {
                return null;
            }
        }

        private static string Unquote(string? arg)
        {
            var value = (arg ?? string.Empty).Trim();
            if (value.Length >= 2 && value[0] == '"' && value[^1] == '"')
            {
                value = value[1..^1].Trim();
            }
            return value;
        }
    }
}
