using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using MermaidDiagramApp.Models;

namespace MermaidDiagramApp.Services
{
    /// <summary>
    /// Recognises PlantUML text (spec §7.4): <c>@startuml … @enduml</c> blocks (several blocks → pages), or bare text
    /// without a start tag when it clearly looks like PlantUML (and not like Mermaid), and classifies each page as
    /// sequence, class, activity, use case, component, state or ER. Deterministic; never throws.
    /// </summary>
    internal static class PlantUmlDetector
    {
        private static readonly RegexOptions I = RegexOptions.IgnoreCase;

        private static readonly string[] MermaidHeaders =
        {
            "graph", "flowchart", "flowchart-elk", "sequencediagram", "classdiagram", "classdiagram-v2", "statediagram",
            "statediagram-v2", "erdiagram", "gantt", "pie", "mindmap", "journey", "gitgraph", "timeline", "quadrantchart",
            "requirementdiagram", "c4context", "c4container", "c4component", "c4dynamic", "c4deployment", "sankey-beta",
            "sankey", "xychart-beta", "xychart", "block-beta", "block", "architecture-beta", "packet-beta", "packet", "kanban",
            "radar-beta", "treemap-beta", "zenuml", "---", "%%"
        };

        // Activity (new syntax)
        private static readonly Regex ActivityStrong = PlantUmlLexer.Create(
            @"^(?:start|stop|kill|detach|endif|endwhile|end\s+fork|end\s+merge|fork(?:\s+again)?|repeat(?:\s+while\b.*)?|endswitch|split(?:\s+again)?|end\s+split)$|^(?:if|while|switch|elseif)\s*\(|^repeat\s+while\s*\(|^partition\s+|^\|[^|]*\|[^|]*$|^:[^:].*[;|<>/\]}]$", I);

        private static readonly Regex ActivityAction = PlantUmlLexer.Create(@"^:(?![^:]*:\s*(?:as\b|$))");

        // State
        private static readonly Regex StateStrong = PlantUmlLexer.Create(@"\[\*\]|^state\s+|<<(?:choice|fork|join|start|end)>>", I);

        // ER
        private static readonly Regex ErStrong = PlantUmlLexer.Create(
            @"^entity\s+.*\{\s*$|(?:\|o|\|\||\}o|\}\|)[-.]+(?:o\||\|\||o\{|\|\{)", I);

        // Class
        private static readonly Regex ClassStrong = PlantUmlLexer.Create(
            @"^(?:abstract\s+class|abstract|class|interface|enum|annotation|protocol|struct|exception|metaclass|stereotype)\s+[""\w]|<\|[-.]+|[-.]+\|>|\*--|--\*|(?<![|}])o--|--o(?![|{])", I);

        // Use case
        private static readonly Regex UseCaseStrong = PlantUmlLexer.Create(
            @"^usecase\s+|^\([^()*]+\)|[-.]>?\s*\([^()*]+\)\s*(?::.*)?$|^:[^:;]+:(?:\s+as\s+\w+)?\s*$|^rectangle\s+.*\{\s*$", I);

        // Component / deployment
        private static readonly Regex ComponentStrong = PlantUmlLexer.Create(
            @"^\[[^\]]+\]|^(?:component|node|cloud|artifact|frame|folder|port|portin|portout|storage|card|agent|stack|file|hexagon)\s+|[-.]>?\s*\[[^\]]+\]", I);

        // Sequence
        private static readonly Regex SequenceStrong = PlantUmlLexer.Create(
            @"^(?:participant|boundary|control|collections|queue)\s+|^(?:activate|deactivate|autonumber|return|destroy)\b|^(?:alt|loop|opt|par|group|critical|break)\b|^==.*==$|^\.\.\.|^\|\|\|$|^(?:ref\s+over|[hr]?note\s+over)\b", I);

        private static readonly Regex SequenceMessage = PlantUmlLexer.Create(
            @"^(?:""[^""]+""|[\w.]+)\s*<?-{1,2}(?:\[[^\]]*\])?(?:>>?|\\\\?|//?|x|o)?\s*(?:""[^""]+""|[\w.]+)\s*(?:\+\+|--|\*\*|!!)?\s*:", I);

        private static readonly Regex SequenceWeak = PlantUmlLexer.Create(@"^(?:actor|entity|database)\s+", I);

        private static readonly Regex GenericPlantUml = PlantUmlLexer.Create(
            @"^(?:skinparam|!include|!define|!procedure|!theme|left\s+to\s+right\s+direction|hide\s+empty|@startuml)\b", I);

        /// <summary>Detects PlantUML in <paramref name="text"/>: pages, kinds and names. Never throws.</summary>
        public static PlantUmlDetectResult Detect(string? text)
        {
            try
            {
                if (string.IsNullOrWhiteSpace(text)) return PlantUmlDetectResult.None;
                if (text.Length > PlantUmlLexer.MaxInputChars) text = text.Substring(0, PlantUmlLexer.MaxInputChars);
                var blocks = PlantUmlLexer.SplitBlocks(text);
                if (blocks.Count == 0) return PlantUmlDetectResult.None;
                var hasTag = blocks[0].StartTag.Length > 0;
                var kinds = new List<PlantUmlDiagramKind>();
                foreach (var block in blocks)
                {
                    kinds.Add(block.StartTag.Length == 0 || block.StartTag == "uml" ? DetectKind(PlantUmlLexer.Tokenize(block)) : PlantUmlDiagramKind.Unknown);
                }
                if (!hasTag && !LooksLikeBarePlantUml(blocks[0], kinds[0])) return PlantUmlDetectResult.None;
                return new PlantUmlDetectResult(true, kinds[0], blocks.Count, kinds, blocks.Select(b => b.Name).ToList(), hasTag);
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                return PlantUmlDetectResult.None;
            }
        }

        /// <summary>True when <paramref name="text"/> is PlantUML (tagged, or bare and unambiguous).</summary>
        public static bool IsPlantUml(string? text) => Detect(text).IsPlantUml;

        /// <summary>The diagram kind of a page's significant lines (see <see cref="PlantUmlLexer.Tokenize"/>).</summary>
        public static PlantUmlDiagramKind DetectKind(IReadOnlyList<PlantUmlLine> lines)
        {
            var scores = Score(lines);
            return Decide(scores);
        }

        private sealed class Scores
        {
            public int Activity, State, Er, Class, UseCase, Component, Sequence, SequenceWeak, Generic, LegacyActivity;
        }

        private static Scores Score(IReadOnlyList<PlantUmlLine> lines)
        {
            var s = new Scores();
            var count = 0;
            foreach (var line in lines)
            {
                if (++count > PlantUmlLexer.MaxStatements) break;
                var t = line.Text;
                try
                {
                    if (t.Contains("(*)", StringComparison.Ordinal)) s.LegacyActivity++;
                    if (ActivityStrong.IsMatch(t) || ActivityAction.IsMatch(t)) s.Activity++;
                    if (StateStrong.IsMatch(t)) s.State++;
                    if (ErStrong.IsMatch(t)) s.Er++;
                    if (ClassStrong.IsMatch(t)) s.Class++;
                    if (UseCaseStrong.IsMatch(t)) s.UseCase++;
                    if (ComponentStrong.IsMatch(t)) s.Component++;
                    if (SequenceStrong.IsMatch(t) || SequenceMessage.IsMatch(t)) s.Sequence++;
                    if (SequenceWeak.IsMatch(t)) s.SequenceWeak++;
                    if (GenericPlantUml.IsMatch(t)) s.Generic++;
                }
                catch (RegexMatchTimeoutException)
                {
                    // a pathological line doesn't count
                }
            }
            return s;
        }

        private static PlantUmlDiagramKind Decide(Scores s)
        {
            if (s.Activity > 0 && s.State == 0) return PlantUmlDiagramKind.Activity;
            if (s.State > 0) return PlantUmlDiagramKind.State;
            if (s.Er > 0) return PlantUmlDiagramKind.Er;
            if (s.Class > 0 && s.Class >= s.Sequence) return PlantUmlDiagramKind.Class;
            if (s.UseCase > 0 && s.UseCase >= s.Sequence) return PlantUmlDiagramKind.UseCase;
            if (s.Component > 0 && s.Component >= s.Sequence) return PlantUmlDiagramKind.Component;
            if (s.Sequence > 0 || s.SequenceWeak > 0) return PlantUmlDiagramKind.Sequence;
            if (s.Class > 0) return PlantUmlDiagramKind.Class;
            return PlantUmlDiagramKind.Unknown;
        }

        /// <summary>
        /// True when the first non-blank line of <paramref name="block"/> is a Mermaid header (<c>sequenceDiagram</c>,
        /// <c>graph</c>, …), a <c>%%</c> directive, a Markdown fence or a Markdown heading: such text is not PlantUML.
        /// </summary>
        internal static bool StartsLikeMermaid(PlantUmlBlock block)
        {
            var first = block.Lines.Select(l => (l ?? string.Empty).Trim()).FirstOrDefault(l => l.Length > 0);
            if (first == null) return false;
            var word = first.Split(new[] { ' ', '\t', ';', '{', ':' }, 2)[0].ToLowerInvariant();
            return MermaidHeaders.Contains(word, StringComparer.Ordinal) || first.StartsWith("%%", StringComparison.Ordinal)
                || first.StartsWith("```", StringComparison.Ordinal) || first.StartsWith("#", StringComparison.Ordinal);
        }

        /// <summary>
        /// Bare text (no <c>@startuml</c>) counts as PlantUML only when its first line isn't a Mermaid keyword, a kind
        /// was recognised, and there are at least two PlantUML signals.
        /// </summary>
        private static bool LooksLikeBarePlantUml(PlantUmlBlock block, PlantUmlDiagramKind kind)
        {
            if (block.Lines.All(l => string.IsNullOrWhiteSpace(l)) || StartsLikeMermaid(block)) return false;
            if (kind == PlantUmlDiagramKind.Unknown) return false;
            var lines = PlantUmlLexer.Tokenize(block);
            var s = Score(lines);
            var signals = kind switch
            {
                PlantUmlDiagramKind.Activity => s.Activity,
                PlantUmlDiagramKind.State => s.State,
                PlantUmlDiagramKind.Er => s.Er,
                PlantUmlDiagramKind.Class => s.Class,
                PlantUmlDiagramKind.UseCase => s.UseCase,
                PlantUmlDiagramKind.Component => s.Component,
                PlantUmlDiagramKind.Sequence => s.Sequence,
                _ => 0
            };
            var generic = 0;
            foreach (var raw in block.Lines.Take(PlantUmlLexer.MaxStatements))
            {
                try
                {
                    if (GenericPlantUml.IsMatch((raw ?? string.Empty).Trim())) generic++;
                }
                catch (RegexMatchTimeoutException)
                {
                }
            }
            return signals + generic >= 2;
        }
    }
}
