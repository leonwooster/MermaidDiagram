using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace MermaidDiagramApp.Services
{
    /// <summary>
    /// mermaid-diagram-cli entry point (spec §6.1). Exit codes: 0 OK, 1 findings, 2 usage/IO/config/cancel/unexpected.
    /// Never touches the network; git runs read-only commands; svg/png use an optional local headless browser.
    /// </summary>
    public static class CliApplication
    {
        public static async Task<int> RunAsync(string[] args, TextWriter stdout, TextWriter stderr, CliEnvironment environment, CancellationToken ct)
        {
            if (stdout == null) throw new ArgumentNullException(nameof(stdout));
            if (stderr == null) throw new ArgumentNullException(nameof(stderr));
            environment ??= CliEnvironment.CreateDefault(AppContext.BaseDirectory);

            var parsed = CliArguments.Parse(args ?? Array.Empty<string>(), environment.CurrentDirectory);
            if (!parsed.Success)
            {
                stderr.WriteLine("error: " + parsed.Error);
                if (parsed.Suggestion != null) stderr.WriteLine($"Did you mean '{parsed.Suggestion}'?");
                stderr.WriteLine("Run 'mermaid-diagram-cli help' for usage.");
                return CliExitCodes.UsageOrIo;
            }

            var options = parsed.Options!;
            var ctx = new CliCommandContext(options, environment, stdout, stderr, ct);
            try
            {
                ct.ThrowIfCancellationRequested();
                return options.Command switch
                {
                    CliCommand.Validate => await ValidateCommand.RunAsync(ctx).ConfigureAwait(false),
                    CliCommand.Lint => await LintCommand.RunAsync(ctx).ConfigureAwait(false),
                    CliCommand.Diff => await DiffCommand.RunAsync(ctx).ConfigureAwait(false),
                    CliCommand.WorkspaceCheck => await WorkspaceCheckCommand.RunAsync(ctx).ConfigureAwait(false),
                    CliCommand.BatchExport => await BatchExportCommand.RunAsync(ctx).ConfigureAwait(false),
                    CliCommand.Version => await VersionCommand.RunAsync(ctx).ConfigureAwait(false),
                    _ => Help(stdout, options.HelpTopic)
                };
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                stderr.WriteLine("Cancelled.");
                return CliExitCodes.UsageOrIo;
            }
            catch (CliUsageException ex)
            {
                stderr.WriteLine("error: " + ex.Message);
                return CliExitCodes.UsageOrIo;
            }
            catch (HeadlessRenderException ex)
            {
                stderr.WriteLine("error: rendering failed: " + ex.Message);
                return CliExitCodes.UsageOrIo;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                stderr.WriteLine("error: " + Logging.LogSanitizer.Sanitize(ex.Message));
                if (options.Verbose) stderr.WriteLine(ex.ToString());
                return CliExitCodes.UsageOrIo;
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                stderr.WriteLine($"error: unexpected {ex.GetType().Name}: {Logging.LogSanitizer.Sanitize(ex.Message)}");
                if (options.Verbose) stderr.WriteLine(ex.ToString());
                else stderr.WriteLine("Run again with --verbose for details.");
                return CliExitCodes.UsageOrIo;
            }
        }

        public const string Usage = @"mermaid-diagram-cli <command> [options]

Commands:
  validate <path>...            Static validation of .mmd/.mermaid/.md files (fences, diagram type, parser errors,
                                directive syntax, front matter). --renderer chrome adds full mermaid.parse checks.
  lint <path>...                Architecture lint + health score.
  diff <A> <B>                  Structural diff of two files or versions (A/B: path | git:<ref>:<path> | git:<ref> with --file).
  workspace-check <folder>      Cross-file link validation (broken files/anchors/diagram ids, cycles, ambiguity).
  batch-export <folder>         Export a whole folder.
  version                       Print version, engine info and bundled Mermaid version.
  help [command]                Usage.

Common options:
  --format <f>                  validate/lint/workspace-check: text|json|sarif   diff: md|json|text
  --output <file|dir>           Write the report to a file (default stdout). batch-export: output folder.
  --config <file>               .mermaidlint.json (default: nearest, upward search).
  --fail-on <error|warn|never>  lint/validate/workspace-check threshold for exit code 1 (default: config.failOn or error).
  --min-score <0-100>           lint: also fail when any document health < N.
  --no-gitignore                Don't apply .gitignore when scanning folders.
  --quiet | --verbose           Verbosity on stderr.
  --color <auto|always|never>   ANSI colours on text output (auto = TTY and no NO_COLOR).
diff options:     --file <path> (for git:<ref> specs) · --fail-on-change · --repo <dir>
batch-export:     --formats svg,png,html,md,pptx (default html,md) · --theme <preset> · --scale <1-4>
                  --renderer auto|chrome|edge|none (default auto) · --browser <path> · --diagrams-only

Exit codes: 0 OK · 1 findings (or changes with --fail-on-change, failed export items) · 2 usage, I/O, invalid config,
missing renderer, cancellation. The CLI never connects to the network.
";

        private static readonly Dictionary<string, string> CommandHelp = new(StringComparer.Ordinal)
        {
            ["validate"] = "mermaid-diagram-cli validate <path>... [--format text|json|sarif] [--output <file>] [--fail-on error|warn|never] [--renderer chrome|edge --browser <path>]\n\nRules VAL001-VAL012: unclosed fences, empty diagrams, unknown types, unclosed subgraphs/blocks, state problems,\ninvalid front matter, walkthrough directives, invalid/duplicate %% @id; mermaid.parse errors with --renderer.\n",
            ["lint"] = "mermaid-diagram-cli lint <path>... [--config <file>] [--format text|json|sarif] [--output <file>] [--fail-on error|warn|never] [--min-score N]\n\nArchitecture rules ARCH001-ARCH009, STYLE001-STYLE006, SEQ001-SEQ002, CLS001, ER001 and a health score (A-F).\nConfigure with .mermaidlint.json (nearest one upward, stopping at the git root).\n",
            ["diff"] = "mermaid-diagram-cli diff <A> <B> [--file <path>] [--repo <dir>] [--format md|json|text] [--output <file|dir/>] [--fail-on-change]\n\nA/B: a path, git:<ref>:<path>, or git:<ref> together with --file <path>. Git runs read-only commands only.\n",
            ["workspace-check"] = "mermaid-diagram-cli workspace-check <folder> [--config <file>] [--format text|json|sarif] [--output <file>] [--fail-on error|warn|never] [--no-gitignore]\n\nRules LINK001-LINK008: missing files, anchors, diagrams and diagram ids, blocked links, cycles, ambiguous wiki links.\n",
            ["batch-export"] = "mermaid-diagram-cli batch-export <folder> --output <dir> [--formats svg,png,html,md,pptx] [--theme <preset>] [--scale 1-4]\n                             [--renderer auto|chrome|edge|none] [--browser <path>] [--diagrams-only] [--no-gitignore]\n\nhtml and md need no browser. svg and png need a local Chrome/Edge (started offline); without one they fail with exit 2.\n",
            ["version"] = "mermaid-diagram-cli version [--format text|json]\n",
            ["help"] = "mermaid-diagram-cli help [command]\n"
        };

        private static int Help(TextWriter stdout, string? topic)
        {
            stdout.Write(topic != null && CommandHelp.TryGetValue(topic, out var text) ? text : Usage);
            return CliExitCodes.Ok;
        }
    }
}
