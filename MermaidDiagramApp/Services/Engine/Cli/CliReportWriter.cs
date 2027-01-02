using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;

namespace MermaidDiagramApp.Services
{
    /// <summary>Renders validate / lint / workspace-check results as text, JSON (schema v1) or SARIF, and maps them to exit codes.</summary>
    public static class CliReportWriter
    {
        public const int JsonSchemaVersion = 1;

        public static string Render(CliCommandContext ctx, string command, IReadOnlyList<CliFinding> findings, IReadOnlyList<CliDocumentHealth>? documents,
            int files, IReadOnlyList<CliRuleDescriptor> rules, Action<Utf8JsonWriter>? extraJson = null)
        {
            switch (ctx.Options.Format ?? "text")
            {
                case "json":
                    return Json(ctx.ToolVersion, command, findings, documents, files, extraJson);
                case "sarif":
                    var referenced = findings.Select(f => f.RuleId).ToHashSet(StringComparer.Ordinal);
                    var allRules = rules.Concat(CliRules.Config.Where(r => referenced.Contains(r.Id)))
                        .Concat(CliRules.Links.Where(r => referenced.Contains(r.Id)))
                        .Concat(CliRules.Validation.Where(r => referenced.Contains(r.Id))).ToList();
                    return SarifWriter.Write(ctx.ToolVersion, allRules, findings, executionSuccessful: true);
                default:
                    return CliTextFormatter.FormatReport(findings, documents, files, ctx.Color, ctx.Options.Quiet);
            }
        }

        /// <summary>1 when any finding is at or above <paramref name="threshold"/> (null = never).</summary>
        public static int ExitCodeFor(IEnumerable<CliFinding> findings, LintSeverity? threshold) =>
            threshold is { } t && t != LintSeverity.Off && findings.Any(f => f.Severity >= t) ? CliExitCodes.Findings : CliExitCodes.Ok;

        public static string Json(string version, string command, IReadOnlyList<CliFinding> findings, IReadOnlyList<CliDocumentHealth>? documents, int files,
            Action<Utf8JsonWriter>? extra = null)
        {
            using var stream = new MemoryStream();
            using (var w = new Utf8JsonWriter(stream, EngineJson.WriterOptions()))
            {
                w.WriteStartObject();
                w.WriteString("tool", SarifWriter.ToolName);
                w.WriteString("version", version);
                w.WriteNumber("schemaVersion", JsonSchemaVersion);
                w.WriteString("command", command);
                if (documents != null)
                {
                    w.WriteStartArray("documents");
                    foreach (var d in documents.OrderBy(x => x.Path, StringComparer.Ordinal))
                    {
                        w.WriteStartObject();
                        w.WriteString("path", d.Path);
                        w.WriteBoolean("ignored", d.Ignored);
                        w.WriteNumber("diagrams", d.Diagrams);
                        w.WritePropertyName("health");
                        WriteHealth(w, d.Health);
                        if (d.DiagramResults != null)
                        {
                            w.WriteStartArray("diagramResults");
                            foreach (var r in d.DiagramResults)
                            {
                                w.WriteStartObject();
                                w.WriteNumber("index", r.DiagramIndex);
                                w.WriteString("type", r.DiagramType);
                                if (r.Title != null) w.WriteString("title", r.Title); else w.WriteNull("title");
                                w.WriteNumber("line", r.Line);
                                w.WritePropertyName("health");
                                WriteHealth(w, r.Health);
                                w.WriteStartObject("metrics");
                                w.WriteNumber("nodes", r.Metrics.Nodes);
                                w.WriteNumber("edges", r.Metrics.Edges);
                                w.WriteNumber("subgraphs", r.Metrics.Subgraphs);
                                w.WriteNumber("maxDepth", r.Metrics.MaxDepth);
                                w.WriteNumber("components", r.Metrics.Components);
                                w.WriteNumber("cycles", r.Metrics.Cycles);
                                w.WriteNumber("maxFanIn", r.Metrics.MaxFanIn);
                                w.WriteNumber("maxFanOut", r.Metrics.MaxFanOut);
                                w.WriteNumber("estimatedCrossings", r.Metrics.EstimatedCrossings);
                                w.WriteEndObject();
                                w.WriteNumber("issues", r.Issues.Count);
                                w.WriteEndObject();
                            }

                            w.WriteEndArray();
                        }

                        w.WriteEndObject();
                    }

                    w.WriteEndArray();
                }

                w.WriteStartArray("findings");
                foreach (var f in SarifWriter.Order(findings))
                {
                    w.WriteStartObject();
                    w.WriteString("ruleId", f.RuleId);
                    w.WriteString("ruleName", f.RuleName);
                    w.WriteString("severity", CliRules.SeverityWord(f.Severity));
                    w.WriteString("message", f.Message);
                    w.WriteString("path", f.Path);
                    w.WriteNumber("line", f.Line);
                    w.WriteNumber("column", f.Column);
                    if (f.DiagramIndex is { } di) w.WriteNumber("diagramIndex", di); else w.WriteNull("diagramIndex");
                    w.WriteStartArray("elements");
                    foreach (var k in f.ElementKeys) w.WriteStringValue(k);
                    w.WriteEndArray();
                    w.WriteString("fingerprint", f.Fingerprint);
                    w.WriteEndObject();
                }

                w.WriteEndArray();
                extra?.Invoke(w);
                w.WriteStartObject("summary");
                w.WriteNumber("files", files);
                w.WriteNumber("errors", findings.Count(f => f.Severity == LintSeverity.Error));
                w.WriteNumber("warnings", findings.Count(f => f.Severity == LintSeverity.Warn));
                w.WriteNumber("infos", findings.Count(f => f.Severity == LintSeverity.Info));
                var scored = documents?.Where(d => d.Health != null && !d.Ignored).ToList();
                if (scored is { Count: > 0 })
                {
                    w.WriteNumber("minHealth", scored.Min(d => d.Health!.Score));
                    w.WriteNumber("averageHealth", System.Math.Round(scored.Average(d => d.Health!.Score), 1, MidpointRounding.AwayFromZero));
                }

                w.WriteEndObject();
                w.WriteEndObject();
            }

            return EngineJson.NormalizeNewlines(Encoding.UTF8.GetString(stream.ToArray())) + "\n";
        }

        private static void WriteHealth(Utf8JsonWriter w, LintHealth? h)
        {
            if (h == null)
            {
                w.WriteNullValue();
                return;
            }

            w.WriteStartObject();
            w.WriteNumber("score", h.Score);
            w.WriteString("grade", h.Grade.ToString());
            w.WriteNumber("elements", h.ElementCount);
            w.WriteStartArray("categories");
            foreach (var c in h.Categories)
            {
                w.WriteStartObject();
                w.WriteString("category", c.Category.ToString().ToLowerInvariant());
                w.WriteNumber("weight", c.Weight);
                w.WriteNumber("score", c.Score);
                w.WriteEndObject();
            }

            w.WriteEndArray();
            w.WriteEndObject();
        }
    }

    /// <summary>Creates the headless renderer from <c>--renderer</c>/<c>--browser</c> and the environment.</summary>
    public static class CliRendering
    {
        public static string MermaidScriptPath(CliEnvironment env) => Path.Combine(env.BaseDirectory, "assets", "mermaid.min.js");

        /// <summary>Null when rendering is off (<c>--renderer none</c>), no browser is found, or mermaid.min.js is missing.</summary>
        public static HeadlessBrowserRenderer? CreateRenderer(CliCommandContext ctx)
        {
            var o = ctx.Options;
            if (o.Renderer == CliRendererKind.None) return null;
            var env = ctx.Environment;
            var browser = HeadlessBrowserLocator.Locate(o.Browser == null ? null : o.Resolve(o.Browser), o.Renderer, env.Platform, env.GetEnvironmentVariable,
                p => env.FileSystem is PhysicalCliFileSystem ? File.Exists(p) : env.FileSystem.FileExists(p));
            if (browser == null) return null;
            var script = MermaidScriptPath(env);
            if (!env.FileSystem.FileExists(script) && !File.Exists(script))
            {
                ctx.Info("warning: assets/mermaid.min.js is missing next to the CLI; rendering is off.");
                return null;
            }

            ctx.Verbose("Headless browser: " + browser);
            return new HeadlessBrowserRenderer(browser, script, env.ProcessRunner, env.TempDirectory);
        }
    }
}
