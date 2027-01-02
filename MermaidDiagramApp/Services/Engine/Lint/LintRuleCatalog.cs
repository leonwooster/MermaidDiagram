using System;
using System.Collections.Generic;
using System.Linq;

namespace MermaidDiagramApp.Services
{
    /// <summary>Metadata of a workspace link rule (LINK001…LINK008, evaluated by the workspace link graph).</summary>
    public sealed record LintLinkRuleInfo(string Id, string Name, LintSeverity DefaultSeverity, string Description)
    {
        public string HelpAnchor => "docs/USER_GUIDE.md#lint-" + Id.ToLowerInvariant();
    }

    /// <summary>
    /// The 19 built-in lint rules (spec §4.2) in their stable, test-pinned order, plus the LINK rule ids
    /// the config may re-grade.
    /// </summary>
    public static class LintRuleCatalog
    {
        public static IReadOnlyList<ILintRule> All { get; } = new ILintRule[]
        {
            new CyclicDependencyRule(),
            new OrphanNodeRule(),
            new DisconnectedComponentsRule(),
            new DenseSubgraphRule(),
            FanRule.Out(),
            FanRule.In(),
            new CrossingHotspotRule(),
            new ExcessiveNestingRule(),
            new OversizedDiagramRule(),
            new DuplicateLabelRule(),
            new InconsistentIdCasingRule(),
            new UnlabeledEdgeRule(),
            new MissingDirectionRule(),
            new LongLabelRule(),
            new GenericIdRule(),
            new TooManyParticipantsRule(),
            new UnusedParticipantRule(),
            new GodClassRule(),
            new EntityWithoutKeyRule()
        };

        public static IReadOnlyList<LintLinkRuleInfo> LinkRules { get; } = new[]
        {
            new LintLinkRuleInfo("LINK001", "broken-file-link", LintSeverity.Error, "The linked file doesn't exist."),
            new LintLinkRuleInfo("LINK002", "broken-anchor", LintSeverity.Error, "The heading or line the link points at doesn't exist."),
            new LintLinkRuleInfo("LINK003", "broken-diagram-ref", LintSeverity.Error, "The diagram number or diagram id doesn't exist in the target."),
            new LintLinkRuleInfo("LINK004", "blocked-link", LintSeverity.Error, "The link leaves the workspace, uses a blocked scheme or an invalid path."),
            new LintLinkRuleInfo("LINK005", "cyclic-doc-links", LintSeverity.Warn, "Documents link to each other in a cycle."),
            new LintLinkRuleInfo("LINK006", "ambiguous-wiki-link", LintSeverity.Warn, "A [[wiki]] link matches several files."),
            new LintLinkRuleInfo("LINK007", "unsupported-link-target", LintSeverity.Info, "The link target isn't a document MermaidDiagram can open."),
            new LintLinkRuleInfo("LINK008", "orphan-document", LintSeverity.Info, "A document neither links nor is linked (reportOrphanDocuments).")
        };

        /// <summary>Every id a config <c>rules</c> section may name (lint then LINK).</summary>
        public static IReadOnlyList<string> AllConfigurableIds { get; } = All.Select(r => r.Id).Concat(LinkRules.Select(l => l.Id)).ToList();

        public static ILintRule? Find(string? id) => id == null ? null : All.FirstOrDefault(r => string.Equals(r.Id, id, StringComparison.Ordinal));

        public static LintLinkRuleInfo? FindLinkRule(string? id) => id == null ? null : LinkRules.FirstOrDefault(r => string.Equals(r.Id, id, StringComparison.Ordinal));

        public static bool IsKnownId(string? id) => Find(id) != null || FindLinkRule(id) != null;

        /// <summary>Catalog default severity (LINK008 is Info here; the config turns it Off unless reportOrphanDocuments).</summary>
        public static LintSeverity? DefaultSeverityOf(string? id) => Find(id)?.DefaultSeverity ?? FindLinkRule(id)?.DefaultSeverity;

        /// <summary>Name of any catalogued id ("cyclic-dependency", "broken-file-link", "unknown-rule-id"); null when unknown.</summary>
        public static string? NameOf(string? id) =>
            id == LintSuppressions.UnknownRuleId ? LintSuppressions.UnknownRuleName : Find(id)?.Name ?? FindLinkRule(id)?.Name;
    }
}
