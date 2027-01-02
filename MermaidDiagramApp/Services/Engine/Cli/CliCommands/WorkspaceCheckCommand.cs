using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;

namespace MermaidDiagramApp.Services
{
    /// <summary><c>workspace-check</c>: cross-file link validation (LINK001–LINK008, spec §3.3).</summary>
    public static class WorkspaceCheckCommand
    {
        public static async Task<int> RunAsync(CliCommandContext ctx)
        {
            var o = ctx.Options;
            var root = o.Resolve(o.Positionals[0]);
            if (!ctx.Fs.DirectoryExists(root)) throw new CliUsageException($"Not a folder: {o.Positionals[0]}");

            var configs = new CliLintConfigResolver(ctx.Fs, o.Config, ctx.Environment.CurrentDirectory);
            var cfg = configs.For(System.IO.Path.Combine(root, "_"), root);
            var findings = new List<CliFinding>();
            if (cfg.Path != null) findings.AddRange(CliLintConfigResolver.ToFindings(cfg, ctx.DisplayPath));
            if (cfg.HasErrors)
            {
                ctx.WriteReport(CliReportWriter.Render(ctx, "workspace-check", findings, null, 0, CliRules.Links));
                return CliExitCodes.UsageOrIo;
            }

            var graph = await BuildGraphAsync(ctx, root, cfg.Config.SeverityFor(WorkspaceLinkRules.OrphanDocument, LintSeverity.Off) != LintSeverity.Off).ConfigureAwait(false);
            findings.AddRange(ToFindings(ctx, graph, cfg.Config));

            LintSeverity? threshold = cfg.Config.FailOn;
            if (o.FailOn != null) CliRules.TryParseFailOn(o.FailOn, out threshold);

            var s = graph.Summary;
            ctx.Info($"{s.Documents} documents · {s.Diagrams} diagrams · {s.Links} links · {s.Broken} broken · {s.Cycles} {(s.Cycles == 1 ? "cycle" : "cycles")}{(graph.Truncated ? " (truncated)" : string.Empty)}");
            ctx.WriteReport(CliReportWriter.Render(ctx, "workspace-check", findings, null, s.Documents, CliRules.Links, w => WriteSummary(w, s, graph.Truncated)));
            return CliReportWriter.ExitCodeFor(findings, threshold);
        }

        public static async Task<WorkspaceLinkGraph> BuildGraphAsync(CliCommandContext ctx, string root, bool reportOrphans = false)
        {
            var resolver = ctx.CreateResolver();
            var explorer = new WorkspaceExplorerService(ctx.Fs.AsCodebaseFileSource(), resolver);
            string? Read(string path) => ctx.Fs.ReadAllText(path, 2L * 1024 * 1024);
            var service = new WorkspaceLinkGraphService(explorer, new SubDiagramNavigationService(resolver, Read), resolver, Read) { ReportOrphanDocuments = reportOrphans };
            return await service.BuildAsync(root, ctx.ExplorerOptions(), null, ctx.CancellationToken).ConfigureAwait(false);
        }

        /// <summary>Graph diagnostics as findings, re-graded by the config's <c>rules</c> section (off = dropped).</summary>
        public static IReadOnlyList<CliFinding> ToFindings(CliCommandContext ctx, WorkspaceLinkGraph graph, LintEffectiveConfig config)
        {
            var list = new List<CliFinding>();
            foreach (var d in graph.Diagnostics)
            {
                var severity = config.SeverityFor(d.RuleId, d.Severity);
                if (severity == LintSeverity.Off) continue;
                var detail = d.Detail;
                var full = string.IsNullOrEmpty(detail.SourceFullPath) ? System.IO.Path.Combine(graph.RootPath, detail.SourceRelativePath) : detail.SourceFullPath;
                var path = ctx.DisplayPath(full);
                var message = d.CyclePath is { Count: > 0 } cycle && !detail.Message.Contains('→') ? "Cycle: " + string.Join(" → ", cycle) : detail.Message;
                list.Add(new CliFinding(d.RuleId, CliRules.NameOf(d.RuleId), severity, message, path, System.Math.Max(1, detail.Line), System.Math.Max(1, detail.Column),
                    null, Array.Empty<string>(), CliRules.Fingerprint(d.RuleId, detail.SourceRelativePath, detail.Target, detail.Reason.ToString())));
            }

            return list;
        }

        private static void WriteSummary(Utf8JsonWriter w, WorkspaceGraphSummary s, bool truncated)
        {
            w.WriteStartObject("graph");
            w.WriteNumber("documents", s.Documents);
            w.WriteNumber("diagrams", s.Diagrams);
            w.WriteNumber("links", s.Links);
            w.WriteNumber("externalLinks", s.ExternalLinks);
            w.WriteNumber("broken", s.Broken);
            w.WriteNumber("cycles", s.Cycles);
            w.WriteNumber("orphanDocuments", s.OrphanDocuments);
            w.WriteBoolean("truncated", truncated);
            w.WriteEndObject();
        }
    }
}
