using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace MermaidDiagramApp.Services
{
    public enum CliCommand { Help, Validate, Lint, Diff, WorkspaceCheck, BatchExport, Version }

    /// <summary>Parsed, validated command line of mermaid-diagram-cli.</summary>
    public sealed class CliOptions
    {
        public CliCommand Command { get; init; }
        /// <summary>Positional arguments as written (paths or <c>git:</c> specs); resolved by the commands.</summary>
        public IReadOnlyList<string> Positionals { get; init; } = Array.Empty<string>();
        public string WorkingDirectory { get; init; } = string.Empty;
        public string? Format { get; init; }
        public string? Output { get; init; }
        public string? Config { get; init; }
        /// <summary>error | warn | info | never; null = config <c>failOn</c> or error.</summary>
        public string? FailOn { get; init; }
        public int? MinScore { get; init; }
        public bool NoGitIgnore { get; init; }
        public bool Quiet { get; init; }
        public bool Verbose { get; init; }
        /// <summary>auto | always | never.</summary>
        public string Color { get; init; } = "auto";
        public string? File { get; init; }
        public bool FailOnChange { get; init; }
        public string? Repo { get; init; }
        /// <summary>batch-export: svg, png, html, md, pptx (default html, md).</summary>
        public IReadOnlyList<string> Formats { get; init; } = new[] { "html", "md" };
        public string? Theme { get; init; }
        public int Scale { get; init; } = 2;
        public CliRendererKind Renderer { get; init; } = CliRendererKind.Auto;
        /// <summary>True when <c>--renderer</c> was given explicitly.</summary>
        public bool RendererSpecified { get; init; }
        public string? Browser { get; init; }
        public bool DiagramsOnly { get; init; }
        /// <summary>help: the command asked about.</summary>
        public string? HelpTopic { get; init; }

        /// <summary>Resolves a positional path against <see cref="WorkingDirectory"/>.</summary>
        public string Resolve(string path) => System.IO.Path.GetFullPath(System.IO.Path.Combine(WorkingDirectory, path));
    }

    public sealed record CliParseResult(CliOptions? Options, string? Error, string? Suggestion = null)
    {
        public bool Success => Options != null && Error == null;
    }

    /// <summary>
    /// Argument parser (spec §6.1): <c>--name value</c> and <c>--name=value</c>, last value wins, unknown options
    /// give a Levenshtein ≤ 2 suggestion, <c>--</c> ends options. Globs are not expanded (the shell does that).
    /// </summary>
    public static class CliArguments
    {
        public static IReadOnlyDictionary<string, CliCommand> Commands { get; } = new Dictionary<string, CliCommand>(StringComparer.Ordinal)
        {
            ["validate"] = CliCommand.Validate,
            ["lint"] = CliCommand.Lint,
            ["diff"] = CliCommand.Diff,
            ["workspace-check"] = CliCommand.WorkspaceCheck,
            ["batch-export"] = CliCommand.BatchExport,
            ["version"] = CliCommand.Version,
            ["help"] = CliCommand.Help
        };

        /// <summary>Options that take a value.</summary>
        public static IReadOnlyCollection<string> ValueOptions { get; } = new[]
        {
            "--format", "--output", "--config", "--fail-on", "--min-score", "--color", "--file", "--repo",
            "--formats", "--theme", "--scale", "--renderer", "--browser"
        };

        /// <summary>Switches without a value.</summary>
        public static IReadOnlyCollection<string> FlagOptions { get; } = new[]
        {
            "--no-gitignore", "--quiet", "--verbose", "--fail-on-change", "--diagrams-only", "--help"
        };

        private static readonly Dictionary<CliCommand, string[]> AllowedOptions = new()
        {
            [CliCommand.Validate] = new[] { "--format", "--output", "--config", "--fail-on", "--no-gitignore", "--quiet", "--verbose", "--color", "--renderer", "--browser" },
            [CliCommand.Lint] = new[] { "--format", "--output", "--config", "--fail-on", "--min-score", "--no-gitignore", "--quiet", "--verbose", "--color" },
            [CliCommand.Diff] = new[] { "--format", "--output", "--file", "--fail-on-change", "--repo", "--quiet", "--verbose", "--color", "--renderer", "--browser" },
            [CliCommand.WorkspaceCheck] = new[] { "--format", "--output", "--config", "--fail-on", "--no-gitignore", "--quiet", "--verbose", "--color" },
            [CliCommand.BatchExport] = new[] { "--output", "--config", "--formats", "--theme", "--scale", "--renderer", "--browser", "--diagrams-only", "--no-gitignore", "--quiet", "--verbose", "--color" },
            [CliCommand.Version] = new[] { "--format", "--quiet", "--verbose", "--color" },
            [CliCommand.Help] = new[] { "--quiet", "--verbose", "--color" }
        };

        public static IReadOnlyList<string> BatchFormats { get; } = new[] { "svg", "png", "html", "md", "pptx" };

        public static CliParseResult Parse(string[] args, string cwd)
        {
            args ??= Array.Empty<string>();
            if (args.Length == 0) return new CliParseResult(new CliOptions { Command = CliCommand.Help, WorkingDirectory = cwd }, null);

            var first = args[0];
            if (first is "--help" or "-h" or "-?") return new CliParseResult(new CliOptions { Command = CliCommand.Help, WorkingDirectory = cwd }, null);
            if (first is "--version") return new CliParseResult(new CliOptions { Command = CliCommand.Version, WorkingDirectory = cwd }, null);
            if (!Commands.TryGetValue(first, out var command))
            {
                var suggestion = Suggest(first, Commands.Keys);
                return new CliParseResult(null, $"Unknown command '{first}'.", suggestion);
            }

            var values = new Dictionary<string, string>(StringComparer.Ordinal);
            var flags = new HashSet<string>(StringComparer.Ordinal);
            var positionals = new List<string>();
            var endOfOptions = false;
            for (var i = 1; i < args.Length; i++)
            {
                var arg = args[i];
                if (endOfOptions || !arg.StartsWith("-", StringComparison.Ordinal) || arg == "-")
                {
                    positionals.Add(arg);
                    continue;
                }

                if (arg == "--")
                {
                    endOfOptions = true;
                    continue;
                }

                if (arg is "-h" or "-?") arg = "--help";
                if (arg == "-o") arg = "--output";
                string name = arg;
                string? inline = null;
                var eq = arg.IndexOf('=');
                if (eq > 0)
                {
                    name = arg.Substring(0, eq);
                    inline = arg.Substring(eq + 1);
                }

                if (ValueOptions.Contains(name))
                {
                    if (!AllowedOptions[command].Contains(name)) return new CliParseResult(null, $"Option '{name}' is not valid for '{first}'.");
                    if (inline == null)
                    {
                        if (i + 1 >= args.Length) return new CliParseResult(null, $"Option '{name}' needs a value.");
                        inline = args[++i];
                    }

                    values[name] = inline; // last one wins
                    continue;
                }

                if (FlagOptions.Contains(name))
                {
                    if (inline != null) return new CliParseResult(null, $"Option '{name}' doesn't take a value.");
                    if (name != "--help" && !AllowedOptions[command].Contains(name)) return new CliParseResult(null, $"Option '{name}' is not valid for '{first}'.");
                    flags.Add(name);
                    continue;
                }

                return new CliParseResult(null, $"Unknown option '{name}'.", Suggest(name, ValueOptions.Concat(FlagOptions)));
            }

            if (flags.Contains("--help"))
            {
                return new CliParseResult(new CliOptions { Command = CliCommand.Help, HelpTopic = first, WorkingDirectory = cwd }, null);
            }

            string? Get(string key) => values.TryGetValue(key, out var v) ? v : null;

            // positional arity
            switch (command)
            {
                case CliCommand.Validate:
                case CliCommand.Lint:
                    if (positionals.Count == 0) return new CliParseResult(null, $"'{first}' needs at least one file or folder.");
                    break;
                case CliCommand.Diff:
                    if (positionals.Count != 2) return new CliParseResult(null, "'diff' needs exactly two versions: <A> <B>.");
                    break;
                case CliCommand.WorkspaceCheck:
                case CliCommand.BatchExport:
                    if (positionals.Count != 1) return new CliParseResult(null, $"'{first}' needs exactly one folder.");
                    break;
                case CliCommand.Version:
                    if (positionals.Count != 0) return new CliParseResult(null, "'version' takes no arguments.");
                    break;
                case CliCommand.Help:
                    if (positionals.Count > 1) return new CliParseResult(null, "'help' takes at most one command name.");
                    if (positionals.Count == 1 && !Commands.ContainsKey(positionals[0]))
                        return new CliParseResult(null, $"Unknown command '{positionals[0]}'.", Suggest(positionals[0], Commands.Keys));
                    break;
            }

            var format = Get("--format")?.Trim().ToLowerInvariant();
            if (format != null)
            {
                var allowed = command switch
                {
                    CliCommand.Diff => new[] { "md", "json", "text" },
                    CliCommand.Version => new[] { "text", "json" },
                    _ => new[] { "text", "json", "sarif" }
                };
                if (!allowed.Contains(format)) return new CliParseResult(null, $"Unknown format '{format}'. Use {string.Join(", ", allowed)}.", Suggest(format, allowed));
            }

            var failOn = Get("--fail-on")?.Trim().ToLowerInvariant();
            if (failOn != null && failOn is not ("error" or "warn" or "warning" or "info" or "never"))
                return new CliParseResult(null, $"--fail-on must be error, warn, info or never (got '{failOn}').");
            if (failOn == "warning") failOn = "warn";

            int? minScore = null;
            if (Get("--min-score") is { } ms)
            {
                if (!int.TryParse(ms, NumberStyles.Integer, CultureInfo.InvariantCulture, out var m) || m < 0 || m > 100)
                    return new CliParseResult(null, $"--min-score must be a number from 0 to 100 (got '{ms}').");
                minScore = m;
            }

            var color = (Get("--color") ?? "auto").Trim().ToLowerInvariant();
            if (color is not ("auto" or "always" or "never")) return new CliParseResult(null, $"--color must be auto, always or never (got '{color}').");

            var scale = 2;
            if (Get("--scale") is { } sc)
            {
                if (!int.TryParse(sc, NumberStyles.Integer, CultureInfo.InvariantCulture, out scale) || scale < 1 || scale > 4)
                    return new CliParseResult(null, $"--scale must be 1, 2, 3 or 4 (got '{sc}').");
            }

            var renderer = CliRendererKind.Auto;
            if (Get("--renderer") is { } r && !HeadlessBrowserLocator.TryParseRenderer(r, out renderer))
                return new CliParseResult(null, $"--renderer must be auto, chrome, edge or none (got '{r}').");

            IReadOnlyList<string> formats = new[] { "html", "md" };
            if (Get("--formats") is { } fs)
            {
                var list = fs.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Select(x => x.ToLowerInvariant()).Distinct().ToList();
                if (list.Count == 0) return new CliParseResult(null, "--formats needs at least one of svg, png, html, md, pptx.");
                foreach (var f in list)
                {
                    if (!BatchFormats.Contains(f)) return new CliParseResult(null, $"Unknown export format '{f}'. Use svg, png, html, md, pptx.", Suggest(f, BatchFormats));
                }

                formats = list;
            }

            return new CliParseResult(new CliOptions
            {
                Command = command,
                Positionals = positionals,
                WorkingDirectory = cwd,
                Format = format,
                Output = Get("--output"),
                Config = Get("--config"),
                FailOn = failOn,
                MinScore = minScore,
                NoGitIgnore = flags.Contains("--no-gitignore"),
                Quiet = flags.Contains("--quiet"),
                Verbose = flags.Contains("--verbose"),
                Color = color,
                File = Get("--file"),
                FailOnChange = flags.Contains("--fail-on-change"),
                Repo = Get("--repo"),
                Formats = formats,
                Theme = Get("--theme"),
                Scale = scale,
                Renderer = renderer,
                RendererSpecified = values.ContainsKey("--renderer"),
                Browser = Get("--browser"),
                DiagramsOnly = flags.Contains("--diagrams-only"),
                HelpTopic = command == CliCommand.Help && positionals.Count == 1 ? positionals[0] : null
            }, null);
        }

        /// <summary>The closest candidate within edit distance 2, or null.</summary>
        public static string? Suggest(string input, IEnumerable<string> candidates)
        {
            string? best = null;
            var bestDistance = int.MaxValue;
            foreach (var c in candidates.OrderBy(c => c, StringComparer.Ordinal))
            {
                var d = Levenshtein(input, c);
                if (d < bestDistance)
                {
                    bestDistance = d;
                    best = c;
                }
            }

            return bestDistance <= 2 ? best : null;
        }

        public static int Levenshtein(string a, string b)
        {
            a ??= string.Empty;
            b ??= string.Empty;
            var prev = new int[b.Length + 1];
            var cur = new int[b.Length + 1];
            for (var j = 0; j <= b.Length; j++) prev[j] = j;
            for (var i = 1; i <= a.Length; i++)
            {
                cur[0] = i;
                for (var j = 1; j <= b.Length; j++)
                {
                    var cost = a[i - 1] == b[j - 1] ? 0 : 1;
                    cur[j] = System.Math.Min(System.Math.Min(cur[j - 1] + 1, prev[j] + 1), prev[j - 1] + cost);
                }

                (prev, cur) = (cur, prev);
            }

            return prev[b.Length];
        }
    }
}
