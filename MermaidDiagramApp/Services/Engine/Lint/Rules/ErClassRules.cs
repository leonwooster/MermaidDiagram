using System;
using System.Collections.Generic;
using System.Linq;

namespace MermaidDiagramApp.Services
{
    /// <summary>CLS001 god-class: members &gt; maxClassMembers.</summary>
    public sealed class GodClassRule : LintRuleBase
    {
        public GodClassRule() : base("CLS001", "god-class", LintCategory.Complexity, LintSeverity.Warn,
            "A class has too many members; it probably does too much.", "class") { }

        public override IEnumerable<LintFinding> Analyze(LintContext ctx)
        {
            var max = ctx.Config.Threshold("maxClassMembers", Id);
            foreach (var n in ctx.Nodes)
            {
                if (n.MemberCount <= max || ctx.IsIgnored(n.Id)) continue;
                yield return new LintFinding($"Class '{n.Id}' has {n.MemberCount} members (max {max})", n.Line, Column(ctx, n.Line, n.Id), new[] { ElementFor(ctx, n) });
            }
        }
    }

    /// <summary>ER001 entity-without-key: attributes but no PK.</summary>
    public sealed class EntityWithoutKeyRule : LintRuleBase
    {
        public EntityWithoutKeyRule() : base("ER001", "entity-without-key", LintCategory.Readability, LintSeverity.Info,
            "An entity lists attributes but none is marked PK.", "er") { }

        public override IEnumerable<LintFinding> Analyze(LintContext ctx)
        {
            foreach (var n in ctx.Nodes)
            {
                if (n.MemberCount == 0 || n.HasPrimaryKey || ctx.IsIgnored(n.Id)) continue;
                yield return new LintFinding($"Entity '{n.Id}' has no primary key (PK)", n.Line, Column(ctx, n.Line, n.Id), new[] { ElementFor(ctx, n) });
            }
        }
    }
}
