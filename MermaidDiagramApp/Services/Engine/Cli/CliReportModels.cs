using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using System.Text;

namespace MermaidDiagramApp.Services
{
    /// <summary>
    /// One finding printed by validate / lint / workspace-check, whatever its source (VAL, ARCH/STYLE/…, LINK, CFG).
    /// <see cref="Path"/> is '/'-separated and relative to the working directory when inside it.
    /// </summary>
    public sealed record CliFinding(string RuleId, string RuleName, LintSeverity Severity, string Message, string Path, int Line, int Column,
        int? DiagramIndex, IReadOnlyList<string> ElementKeys, string Fingerprint);

    /// <summary>Rule metadata for SARIF <c>tool.driver.rules</c>.</summary>
    public sealed record CliRuleDescriptor(string Id, string Name, string ShortDescription, string FullDescription, string? HelpUri, LintSeverity DefaultSeverity);

    /// <summary>Per-document health line for text/json output.</summary>
    public sealed record CliDocumentHealth(string Path, LintHealth? Health, bool Ignored, int Diagrams)
    {
        /// <summary>lint: per-diagram results for the JSON report.</summary>
        public IReadOnlyList<LintDiagramResult>? DiagramResults { get; init; }
    }

    /// <summary>Rule ids the CLI reports besides the lint catalog: validation, workspace links, config and suppressions.</summary>
    public static class CliRules
    {
        public const string InformationUri = "https://github.com/leonwooster/MermaidDiagram";
        public const string UserGuideUri = InformationUri + "/blob/main/docs/USER_GUIDE.md";

        public static IReadOnlyList<CliRuleDescriptor> Validation { get; } = new[]
        {
            V("VAL001", "unclosed-fence", "Mermaid fence is never closed", "A ```mermaid fence runs to the end of the document because its closing fence is missing."),
            V("VAL002", "empty-diagram", "Empty diagram", "The diagram has no content."),
            V("VAL003", "unknown-diagram-type", "Unknown diagram type", "The first significant line is not a known Mermaid diagram keyword."),
            V("VAL004", "unclosed-subgraph", "Subgraph without end", "A flowchart subgraph is never closed with 'end'."),
            V("VAL005", "sequence-open-block", "Unclosed sequence block", "A loop/alt/opt/par/critical/break/rect block is never closed with 'end'."),
            V("VAL006", "class-open-block", "Unclosed class block", "A class or namespace body is never closed with '}'."),
            V("VAL007", "state-parse-problem", "State diagram problem", "The state diagram has an unclosed composite, a stray token or nesting beyond the limit."),
            V("VAL008", "invalid-front-matter", "Invalid front matter", "The --- front matter block is not valid YAML or is never closed."),
            V("VAL009", "walkthrough-directive", "Walkthrough directive problem", "A %% @step / walkthrough directive could not be understood."),
            V("VAL010", "invalid-diagram-id", "Invalid diagram id", "A %% @id or front matter id must match ^[A-Za-z][A-Za-z0-9._-]{0,63}$."),
            V("VAL011", "duplicate-diagram-id", "Duplicate diagram id", "Two diagrams of the same document use the same id."),
            V("VAL012", "mermaid-parse-error", "Mermaid parse error", "mermaid.parse rejected the diagram (needs --renderer)."),
        };

        public static IReadOnlyList<CliRuleDescriptor> Links { get; } = WorkspaceLinkRules.All
            .Select(id => new CliRuleDescriptor(id, WorkspaceLinkRules.Name(id), WorkspaceLinkRules.Description(id).TrimEnd('.'),
                WorkspaceLinkRules.Description(id), UserGuideUri + "#link-" + id.ToLowerInvariant(), WorkspaceLinkRules.DefaultSeverity(id)))
            .ToList();

        public static IReadOnlyList<CliRuleDescriptor> Config { get; } = new[]
        {
            C(LintConfigSchema.NewerVersion, "config-newer-version", "Config written by a newer version", LintSeverity.Error),
            C(LintConfigSchema.InvalidJson, "config-invalid-json", "Config is not valid JSON, not an object or too large", LintSeverity.Error),
            C(LintConfigSchema.UnknownRule, "config-unknown-rule", "Unknown rule id in config", LintSeverity.Error),
            C(LintConfigSchema.WrongType, "config-wrong-type", "Config value has the wrong type or value", LintSeverity.Error),
            C(LintConfigSchema.OutOfRange, "config-out-of-range", "Config number out of range", LintSeverity.Error),
            C(LintConfigSchema.UnknownKey, "config-unknown-key", "Unknown key in config", LintSeverity.Warn),
            C(LintConfigSchema.InvalidGlob, "config-invalid-glob", "Invalid glob in config", LintSeverity.Error),
            C("CFG008", "config-unknown-preset", "Unknown preset in config", LintSeverity.Error),
            new CliRuleDescriptor("LINT000", "unknown-suppression", "Unknown rule id in a suppression", "A mermaidlint-disable comment names an unknown rule id.", UserGuideUri + "#lint-suppressions", LintSeverity.Info),
        };

        private static CliRuleDescriptor C(string id, string name, string text, LintSeverity severity) =>
            new(id, name, text, text + " (.mermaidlint.json; defaults are used while the config has errors).", UserGuideUri + "#mermaidlint-json", severity);

        private static CliRuleDescriptor V(string id, string name, string shortText, string full) =>
            new(id, name, shortText, full, UserGuideUri + "#validate-" + id.ToLowerInvariant(), LintSeverity.Error);


        /// <summary>Lint catalog rules as descriptors (help anchors made absolute).</summary>
        public static IReadOnlyList<CliRuleDescriptor> LintRules() =>
            LintRuleCatalog.All.Select(r => new CliRuleDescriptor(r.Id, r.Name, r.Name, r.Description, ToHelpUri(r.HelpAnchor), r.DefaultSeverity)).ToList();

        public static string? ToHelpUri(string? anchor)
        {
            if (string.IsNullOrWhiteSpace(anchor)) return null;
            if (anchor.StartsWith("https://", StringComparison.OrdinalIgnoreCase)) return anchor;
            return InformationUri + "/blob/main/" + anchor.TrimStart('/');
        }

        public static string NameOf(string ruleId) =>
            Validation.Concat(Links).Concat(Config).FirstOrDefault(r => r.Id == ruleId)?.Name
            ?? LintRuleCatalog.All.FirstOrDefault(r => r.Id == ruleId)?.Name
            ?? ruleId.ToLowerInvariant();

        /// <summary>First 16 hex of SHA-256 over the joined parts (stable finding identity).</summary>
        public static string Fingerprint(params string[] parts)
        {
            var bytes = SHA256.HashData(Encoding.UTF8.GetBytes(string.Join("|", parts)));
            return Convert.ToHexString(bytes).ToLowerInvariant().Substring(0, 16);
        }

        public static string SeverityWord(LintSeverity s) => s switch
        {
            LintSeverity.Error => "error",
            LintSeverity.Warn => "warning",
            LintSeverity.Info => "info",
            _ => "off"
        };

        /// <summary>Parses error|warn|info|never; never → null (nothing fails).</summary>
        public static bool TryParseFailOn(string? value, out LintSeverity? threshold)
        {
            switch ((value ?? string.Empty).Trim().ToLowerInvariant())
            {
                case "error": threshold = LintSeverity.Error; return true;
                case "warn": case "warning": threshold = LintSeverity.Warn; return true;
                case "info": threshold = LintSeverity.Info; return true;
                case "never": case "off": threshold = null; return true;
                default: threshold = LintSeverity.Error; return false;
            }
        }
    }
}
