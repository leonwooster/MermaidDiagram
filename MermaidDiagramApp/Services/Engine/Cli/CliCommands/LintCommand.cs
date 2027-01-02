using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

namespace MermaidDiagramApp.Services
{
    /// <summary><c>lint</c>: architecture lint + health score per document (spec §4, §6.1).</summary>
    public static class LintCommand
    {
        public static async Task<int> RunAsync(CliCommandContext ctx)
        {
            var o = ctx.Options;
            var inputs = await ctx.ResolveInputsAsync(o.Positionals).ConfigureAwait(false);
            var configs = new CliLintConfigResolver(ctx.Fs, o.Config, ctx.Environment.CurrentDirectory);
            var engine = new LintEngine();
            var findings = new List<CliFinding>();
            var documents = new List<CliDocumentHealth>();
            var reportedConfigs = new HashSet<string>(StringComparer.Ordinal);
            var failingDocuments = false;
            var configError = false;
            LintSeverity? explicitThreshold = null;
            var hasExplicit = o.FailOn != null && CliRules.TryParseFailOn(o.FailOn, out explicitThreshold);

            foreach (var file in inputs)
            {
                ctx.CancellationToken.ThrowIfCancellationRequested();
                var cfg = configs.For(file.FullPath, file.ScanRoot);
                if (cfg.Path != null && reportedConfigs.Add(cfg.Path))
                {
                    findings.AddRange(CliLintConfigResolver.ToFindings(cfg, ctx.DisplayPath));
                    if (cfg.HasErrors) ctx.Info($"error: {ctx.DisplayPath(cfg.Path)} has errors; fix them or pass --config.");
                }

                if (cfg.HasErrors)
                {
                    configError = true;
                    continue;
                }

                var relative = CliLintConfigResolver.RelativeTo(cfg, file.FullPath);
                if (cfg.Config.IsIgnored(relative))
                {
                    documents.Add(new CliDocumentHealth(file.DisplayPath, null, true, 0));
                    ctx.Verbose($"{file.DisplayPath}: ignored by {ctx.DisplayPath(cfg.Path ?? string.Empty)}");
                    continue;
                }

                var text = ctx.ReadInput(file.FullPath);
                var result = engine.LintDocument(relative, text, file.IsMarkdown, cfg.Config, null, ctx.CancellationToken);
                var documentFindings = result.Diagrams.SelectMany(d => d.Issues)
                    .Where(i => i.Severity != LintSeverity.Off)
                    .Select(i => new CliFinding(i.RuleId, i.RuleName, i.Severity, i.Message, file.DisplayPath, i.Line, System.Math.Max(1, i.Column), i.DiagramIndex,
                        i.Elements.Select(e => e.Key).ToList(), i.Fingerprint))
                    .ToList();
                findings.AddRange(documentFindings);
                // result.ConfigDiagnostics repeat the config file's diagnostics, already reported above

                documents.Add(new CliDocumentHealth(file.DisplayPath, result.Health, result.Ignored, result.Diagrams.Count) { DiagramResults = result.Diagrams });

                var threshold = hasExplicit ? explicitThreshold : cfg.Config.FailOn;
                if (CliReportWriter.ExitCodeFor(documentFindings, threshold) == CliExitCodes.Findings) failingDocuments = true;

                var minScore = o.MinScore ?? (cfg.Config.MinScore > 0 ? cfg.Config.MinScore : (int?)null);
                if (minScore is { } min && result.Health is { } h && h.Score < min)
                {
                    failingDocuments = true;
                    ctx.Info($"{file.DisplayPath}: health {h.Score} is below the minimum {min}.");
                }
            }

            var rules = CliRules.LintRules().Concat(CliRules.Config).ToList();
            ctx.WriteReport(CliReportWriter.Render(ctx, "lint", findings, documents, inputs.Count, rules));
            if (configError) return CliExitCodes.UsageOrIo;
            return failingDocuments ? CliExitCodes.Findings : CliExitCodes.Ok;
        }
    }
}
