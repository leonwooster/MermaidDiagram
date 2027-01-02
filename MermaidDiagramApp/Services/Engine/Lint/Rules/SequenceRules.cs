using System;
using System.Collections.Generic;
using System.Linq;

namespace MermaidDiagramApp.Services
{
    /// <summary>SEQ001 too-many-participants.</summary>
    public sealed class TooManyParticipantsRule : LintRuleBase
    {
        public TooManyParticipantsRule() : base("SEQ001", "too-many-participants", LintCategory.Complexity, LintSeverity.Warn,
            "The sequence diagram has too many participants to fit side by side.", "sequence") { }

        public override IEnumerable<LintFinding> Analyze(LintContext ctx)
        {
            var max = ctx.Config.Threshold("maxParticipants", Id);
            var count = ctx.Nodes.Count;
            if (count <= max) yield break;
            var line = ctx.HeaderLine > 0 ? ctx.HeaderLine : ctx.Block.ContentStartLine;
            yield return new LintFinding($"{count} participants (max {max})", line, Column(ctx, line, null), Array.Empty<LintElementRef>());
        }
    }

    /// <summary>SEQ002 unused-participant: declared but never in a message or note.</summary>
    public sealed class UnusedParticipantRule : LintRuleBase
    {
        public UnusedParticipantRule() : base("SEQ002", "unused-participant", LintCategory.Structure, LintSeverity.Warn,
            "A declared participant never sends or receives a message.", "sequence") { }

        public override IEnumerable<LintFinding> Analyze(LintContext ctx)
        {
            foreach (var p in ctx.DeclaredParticipants.OrderBy(p => p.Value))
            {
                if (ctx.UsedParticipants.Contains(p.Key) || ctx.IsIgnored(p.Key)) continue;
                yield return new LintFinding($"Participant '{p.Key}' is declared but never used", p.Value, Column(ctx, p.Value, p.Key),
                    new[] { new LintElementRef("participant", p.Key) }, new[] { LintAutoFixService.RemoveOrphans });
            }
        }
    }
}
