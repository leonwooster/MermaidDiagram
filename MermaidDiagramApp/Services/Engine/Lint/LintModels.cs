using System;
using System.Collections.Generic;

namespace MermaidDiagramApp.Services
{
    /// <summary>v2.1 lint severity. <see cref="Off"/> disables a rule.</summary>
    public enum LintSeverity { Off = 0, Info = 1, Warn = 2, Error = 3 }

    /// <summary>Health categories (weights Structure 40, Complexity 30, Readability 30 by default).</summary>
    public enum LintCategory { Structure, Complexity, Readability }

    /// <summary>
    /// A diagram element an issue points at. <see cref="Key"/> is the stable renderer/host key:
    /// <c>n:A</c> node, <c>e:A&gt;B#2</c> edge (occurrence), <c>s:G</c> subgraph, <c>p:</c> participant,
    /// <c>m:A&gt;B#0</c> message, <c>c:</c> class, <c>t:</c> entity, <c>st:</c> state.
    /// </summary>
    public sealed record LintElementRef(string Kind, string Id, string? From = null, string? To = null, int Occurrence = 0)
    {
        public string Key => Kind switch
        {
            "edge" => $"e:{From}>{To}#{Occurrence}",
            "message" => $"m:{From}>{To}#{Occurrence}",
            "subgraph" => "s:" + Id,
            "participant" => "p:" + Id,
            "class" => "c:" + Id,
            "entity" => "t:" + Id,
            "state" => "st:" + Id,
            _ => "n:" + Id
        };

        public static LintElementRef Node(string id) => new("node", id);
        public static LintElementRef Edge(string from, string to, int occurrence = 0) => new("edge", $"{from}>{to}", from, to, occurrence);
        public static LintElementRef Subgraph(string id) => new("subgraph", id);
    }

    /// <summary>One lint finding after configuration (severity, suppressions) was applied.</summary>
    /// <param name="DiagramIndex">1-based diagram index in the document.</param>
    /// <param name="Line">1-based document line.</param>
    /// <param name="Fingerprint">First 16 hex of SHA-256("ruleId|path|sorted element keys"): stable across line moves.</param>
    public sealed record LintIssue(string RuleId, string RuleName, LintCategory Category, LintSeverity Severity, string Message,
        string RelativePath, int DiagramIndex, int Line, int Column,
        IReadOnlyList<LintElementRef> Elements, IReadOnlyList<string> FixIds, string Fingerprint);

    public sealed record LintCategoryScore(LintCategory Category, int Weight, double Deduction, int Score);

    /// <summary>Health score 0..100 and grade A..F.</summary>
    public sealed record LintHealth(int Score, char Grade, IReadOnlyList<LintCategoryScore> Categories, int ElementCount);

    public sealed record LintGraphMetrics(int Nodes, int Edges, int Subgraphs, int MaxDepth, int Components, int Cycles,
        int MaxFanIn, int MaxFanOut, int EstimatedCrossings, bool CrossingsFromLayout);

    /// <summary>Per-diagram result. <see cref="Health"/> is null for types the linter doesn't analyze.</summary>
    public sealed record LintDiagramResult(int DiagramIndex, string DiagramType, string? Title, int Line, IReadOnlyList<LintIssue> Issues,
        LintHealth? Health, LintGraphMetrics Metrics)
    {
        public bool IsAnalyzed => Health != null;
    }

    /// <summary>A <c>.mermaidlint.json</c> problem (CFG001…). Line/Column are 1-based, 0 when unknown.</summary>
    public sealed record LintConfigDiagnostic(string Code, LintSeverity Severity, string Message, string JsonPointer, int Line, int Column, string? Path = null);

    /// <summary>Per-document result. <see cref="Ignored"/> when the config's <c>ignore</c> globs matched.</summary>
    public sealed record LintDocumentResult(string RelativePath, IReadOnlyList<LintDiagramResult> Diagrams, LintHealth? Health,
        IReadOnlyList<LintConfigDiagnostic> ConfigDiagnostics, bool Ignored);

    /// <summary>What a rule reports before configuration is applied.</summary>
    public sealed record LintFinding(string Message, int Line, int Column, IReadOnlyList<LintElementRef> Elements, IReadOnlyList<string>? FixIds = null)
    {
        /// <summary>Cycle issues: member count (the scorer weights bigger cycles more). 0 for other findings.</summary>
        public int CycleMembers { get; init; }
    }
}
