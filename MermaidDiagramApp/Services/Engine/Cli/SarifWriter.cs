using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;

namespace MermaidDiagramApp.Services
{
    /// <summary>
    /// SARIF 2.1.0 output for GitHub code scanning (<c>github/codeql-action/upload-sarif</c>) and Bitbucket Code
    /// Insights. The <c>$schema</c> URI is a plain string and is never fetched. Property order is fixed and URIs are
    /// '/'-relative with <c>uriBaseId</c> <c>%SRCROOT%</c>, so the same findings give byte-identical output.
    /// </summary>
    public static class SarifWriter
    {
        public const string SchemaUri = "https://json.schemastore.org/sarif-2.1.0.json";
        public const string SarifVersion = "2.1.0";
        public const string FingerprintKey = "mddLint/v1";
        public const string SourceRootId = "%SRCROOT%";
        public const string ToolName = "mermaid-diagram-cli";

        /// <summary>SARIF level: error, warning, note (info) or none.</summary>
        public static string Level(LintSeverity severity) => severity switch
        {
            LintSeverity.Error => "error",
            LintSeverity.Warn => "warning",
            LintSeverity.Info => "note",
            _ => "none"
        };

        /// <param name="rules">Every rule that may appear (only those referenced or all: the driver lists them all).</param>
        public static string Write(string toolVersion, IReadOnlyList<CliRuleDescriptor> rules, IReadOnlyList<CliFinding> findings, bool executionSuccessful)
        {
            var orderedRules = rules.GroupBy(r => r.Id, StringComparer.Ordinal).Select(g => g.First()).OrderBy(r => r.Id, StringComparer.Ordinal).ToList();
            var ruleIndex = orderedRules.Select((r, i) => (r.Id, i)).ToDictionary(x => x.Id, x => x.i, StringComparer.Ordinal);

            using var stream = new MemoryStream();
            using (var w = new Utf8JsonWriter(stream, EngineJson.WriterOptions()))
            {
                w.WriteStartObject();
                w.WriteString("$schema", SchemaUri);
                w.WriteString("version", SarifVersion);
                w.WriteStartArray("runs");
                w.WriteStartObject();

                w.WriteStartObject("tool");
                w.WriteStartObject("driver");
                w.WriteString("name", ToolName);
                w.WriteString("semanticVersion", toolVersion);
                w.WriteString("informationUri", CliRules.InformationUri);
                w.WriteStartArray("rules");
                foreach (var rule in orderedRules)
                {
                    w.WriteStartObject();
                    w.WriteString("id", rule.Id);
                    w.WriteString("name", rule.Name);
                    w.WriteStartObject("shortDescription");
                    w.WriteString("text", rule.ShortDescription);
                    w.WriteEndObject();
                    w.WriteStartObject("fullDescription");
                    w.WriteString("text", rule.FullDescription);
                    w.WriteEndObject();
                    if (!string.IsNullOrEmpty(rule.HelpUri)) w.WriteString("helpUri", rule.HelpUri);
                    w.WriteStartObject("defaultConfiguration");
                    w.WriteString("level", Level(rule.DefaultSeverity));
                    w.WriteBoolean("enabled", rule.DefaultSeverity != LintSeverity.Off);
                    w.WriteEndObject();
                    w.WriteEndObject();
                }

                w.WriteEndArray();
                w.WriteEndObject();
                w.WriteEndObject();

                w.WriteStartArray("invocations");
                w.WriteStartObject();
                w.WriteBoolean("executionSuccessful", executionSuccessful);
                w.WriteEndObject();
                w.WriteEndArray();

                w.WriteStartArray("results");
                foreach (var f in Order(findings))
                {
                    w.WriteStartObject();
                    w.WriteString("ruleId", f.RuleId);
                    if (ruleIndex.TryGetValue(f.RuleId, out var index)) w.WriteNumber("ruleIndex", index);
                    w.WriteString("level", Level(f.Severity));
                    w.WriteStartObject("message");
                    w.WriteString("text", f.Message);
                    w.WriteEndObject();
                    w.WriteStartArray("locations");
                    w.WriteStartObject();
                    w.WriteStartObject("physicalLocation");
                    w.WriteStartObject("artifactLocation");
                    w.WriteString("uri", ToUri(f.Path));
                    w.WriteString("uriBaseId", SourceRootId);
                    w.WriteEndObject();
                    w.WriteStartObject("region");
                    w.WriteNumber("startLine", System.Math.Max(1, f.Line));
                    w.WriteNumber("startColumn", System.Math.Max(1, f.Column));
                    w.WriteEndObject();
                    w.WriteEndObject();
                    w.WriteEndObject();
                    w.WriteEndArray();
                    w.WriteStartObject("partialFingerprints");
                    w.WriteString(FingerprintKey, f.Fingerprint);
                    w.WriteEndObject();
                    w.WriteStartObject("properties");
                    if (f.DiagramIndex is { } di) w.WriteNumber("diagramIndex", di);
                    w.WriteStartArray("elements");
                    foreach (var key in f.ElementKeys) w.WriteStringValue(key);
                    w.WriteEndArray();
                    w.WriteEndObject();
                    w.WriteEndObject();
                }

                w.WriteEndArray();
                w.WriteEndObject();
                w.WriteEndArray();
                w.WriteEndObject();
            }

            return EngineJson.NormalizeNewlines(Encoding.UTF8.GetString(stream.ToArray())) + "\n";
        }

        /// <summary>Percent-encodes spaces and the like, keeps '/' (SARIF artifact URIs are URI references).</summary>
        public static string ToUri(string path)
        {
            var p = (path ?? string.Empty).Replace('\\', '/');
            var parts = p.Split('/');
            return string.Join("/", parts.Select((s, i) => i == 0 && s.EndsWith(":", StringComparison.Ordinal) ? s : Uri.EscapeDataString(s)));
        }

        /// <summary>Deterministic order: path, line, column, rule id, message.</summary>
        public static IEnumerable<CliFinding> Order(IEnumerable<CliFinding> findings) =>
            findings.OrderBy(f => f.Path, StringComparer.Ordinal).ThenBy(f => f.Line).ThenBy(f => f.Column)
                .ThenBy(f => f.RuleId, StringComparer.Ordinal).ThenBy(f => f.Message, StringComparer.Ordinal);
    }
}
