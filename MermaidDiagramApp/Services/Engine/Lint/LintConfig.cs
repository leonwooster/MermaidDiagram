using System;
using System.Collections.Generic;
using System.Linq;

namespace MermaidDiagramApp.Services
{
    /// <summary>Built-in <c>.mermaidlint.json</c> presets (<c>extends</c>).</summary>
    public enum LintPreset { Recommended, Strict, None }

    /// <summary>A configured rule: severity (null keeps the preset/default) and options (numbers, strings, booleans).</summary>
    public sealed record LintRuleSetting(LintSeverity? Severity, IReadOnlyDictionary<string, object> Options);

    /// <summary>
    /// The configuration the engine runs with: a preset plus the overrides of a <c>.mermaidlint.json</c>.
    /// Immutable; build with <see cref="ForPreset"/> and <c>with</c>, or through <see cref="LintConfigLoader"/>.
    /// </summary>
    public sealed record LintEffectiveConfig
    {
        public static IReadOnlyList<string> SupportedDiagramTypes { get; } = new[] { "flowchart", "sequence", "class", "er", "state" };

        /// <summary>Default thresholds of the recommended preset (§4.5).</summary>
        public static IReadOnlyDictionary<string, int> DefaultThresholds { get; } = new Dictionary<string, int>(StringComparer.Ordinal)
        {
            ["maxNodesPerSubgraph"] = 12,
            ["maxFanIn"] = 6,
            ["maxFanOut"] = 6,
            ["maxCrossings"] = 8,
            ["maxNesting"] = 3,
            ["maxLabelLength"] = 60,
            ["maxNodes"] = 60,
            ["maxEdges"] = 120,
            ["maxParticipants"] = 10,
            ["maxClassMembers"] = 15
        };

        /// <summary>Canonical threshold key order (generator, schema).</summary>
        public static IReadOnlyList<string> ThresholdKeys { get; } = DefaultThresholds.Keys.ToList();

        public static IReadOnlyList<string> IdCasingValues { get; } = new[] { "auto", "camel", "pascal", "snake", "kebab" };
        public static IReadOnlyList<string> EdgeLabelModes { get; } = new[] { "decisions", "all", "off" };
        public static IReadOnlyList<string> DirectionValues { get; } = new[] { "TD", "TB", "BT", "RL", "LR" };

        /// <summary>The recommended preset, no file.</summary>
        public static LintEffectiveConfig Default { get; } = ForPreset(LintPreset.Recommended);

        public LintPreset Preset { get; init; } = LintPreset.Recommended;
        public IReadOnlyList<string> DiagramTypes { get; init; } = SupportedDiagramTypes;
        public IReadOnlyDictionary<string, LintRuleSetting> Rules { get; init; } = new Dictionary<string, LintRuleSetting>(StringComparer.Ordinal);
        public IReadOnlyDictionary<string, int> Thresholds { get; init; } = DefaultThresholds;
        public string IdCasing { get; init; } = "auto";
        public string RequireEdgeLabels { get; init; } = "decisions";
        /// <summary>Direction the <c>add-direction</c> fix appends (TD by default).</summary>
        public string DefaultDirection { get; init; } = "TD";
        public IReadOnlyList<string> Ignore { get; init; } = Array.Empty<string>();
        public IReadOnlyList<string> IgnoreElements { get; init; } = Array.Empty<string>();
        public int WeightStructure { get; init; } = 40;
        public int WeightComplexity { get; init; } = 30;
        public int WeightReadability { get; init; } = 30;
        /// <summary>Health threshold (0 = off) used by <c>--min-score</c> when the CLI option is absent.</summary>
        public int MinScore { get; init; }
        /// <summary>Lowest severity that fails a CI run; null means never.</summary>
        public LintSeverity? FailOn { get; init; } = LintSeverity.Error;
        /// <summary>LINK008 orphan documents (off by default).</summary>
        public bool ReportOrphanDocuments { get; init; }
        /// <summary>The file this came from (null for a preset).</summary>
        public string? SourcePath { get; init; }
        /// <summary>Loader diagnostics (warnings when applied; errors when defaults were used instead).</summary>
        public IReadOnlyList<LintConfigDiagnostic> Diagnostics { get; init; } = Array.Empty<LintConfigDiagnostic>();

        public bool HasErrors => Diagnostics.Any(d => d.Severity == LintSeverity.Error);

        public static LintEffectiveConfig ForPreset(LintPreset preset)
        {
            var thresholds = preset == LintPreset.Strict
                ? DefaultThresholds.ToDictionary(p => p.Key, p => System.Math.Max(1, (int)System.Math.Round(p.Value * 0.75, MidpointRounding.AwayFromZero)), StringComparer.Ordinal)
                : new Dictionary<string, int>(DefaultThresholds, StringComparer.Ordinal);
            return new LintEffectiveConfig { Preset = preset, Thresholds = thresholds };
        }

        /// <summary>Preset severity before file overrides (null = the rule default).</summary>
        public static LintSeverity? PresetSeverity(LintPreset preset, string ruleId)
        {
            switch (preset)
            {
                case LintPreset.None:
                    return LintSeverity.Off;
                case LintPreset.Strict:
                    if (ruleId is "ARCH001" or "ARCH002" or "LINK001" or "LINK002" or "LINK003" or "LINK004") return LintSeverity.Error;
                    if (ruleId is "ARCH004" or "ARCH005" or "ARCH006" or "ARCH007" or "ARCH008") return LintSeverity.Warn;
                    if (ruleId is "STYLE001" or "STYLE002" or "STYLE003" or "STYLE004" or "STYLE005") return LintSeverity.Warn;
                    return null;
                default:
                    return null;
            }
        }

        /// <summary>
        /// Effective severity of <paramref name="ruleId"/> (lint rules and LINK001…LINK008): file setting, else preset,
        /// else <paramref name="defaultSeverity"/>. LINK008 is Info when <see cref="ReportOrphanDocuments"/> is set and Off otherwise, unless configured.
        /// </summary>
        public LintSeverity SeverityFor(string ruleId, LintSeverity defaultSeverity)
        {
            if (Rules.TryGetValue(ruleId, out var setting) && setting.Severity.HasValue) return setting.Severity.Value;
            if (ruleId == "LINK008")
            {
                if (!ReportOrphanDocuments) return LintSeverity.Off;
                return Preset == LintPreset.None ? LintSeverity.Off : LintSeverity.Info;
            }

            return PresetSeverity(Preset, ruleId) ?? defaultSeverity;
        }

        /// <summary>Severity of a catalogued id (lint or LINK); Off for unknown ids.</summary>
        public LintSeverity SeverityFor(string ruleId) => SeverityFor(ruleId, LintRuleCatalog.DefaultSeverityOf(ruleId) ?? LintSeverity.Off);

        public LintSeverity SeverityFor(ILintRule rule) => SeverityFor(rule.Id, rule.DefaultSeverity);

        public bool IsEnabled(string ruleId) => SeverityFor(ruleId) != LintSeverity.Off;

        /// <summary>A threshold: the rule's <c>options</c> value when numeric, else <see cref="Thresholds"/>, else the default.</summary>
        public int Threshold(string key, string? ruleId = null)
        {
            if (ruleId != null && Rules.TryGetValue(ruleId, out var setting) && setting.Options.TryGetValue(key, out var raw))
            {
                switch (raw)
                {
                    case int i: return i;
                    case long l: return (int)l;
                    case double d: return (int)d;
                }
            }

            if (Thresholds.TryGetValue(key, out var value)) return value;
            return DefaultThresholds.TryGetValue(key, out var def) ? def : 0;
        }

        public bool OptionBool(string ruleId, string key, bool defaultValue) =>
            Rules.TryGetValue(ruleId, out var s) && s.Options.TryGetValue(key, out var v) && v is bool b ? b : defaultValue;

        public string? OptionString(string ruleId, string key, string? defaultValue = null) =>
            Rules.TryGetValue(ruleId, out var s) && s.Options.TryGetValue(key, out var v) && v is string str ? str : defaultValue;

        public bool AnalyzesType(string? diagramType) =>
            diagramType != null && DiagramTypes.Contains(diagramType, StringComparer.Ordinal) && SupportedDiagramTypes.Contains(diagramType, StringComparer.Ordinal);

        /// <summary>True when an <c>ignore</c> glob matches the workspace-relative path.</summary>
        public bool IsIgnored(string? relativePath) => Ignore.Count > 0 && new PathGlobSet(Ignore).IsMatch(relativePath);

        /// <summary>True for ids listed in <c>ignoreElements</c> (exact, case-sensitive).</summary>
        public bool IsIgnoredElement(string? id) => id != null && IgnoreElements.Contains(id, StringComparer.Ordinal);

        /// <summary>Category weights normalized to 100 (Structure, Complexity, Readability); defaults when all are 0.</summary>
        public (double Structure, double Complexity, double Readability) NormalizedWeights()
        {
            double s = System.Math.Max(0, WeightStructure), c = System.Math.Max(0, WeightComplexity), r = System.Math.Max(0, WeightReadability);
            var sum = s + c + r;
            if (sum <= 0) return (40, 30, 30);
            return (s * 100 / sum, c * 100 / sum, r * 100 / sum);
        }

        public static string SeverityText(LintSeverity severity) => severity switch
        {
            LintSeverity.Error => "error",
            LintSeverity.Warn => "warn",
            LintSeverity.Info => "info",
            _ => "off"
        };

        public static bool TryParseSeverity(string? text, out LintSeverity severity)
        {
            switch (text?.Trim().ToLowerInvariant())
            {
                case "off": severity = LintSeverity.Off; return true;
                case "info": severity = LintSeverity.Info; return true;
                case "warn": case "warning": severity = LintSeverity.Warn; return true;
                case "error": severity = LintSeverity.Error; return true;
                default: severity = LintSeverity.Off; return false;
            }
        }

        public static string PresetName(LintPreset preset) => preset switch
        {
            LintPreset.Strict => "strict",
            LintPreset.None => "none",
            _ => "recommended"
        };
    }
}
