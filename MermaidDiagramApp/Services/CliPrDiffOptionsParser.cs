using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;

namespace MermaidDiagramApp.Services
{
    /// <summary><c>--diff-pr</c> mode: <see cref="RefDiff"/> (Mode A, <c>--base</c>) or <see cref="DriftCheck"/> (Mode B).</summary>
    public enum PrDiffMode { RefDiff, DriftCheck }

    /// <summary>Report format of <c>--diff-pr</c> (<c>--format markdown|md|json</c>).</summary>
    public enum PrDiffFormat { Markdown, Json }

    /// <summary>
    /// Process exit codes of <c>--diff-pr</c>. They intentionally differ from <c>--export</c>
    /// (where 2 is a usage error): here 1 is any invalid argument or execution error and 2 is drift.
    /// </summary>
    public static class PrDiffExitCodes
    {
        public const int Clean = 0, Error = 1, Drift = 2;
    }

    /// <summary>
    /// Parsed <c>--diff-pr</c> command line. <see cref="IsPrDiffMode"/> is false when the arguments
    /// don't contain <c>--diff-pr</c> (nothing else applies then). An invalid command has
    /// <see cref="IsValid"/> false, an actionable <see cref="ErrorMessage"/> (without the usage
    /// text) and <see cref="ExitCode"/> <see cref="PrDiffExitCodes.Error"/>. <c>--help</c> gives
    /// <see cref="ShowHelp"/> with exit code 0. Paths are full paths.
    /// </summary>
    public sealed record CliPrDiffParseResult(bool IsPrDiffMode, bool IsValid, string? ErrorMessage, int ExitCode, bool ShowHelp,
        PrDiffMode Mode, string? Path, string? BaseRef, string? HeadRef, string? SourceDir, CodebaseDiagramMode GeneratorMode,
        int? DiagramNumber, string? OutputDir, PrDiffFormat Format, bool FailOnDrift, bool IncludeSvg)
    {
        public static CliPrDiffParseResult NotPrDiffMode { get; } =
            new(false, false, null, PrDiffExitCodes.Clean, false, PrDiffMode.DriftCheck, null, null, null, null,
                CodebaseDiagramMode.Auto, null, null, PrDiffFormat.Markdown, false, false);

        /// <summary>The service request; null unless this is a valid, non-help command.</summary>
        public PrDiffRequest? ToRequest() =>
            IsPrDiffMode && IsValid && !ShowHelp && Path != null
                ? new PrDiffRequest(Mode, Path, BaseRef, HeadRef, SourceDir, GeneratorMode, DiagramNumber)
                : null;
    }

    /// <summary>
    /// Pure parsing of <c>--diff-pr [&lt;file|folder&gt;] (--base &lt;ref&gt; [--head &lt;ref&gt;] [--fail-on-drift]
    /// | [--source-dir &lt;dir&gt; [--mode &lt;m&gt;] [--diagram &lt;n&gt;]]) [--output &lt;dir&gt;] [--format markdown|json] [--svg]</c>.
    /// Value options accept <c>--name=value</c>; when an option is repeated the last value wins.
    /// Refs are syntax-checked with <see cref="GitRefValidator.IsSafeRefName"/>. The file system
    /// checks are injectable for tests.
    /// </summary>
    public static class CliPrDiffOptionsParser
    {
        public const string CommandName = "--diff-pr";

        public const string UsageText =
            "Usage: MermaidDiagramApp.exe --diff-pr [<file|folder>] --base <ref> [--head <ref>] [--output <dir>]\n" +
            "                             [--format markdown|json] [--fail-on-drift] [--svg]\n" +
            "       MermaidDiagramApp.exe --diff-pr [<file|folder>] [--source-dir <dir> [--mode <mode>] [--diagram <n>]]\n" +
            "                             [--output <dir>] [--format markdown|json] [--svg]\n" +
            "  <file|folder>           Markdown/Mermaid file or folder to check (default: the current folder)\n" +
            "  --base <ref>            PR diff: compare diagrams changed since <ref> (branch, tag, HEAD~1, hash)\n" +
            "  --head <ref>            PR diff: compare up to <ref> (default: the working tree)\n" +
            "  --fail-on-drift         PR diff: exit 2 when any diagram changed\n" +
            "  --source-dir <dir>      Drift check: compare one file's generated diagram with fresh output for <dir>\n" +
            "                          (without it, the path is scanned for <!-- mermaid-drift: ... --> markers)\n" +
            "  --mode <mode>           With --source-dir: auto, er, class, dependency, folder, projects,\n" +
            "                          api-sequence or api-endpoints (default: auto)\n" +
            "  --diagram <n>           With --source-dir: the 1-based diagram to check (default: the generated one)\n" +
            "  --output <dir>          Write pr-diagram-diff.md / .json (and diagrams/*.svg) here; default: stdout\n" +
            "  --format <format>       markdown (or md) or json (default: markdown)\n" +
            "  --svg                   With --output: also render before/after SVG images\n" +
            "  -h, --help              Show this help\n" +
            "Exit codes: 0 = clean (no drift, or changes without --fail-on-drift), 1 = invalid arguments or an error\n" +
            "(git missing, bad ref, unreadable path, generator or write failure), 2 = drift / diagram changes with\n" +
            "--fail-on-drift. Note: these differ from --export, where 2 means a usage error.";

        private const string BaseName = "--base";
        private const string HeadName = "--head";
        private const string SourceDirName = "--source-dir";
        private const string ModeName = "--mode";
        private const string DiagramName = "--diagram";
        private const string OutputName = "--output";
        private const string FormatName = "--format";
        private const string FailOnDriftName = "--fail-on-drift";
        private const string SvgName = "--svg";

        private static readonly string[] ValueOptions = { BaseName, HeadName, SourceDirName, ModeName, DiagramName, OutputName, FormatName };
        private static readonly string[] FlagOptions = { FailOnDriftName, SvgName };
        private static readonly string[] HelpNames = { "-h", "--help" };
        private static readonly string[] ExportNames = { "--export", "-e" };

        /// <summary>File extensions the PR diff and drift check read.</summary>
        public static IReadOnlyList<string> SupportedExtensions { get; } = new[] { ".md", ".markdown", ".mmd", ".mermaid" };

        /// <summary>True for <c>.md</c>, <c>.markdown</c>, <c>.mmd</c> and <c>.mermaid</c> (case-insensitive).</summary>
        public static bool IsSupportedFile(string? path)
        {
            if (string.IsNullOrEmpty(path)) return false;
            var extension = System.IO.Path.GetExtension(path);
            return SupportedExtensions.Contains(extension, StringComparer.OrdinalIgnoreCase);
        }

        /// <summary>True for <c>.md</c> and <c>.markdown</c>.</summary>
        public static bool IsMarkdownFile(string? path)
        {
            var extension = string.IsNullOrEmpty(path) ? string.Empty : System.IO.Path.GetExtension(path);
            return extension.Equals(".md", StringComparison.OrdinalIgnoreCase) || extension.Equals(".markdown", StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>
        /// Generator mode names (case-insensitive): <c>auto</c>, <c>er</c>/<c>erdiagram</c>,
        /// <c>class</c>/<c>classdiagram</c>, <c>dependency</c>/<c>dependencies</c>/<c>deps</c>,
        /// <c>folder</c>/<c>folders</c>, <c>projects</c>/<c>project-deps</c>/<c>sln</c>, <c>api-sequence</c>/<c>openapi-sequence</c>,
        /// <c>api-endpoints</c>/<c>openapi</c>. Also used by drift markers.
        /// </summary>
        public static bool TryParseGeneratorMode(string? text, out CodebaseDiagramMode mode)
        {
            mode = CodebaseDiagramMode.Auto;
            switch ((text ?? string.Empty).Trim().ToLowerInvariant())
            {
                case "auto": mode = CodebaseDiagramMode.Auto; return true;
                case "er": case "erdiagram": mode = CodebaseDiagramMode.ErDiagram; return true;
                case "class": case "classdiagram": mode = CodebaseDiagramMode.ClassDiagram; return true;
                case "dependency": case "dependencies": case "deps": mode = CodebaseDiagramMode.DependencyGraph; return true;
                case "folder": case "folders": mode = CodebaseDiagramMode.FolderArchitecture; return true;
                case "projects": case "project-deps": case "sln": case "projectdependencies": mode = CodebaseDiagramMode.ProjectDependencies; return true;
                case "api-sequence": case "openapi-sequence": case "apisequence": mode = CodebaseDiagramMode.ApiSequence; return true;
                case "api-endpoints": case "openapi": case "apiendpoints": mode = CodebaseDiagramMode.ApiEndpoints; return true;
                default: return false;
            }
        }

        /// <summary>The canonical short name (<c>auto</c>, <c>er</c>, <c>class</c>, <c>dependency</c>, <c>folder</c>, <c>projects</c>, <c>api-sequence</c>, <c>api-endpoints</c>).</summary>
        public static string GetGeneratorModeName(CodebaseDiagramMode mode) => mode switch
        {
            CodebaseDiagramMode.ErDiagram => "er",
            CodebaseDiagramMode.ClassDiagram => "class",
            CodebaseDiagramMode.DependencyGraph => "dependency",
            CodebaseDiagramMode.FolderArchitecture => "folder",
            CodebaseDiagramMode.ProjectDependencies => "projects",
            CodebaseDiagramMode.ApiSequence => "api-sequence",
            CodebaseDiagramMode.ApiEndpoints => "api-endpoints",
            _ => "auto"
        };

        /// <summary><c>markdown</c>/<c>md</c> or <c>json</c> (case-insensitive).</summary>
        public static bool TryParseFormat(string? text, out PrDiffFormat format)
        {
            format = PrDiffFormat.Markdown;
            switch ((text ?? string.Empty).Trim().ToLowerInvariant())
            {
                case "markdown": case "md": format = PrDiffFormat.Markdown; return true;
                case "json": format = PrDiffFormat.Json; return true;
                default: return false;
            }
        }

        /// <summary>Index of <c>--diff-pr</c> before any <c>--</c> terminator; -1 when absent.</summary>
        internal static int IndexOfCommand(IReadOnlyList<string>? args, bool skipFirstArgument)
        {
            if (args == null) return -1;
            for (var i = skipFirstArgument ? 1 : 0; i < args.Count; i++)
            {
                var arg = Unquote(args[i]);
                if (arg == "--") return -1;
                if (string.Equals(arg, CommandName, StringComparison.OrdinalIgnoreCase)) return i;
            }
            return -1;
        }

        public static CliPrDiffParseResult Parse(IReadOnlyList<string> args, string currentDirectory, bool skipFirstArgument = false,
                                                 Func<string, bool>? fileExists = null, Func<string, bool>? directoryExists = null)
        {
            var commandIndex = IndexOfCommand(args, skipFirstArgument);
            if (commandIndex < 0) return CliPrDiffParseResult.NotPrDiffMode;

            fileExists ??= File.Exists;
            directoryExists ??= Directory.Exists;

            string? path = null;
            var values = new Dictionary<string, string>(StringComparer.Ordinal);
            var failOnDrift = false;
            var svg = false;
            var help = false;
            var export = false;
            string? firstError = null;

            for (var i = skipFirstArgument ? 1 : 0; i < args.Count; i++)
            {
                var arg = Unquote(args[i]);
                if (arg.Length == 0) continue;
                if (arg == "--") break;
                if (i == commandIndex) continue;

                if (HelpNames.Contains(arg, StringComparer.OrdinalIgnoreCase)) { help = true; continue; }
                if (ExportNames.Any(n => string.Equals(arg, n, StringComparison.OrdinalIgnoreCase)
                                         || arg.StartsWith("--export=", StringComparison.OrdinalIgnoreCase)))
                {
                    export = true;
                    continue;
                }

                if (string.Equals(arg, CommandName, StringComparison.OrdinalIgnoreCase))
                {
                    firstError ??= "--diff-pr was given more than once.";
                    continue;
                }

                var flag = MatchName(arg, FlagOptions, out var flagInline);
                if (flag != null)
                {
                    if (flagInline != null) { firstError ??= $"{flag} does not take a value."; continue; }
                    if (flag == FailOnDriftName) failOnDrift = true;
                    else svg = true;
                    continue;
                }

                var option = MatchName(arg, ValueOptions, out var inline);
                if (option != null)
                {
                    var value = inline;
                    if (value == null)
                    {
                        if (i + 1 >= args.Count || LooksLikeOption(Unquote(args[i + 1])))
                        {
                            firstError ??= $"{option} needs a value.";
                            continue;
                        }
                        value = Unquote(args[++i]);
                    }
                    if (string.IsNullOrWhiteSpace(value)) { firstError ??= $"{option} needs a value."; continue; }
                    values[option] = value; // the last one wins
                    continue;
                }

                if (arg.StartsWith('-') && arg.Length > 1)
                {
                    firstError ??= $"Unknown option '{arg}'.";
                    continue;
                }

                if (i == commandIndex + 1 && path == null)
                {
                    path = arg;
                    continue;
                }

                firstError ??= $"Unexpected argument '{arg}'. Put the file or folder right after --diff-pr.";
            }

            if (help) return Help();
            if (export) return Invalid("--diff-pr can't be combined with --export.");
            if (firstError != null) return Invalid(firstError);

            values.TryGetValue(BaseName, out var baseRef);
            values.TryGetValue(HeadName, out var headRef);
            values.TryGetValue(SourceDirName, out var sourceDir);
            values.TryGetValue(ModeName, out var modeText);
            values.TryGetValue(DiagramName, out var diagramText);
            values.TryGetValue(OutputName, out var output);
            values.TryGetValue(FormatName, out var formatText);

            if (baseRef != null && !GitRefValidator.IsSafeRefName(baseRef))
                return Invalid($"'{baseRef}' is not a valid git ref for --base.");
            if (headRef != null && !GitRefValidator.IsSafeRefName(headRef))
                return Invalid($"'{headRef}' is not a valid git ref for --head.");
            if (headRef != null && baseRef == null) return Invalid("--head needs --base.");
            if (baseRef != null && sourceDir != null) return Invalid("--base and --source-dir can't be combined.");
            if (modeText != null && sourceDir == null) return Invalid("--mode needs --source-dir.");
            if (diagramText != null && sourceDir == null) return Invalid("--diagram needs --source-dir.");
            if (svg && output == null) return Invalid("--svg needs --output.");

            var format = PrDiffFormat.Markdown;
            if (formatText != null && !TryParseFormat(formatText, out format))
                return Invalid($"Unsupported format '{formatText}'. Use markdown or json.");

            var generatorMode = CodebaseDiagramMode.Auto;
            if (modeText != null && !TryParseGeneratorMode(modeText, out generatorMode))
                return Invalid($"Unknown --mode '{modeText}'. Use auto, er, class, dependency, folder, projects, api-sequence or api-endpoints.");

            int? diagramNumber = null;
            if (diagramText != null)
            {
                if (!int.TryParse(diagramText, NumberStyles.None, CultureInfo.InvariantCulture, out var number) || number < 1)
                    return Invalid($"--diagram must be a positive number, not '{diagramText}'.");
                diagramNumber = number;
            }

            var fullPath = TryResolve(path ?? ".", currentDirectory);
            if (fullPath == null) return Invalid($"'{path}' is not a valid path.");
            var isFile = fileExists(fullPath);
            if (!isFile && !directoryExists(fullPath)) return Invalid($"'{path ?? "."}' was not found ({fullPath}).");
            if (isFile && !IsSupportedFile(fullPath))
                return Invalid($"'{System.IO.Path.GetFileName(fullPath)}' is not a Markdown or Mermaid file ({string.Join(", ", SupportedExtensions)}).");

            string? sourcePath = null;
            if (sourceDir != null)
            {
                if (!isFile) return Invalid("--source-dir needs a single Markdown or Mermaid file, not a folder.");
                sourcePath = TryResolve(sourceDir, currentDirectory);
                if (sourcePath == null) return Invalid($"'{sourceDir}' is not a valid --source-dir path.");
                if (!directoryExists(sourcePath)) return Invalid($"--source-dir '{sourceDir}' was not found ({sourcePath}).");
            }

            string? outputPath = null;
            if (output != null)
            {
                outputPath = TryResolve(output, currentDirectory);
                if (outputPath == null) return Invalid($"'{output}' is not a valid output path.");
                if (fileExists(outputPath)) return Invalid($"--output '{output}' is a file; give a folder.");
            }

            var mode = baseRef != null ? PrDiffMode.RefDiff : PrDiffMode.DriftCheck;
            return new CliPrDiffParseResult(true, true, null, PrDiffExitCodes.Clean, false, mode, fullPath, baseRef, headRef,
                sourcePath, generatorMode, diagramNumber, outputPath, format, failOnDrift, svg);
        }

        private static CliPrDiffParseResult Help() =>
            CliPrDiffParseResult.NotPrDiffMode with { IsPrDiffMode = true, IsValid = true, ShowHelp = true, ExitCode = PrDiffExitCodes.Clean };

        private static CliPrDiffParseResult Invalid(string message) =>
            CliPrDiffParseResult.NotPrDiffMode with { IsPrDiffMode = true, IsValid = false, ErrorMessage = message, ExitCode = PrDiffExitCodes.Error };

        /// <summary>The matched long name for <c>--name</c> or <c>--name=value</c> (case-insensitive), else null.</summary>
        private static string? MatchName(string arg, string[] names, out string? inlineValue)
        {
            inlineValue = null;
            foreach (var name in names)
            {
                if (string.Equals(arg, name, StringComparison.OrdinalIgnoreCase)) return name;
                if (arg.StartsWith(name + "=", StringComparison.OrdinalIgnoreCase))
                {
                    inlineValue = Unquote(arg.Substring(name.Length + 1));
                    return name;
                }
            }
            return null;
        }

        private static bool LooksLikeOption(string arg) => arg.Length > 1 && arg[0] == '-';

        private static string? TryResolve(string path, string currentDirectory)
        {
            try
            {
                var expanded = Environment.ExpandEnvironmentVariables(path);
                return GitWorkspaceStatusService.TryNormalizePath(
                    System.IO.Path.IsPathFullyQualified(expanded) ? expanded : System.IO.Path.Combine(currentDirectory ?? string.Empty, expanded));
            }
            catch (ArgumentException)
            {
                return null;
            }
        }

        private static string Unquote(string? arg)
        {
            var value = (arg ?? string.Empty).Trim();
            if (value.Length >= 2 && value[0] == '"' && value[^1] == '"') value = value[1..^1].Trim();
            return value;
        }
    }
}
