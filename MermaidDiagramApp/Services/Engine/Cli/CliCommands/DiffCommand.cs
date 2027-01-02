using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace MermaidDiagramApp.Services
{
    /// <summary>A diff side: a file, or a file at a git ref.</summary>
    public sealed record CliVersionSpec(string Raw, string? GitRef, string? Path)
    {
        public bool IsGit => GitRef != null;
    }

    /// <summary>
    /// <c>diff &lt;A&gt; &lt;B&gt;</c>: structural diff of two files or versions (spec §6.1). A/B are a path,
    /// <c>git:&lt;ref&gt;:&lt;path&gt;</c>, or <c>git:&lt;ref&gt;</c> with <c>--file</c>. Git runs read-only commands only.
    /// </summary>
    public static class DiffCommand
    {
        /// <summary>Parses one side. <paramref name="file"/> is <c>--file</c> (used by <c>git:&lt;ref&gt;</c>).</summary>
        public static bool TryParseSpec(string raw, string? file, out CliVersionSpec? spec, out string? error)
        {
            spec = null;
            error = null;
            if (string.IsNullOrWhiteSpace(raw))
            {
                error = "Empty version.";
                return false;
            }

            if (!raw.StartsWith("git:", StringComparison.Ordinal))
            {
                spec = new CliVersionSpec(raw, null, raw);
                return true;
            }

            var rest = raw.Substring(4);
            var colon = rest.IndexOf(':');
            var gitRef = colon < 0 ? rest : rest.Substring(0, colon);
            var path = colon < 0 ? file : rest.Substring(colon + 1);
            if (gitRef.Length == 0 || gitRef.StartsWith("-", StringComparison.Ordinal) ||
                !(GitRefValidator.IsSafeRefName(gitRef) || GitRefValidator.IsResolvedHash(gitRef)))
            {
                error = $"invalid git ref '{gitRef}'";
                return false;
            }

            if (string.IsNullOrWhiteSpace(path))
            {
                error = $"'{raw}' needs a path: use git:<ref>:<path> or --file <path>.";
                return false;
            }

            spec = new CliVersionSpec(raw, gitRef, path);
            return true;
        }

        public static async Task<int> RunAsync(CliCommandContext ctx)
        {
            var o = ctx.Options;
            if (!TryParseSpec(o.Positionals[0], o.File, out var a, out var errorA)) throw new CliUsageException(errorA!);
            if (!TryParseSpec(o.Positionals[1], o.File, out var b, out var errorB)) throw new CliUsageException(errorB!);

            GitRepositoryService? git = null;
            string? repoRoot = null;
            if (a!.IsGit || b!.IsGit)
            {
                (git, repoRoot) = await OpenRepositoryAsync(ctx).ConfigureAwait(false);
            }

            var before = await ReadSideAsync(ctx, a, git, repoRoot).ConfigureAwait(false);
            var after = await ReadSideAsync(ctx, b!, git, repoRoot).ConfigureAwait(false);
            var documentPath = b!.Path ?? a.Path ?? "diagram.mmd";
            var isMarkdown = MermaidFileKinds.IsMarkdownPath(documentPath);
            var diff = StructuralDiffEngine.CompareDocuments(before, after, isMarkdown);
            var hasChanges = HasChanges(diff);

            var options = new PrReviewOptions(Path.GetFileName(documentPath), a.Raw, b.Raw, null, ctx.ToolVersion, ctx.Environment.Clock.GetUtcNow());
            string report;
            switch (o.Format ?? "text")
            {
                case "md":
                    report = PrReviewExportBuilder.BuildMarkdown(diff, options);
                    break;
                case "json":
                    report = PrReviewExportBuilder.BuildJson(diff, options);
                    break;
                default:
                    report = FormatText(diff, a.Raw, b.Raw);
                    break;
            }

            if (!report.EndsWith("\n", StringComparison.Ordinal)) report += "\n";
            if (o.Output != null && IsFolderTarget(ctx, o.Output))
            {
                var folder = o.Resolve(o.Output);
                ctx.Fs.CreateDirectory(folder);
                ctx.Fs.WriteAllText(Path.Combine(folder, "review.md"), PrReviewExportBuilder.BuildMarkdown(diff, options));
                ctx.Fs.WriteAllText(Path.Combine(folder, "review.json"), PrReviewExportBuilder.BuildJson(diff, options));
                ctx.Info($"Review written to {ctx.DisplayPath(folder)} (review.md, review.json)");
            }
            else
            {
                ctx.WriteReport(report);
            }

            if (!o.Quiet)
            {
                var t = diff.Totals;
                ctx.Stderr.WriteLine(string.Create(CultureInfo.InvariantCulture,
                    $"{(hasChanges ? "Changed" : "No structural changes")}: +{t.Added} −{t.Removed} ~{t.Modified} renamed {t.Renamed} · churn {t.ChurnPercent:0.0}% · stability {t.StabilityScore:0.0}"));
            }

            return hasChanges && o.FailOnChange ? CliExitCodes.Findings : CliExitCodes.Ok;
        }

        public static bool HasChanges(StructuralDocumentDiff diff) =>
            diff.Totals.Added + diff.Totals.Removed + diff.Totals.Modified + diff.Totals.Renamed > 0
            || diff.AddedDiagramIndexes.Count > 0 || diff.RemovedDiagramIndexes.Count > 0
            || diff.Diagrams.Any(d => !d.IsStructural && !string.Equals(d.BeforeCode, d.AfterCode, StringComparison.Ordinal));

        public static string FormatText(StructuralDocumentDiff diff, string beforeLabel, string afterLabel)
        {
            var sb = new StringBuilder();
            sb.Append("Diff ").Append(beforeLabel).Append(" → ").Append(afterLabel).Append('\n');
            foreach (var d in diff.Diagrams)
            {
                var m = d.Metrics;
                sb.Append(string.Create(CultureInfo.InvariantCulture,
                    $"\nDiagram {d.PairIndex + 1} ({d.DiagramType}{(d.Title != null ? ", " + d.Title : string.Empty)}): +{m.Added} −{m.Removed} ~{m.Modified} renamed {m.Renamed} · churn {m.ChurnPercent:0.0}%\n"));
                foreach (var c in d.Changes.Where(c => c.Change != DiagramChangeKind.Unchanged))
                {
                    var sign = c.Change switch { DiagramChangeKind.Added => "+", DiagramChangeKind.Removed => "-", _ => "~" };
                    sb.Append("  ").Append(sign).Append(' ').Append(c.Kind.ToString().ToLowerInvariant()).Append(' ').Append(c.Key);
                    if (c.RenamedFrom != null) sb.Append(" (renamed from ").Append(c.RenamedFrom).Append(')');
                    var line = c.AfterLine ?? c.BeforeLine;
                    if (line != null) sb.Append("  L").Append(line.Value.ToString(CultureInfo.InvariantCulture));
                    sb.Append('\n');
                }

                if (!string.IsNullOrEmpty(d.UnifiedTextDiff)) sb.Append('\n').Append(d.UnifiedTextDiff.TrimEnd('\n')).Append('\n');
            }

            foreach (var i in diff.AddedDiagramIndexes) sb.Append("\n+ diagram ").Append(i + 1).Append(" added\n");
            foreach (var i in diff.RemovedDiagramIndexes) sb.Append("\n- diagram ").Append(i + 1).Append(" removed\n");
            var t = diff.Totals;
            sb.Append(string.Create(CultureInfo.InvariantCulture,
                $"\nTotal: +{t.Added} −{t.Removed} ~{t.Modified} renamed {t.Renamed} unchanged {t.Unchanged} · churn {t.ChurnPercent:0.0}% · stability {t.StabilityScore:0.0}\n"));
            return sb.ToString();
        }

        private static bool IsFolderTarget(CliCommandContext ctx, string output) =>
            output.EndsWith("/", StringComparison.Ordinal) || output.EndsWith("\\", StringComparison.Ordinal) || ctx.Fs.DirectoryExists(ctx.Options.Resolve(output));

        private static async Task<(GitRepositoryService Git, string Root)> OpenRepositoryAsync(CliCommandContext ctx)
        {
            var runner = ctx.Environment.GitRunner ?? throw new CliUsageException("git not found");
            var probe = await runner.RunAsync(ctx.Environment.CurrentDirectory, ctx.CancellationToken, "--version").ConfigureAwait(false);
            if (probe == null) throw new CliUsageException("git not found");
            var git = new GitRepositoryService(runner);
            var start = ctx.Options.Repo != null ? ctx.Options.Resolve(ctx.Options.Repo) : ctx.Environment.CurrentDirectory;
            var root = await git.GetRepositoryRootAsync(start, ctx.CancellationToken).ConfigureAwait(false);
            if (string.IsNullOrWhiteSpace(root)) throw new CliUsageException($"Not a git repository: {ctx.DisplayPath(start)}");
            return (git, Path.GetFullPath(root.Trim()));
        }

        private static async Task<string> ReadSideAsync(CliCommandContext ctx, CliVersionSpec spec, GitRepositoryService? git, string? root)
        {
            if (!spec.IsGit) return ctx.ReadInput(ctx.Options.Resolve(spec.Path!));

            var full = ctx.Options.Resolve(spec.Path!);
            var relative = Path.GetRelativePath(root!, full).Replace('\\', '/');
            if (relative.StartsWith("../", StringComparison.Ordinal) || relative == ".." || Path.IsPathRooted(relative))
                throw new CliUsageException($"{spec.Path} is outside the repository {ctx.DisplayPath(root!)}.");
            var text = await git!.GetFileAtRefAsync(root!, spec.GitRef!, relative, ctx.CancellationToken).ConfigureAwait(false);
            return text ?? throw new CliUsageException($"{relative} was not found at {spec.GitRef}.");
        }
    }
}
