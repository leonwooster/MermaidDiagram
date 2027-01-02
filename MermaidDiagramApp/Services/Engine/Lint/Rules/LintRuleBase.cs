using System;
using System.Collections.Generic;

namespace MermaidDiagramApp.Services
{
    /// <summary>Shared metadata plumbing for the built-in rules.</summary>
    public abstract class LintRuleBase : ILintRule
    {
        protected LintRuleBase(string id, string name, LintCategory category, LintSeverity defaultSeverity, string description, params string[] types)
        {
            Id = id;
            Name = name;
            Category = category;
            DefaultSeverity = defaultSeverity;
            Description = description;
            DiagramTypes = types;
        }

        public string Id { get; }
        public string Name { get; }
        public LintCategory Category { get; }
        public LintSeverity DefaultSeverity { get; }
        public IReadOnlyCollection<string> DiagramTypes { get; }
        public string Description { get; }
        public string HelpAnchor => "docs/USER_GUIDE.md#lint-" + Id.ToLowerInvariant();

        public abstract IEnumerable<LintFinding> Analyze(LintContext context);

        protected static LintElementRef ElementFor(LintContext ctx, LintNode node) => node.Kind switch
        {
            "participant" => new LintElementRef("participant", node.Id),
            "class" => new LintElementRef("class", node.Id),
            "entity" => new LintElementRef("entity", node.Id),
            "state" => new LintElementRef("state", node.Id),
            _ => LintElementRef.Node(node.Id)
        };

        protected static LintElementRef EdgeRef(LintContext ctx, LintEdge e) =>
            ctx.DiagramType == "sequence" ? new LintElementRef("message", $"{e.From}>{e.To}", e.From, e.To, e.Occurrence) : LintElementRef.Edge(e.From, e.To, e.Occurrence);

        protected static int Column(LintContext ctx, int line, string? token)
        {
            if (line < 1 || line > ctx.Lines.Length) return 1;
            var text = ctx.Lines[line - 1] ?? string.Empty;
            if (!string.IsNullOrEmpty(token))
            {
                var i = text.IndexOf(token, StringComparison.Ordinal);
                if (i >= 0) return i + 1;
            }

            var lead = 0;
            while (lead < text.Length && char.IsWhiteSpace(text[lead])) lead++;
            return lead + 1;
        }
    }
}
