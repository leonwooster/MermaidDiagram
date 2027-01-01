using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace MermaidDiagramApp.Services
{
    /// <summary>
    /// Deterministic rule-based "Generate" for the Offline provider (spec §3.3). A description is split
    /// into steps on <c>then</c>, <c>-&gt;</c>, <c>→</c>, <c>,</c>, <c>;</c> and new lines:
    /// <list type="bullet">
    /// <item>clauses like "X sends|calls|asks Y to Z" → <c>sequenceDiagram</c>;</item>
    /// <item>"entity/table/has many/has one/belongs to" → <c>erDiagram</c>;</item>
    /// <item>otherwise (or for "flowchart") a <c>flowchart TD</c> with <c>n1..nN</c> and labelled edges
    /// ("yes" out of an if/decision step);</item>
    /// <item>any other preferred type → a small titled template of that type.</item>
    /// </list>
    /// Pure, no randomness, InvariantCulture; never throws.
    /// </summary>
    public static class OfflineDiagramSketcher
    {
        public const int MaxPromptChars = 4_000;
        public const int MaxSteps = 50;
        public const int MaxLabelChars = 60;

        private static readonly TimeSpan RegexTimeout = TimeSpan.FromMilliseconds(250);

        private static readonly Regex StepSplitter = new(@"\s*(?:\band\s+then\b|\bthen\b|->|→|,|;|\n)\s*",
            RegexOptions.Compiled | RegexOptions.CultureInvariant | RegexOptions.IgnoreCase, RegexTimeout);

        private static readonly Regex MessageClause = new(
            @"^(?:the\s+|a\s+|an\s+)?(?<from>[A-Za-z][\w-]{0,40})\s+(?<verb>sends|calls|asks|requests|notifies|tells|queries|pings|replies\s+to|responds\s+to|returns\s+to)\s+(?:the\s+|a\s+|an\s+)?(?<to>[A-Za-z][\w-]{0,40})(?:\s+(?<what>.+))?$",
            RegexOptions.Compiled | RegexOptions.CultureInvariant | RegexOptions.IgnoreCase, RegexTimeout);

        // "X sends|passes|returns|forwards|gives <thing> to Y"
        private static readonly Regex SendToClause = new(
            @"^(?:the\s+|a\s+|an\s+)?(?<from>[A-Za-z][\w-]{0,40})\s+(?<verb>sends|passes|returns|forwards|gives|posts|submits)\s+(?<what>.+?)\s+to\s+(?:the\s+|a\s+|an\s+)?(?<to>[A-Za-z][\w-]{0,40})$",
            RegexOptions.Compiled | RegexOptions.CultureInvariant | RegexOptions.IgnoreCase, RegexTimeout);

        private static readonly Regex RelationSplitter = new(@"\s*(?:[.;,\n]|\band\b|\bthen\b)\s*",
            RegexOptions.Compiled | RegexOptions.CultureInvariant | RegexOptions.IgnoreCase, RegexTimeout);

        private static readonly Regex ErHint = new(@"\b(?:entity|entities|table|tables|has\s+many|has\s+one|belongs\s+to)\b",
            RegexOptions.Compiled | RegexOptions.CultureInvariant | RegexOptions.IgnoreCase, RegexTimeout);

        private static readonly Regex Relation = new(
            @"^(?:each\s+|every\s+|a\s+|an\s+|the\s+)?(?<left>[A-Za-z][\w-]{0,40})\s+(?<rel>has\s+many|has\s+one|belongs\s+to)\s+(?:a\s+|an\s+|the\s+)?(?<right>[A-Za-z][\w-]{0,40})",
            RegexOptions.Compiled | RegexOptions.CultureInvariant | RegexOptions.IgnoreCase, RegexTimeout);

        private static readonly Regex EntityList = new(@"\b(?:entity|entities|table|tables)\s*:?\s+(?<names>.+)$",
            RegexOptions.Compiled | RegexOptions.CultureInvariant | RegexOptions.IgnoreCase, RegexTimeout);

        private static readonly Regex Decision = new(@"^(?:if|when|whether|is|are|does|do|check\s+if)\b|\?$",
            RegexOptions.Compiled | RegexOptions.CultureInvariant | RegexOptions.IgnoreCase, RegexTimeout);

        private static readonly Regex LeadingFiller = new(@"^(?:first|firstly|next|finally|lastly|and|then|after\s+that)\b[\s:]*",
            RegexOptions.Compiled | RegexOptions.CultureInvariant | RegexOptions.IgnoreCase, RegexTimeout);

        /// <summary>The sketched Mermaid source (no fence, LF line endings, no trailing newline).</summary>
        public static string Sketch(string? prompt, string? preferredDiagramType)
        {
            var text = (prompt ?? string.Empty).Replace("\r\n", "\n").Replace('\r', '\n').Trim();
            if (text.Length > MaxPromptChars) text = text.Substring(0, MaxPromptChars);
            var type = AiPromptBuilder.NormalizeDiagramType(preferredDiagramType);
            try
            {
                return SketchCore(text, type);
            }
            catch (RegexMatchTimeoutException)
            {
                return Flowchart(new[] { Title(text) });
            }
        }

        /// <summary>The steps a description splits into (trimmed, filler words removed, capped).</summary>
        public static IReadOnlyList<string> SplitSteps(string? prompt)
        {
            var text = (prompt ?? string.Empty).Replace("\r\n", "\n").Replace('\r', '\n').Trim();
            if (text.Length > MaxPromptChars) text = text.Substring(0, MaxPromptChars);
            try
            {
                return SplitStepsCore(text);
            }
            catch (RegexMatchTimeoutException)
            {
                return text.Length == 0 ? Array.Empty<string>() : new[] { text };
            }
        }

        private static IReadOnlyList<string> SplitStepsCore(string text)
        {
            var steps = new List<string>();
            foreach (var part in StepSplitter.Split(text))
            {
                var step = LeadingFiller.Replace(part.Trim(), string.Empty).Trim().TrimEnd('.', '!').Trim();
                if (step.Length == 0) continue;
                steps.Add(step);
                if (steps.Count >= MaxSteps) break;
            }
            return steps;
        }

        private static string SketchCore(string text, string? type)
        {
            var steps = SplitStepsCore(text);
            switch (type)
            {
                case null:
                    if (TrySequence(steps, out var seq)) return seq;
                    if (ErHint.IsMatch(text)) return Er(text, steps);
                    return Flowchart(steps.Count > 0 ? steps : new[] { "Start" });
                case "flowchart":
                    return Flowchart(steps.Count > 0 ? steps : new[] { "Start" });
                case "sequence":
                    return TrySequence(steps, out var sequence) ? sequence : SequenceFromSteps(steps);
                case "er":
                    return Er(text, steps);
                case "state":
                    return State(steps);
                default:
                    return Template(type, Title(text));
            }
        }

        private static string Flowchart(IReadOnlyList<string> steps)
        {
            var builder = new StringBuilder("flowchart TD");
            var decisions = new bool[steps.Count];
            for (var i = 0; i < steps.Count; i++)
            {
                decisions[i] = Decision.IsMatch(steps[i]);
                var label = Label(steps[i]);
                var id = "n" + (i + 1).ToString(CultureInfo.InvariantCulture);
                builder.Append("\n    ").Append(id).Append(decisions[i] ? "{\"" : "[\"").Append(label).Append(decisions[i] ? "\"}" : "\"]");
            }
            for (var i = 1; i < steps.Count; i++)
            {
                var from = "n" + i.ToString(CultureInfo.InvariantCulture);
                var to = "n" + (i + 1).ToString(CultureInfo.InvariantCulture);
                builder.Append("\n    ").Append(from).Append(decisions[i - 1] ? " -->|yes| " : " --> ").Append(to);
            }
            return builder.ToString();
        }

        private static bool TrySequence(IReadOnlyList<string> steps, out string result)
        {
            result = string.Empty;
            var messages = new List<(string From, string To, string Text)>();
            foreach (var step in steps)
            {
                var send = SendToClause.Match(step);
                if (send.Success)
                {
                    var verbText = send.Groups["verb"].Value.ToLowerInvariant();
                    messages.Add((send.Groups["from"].Value, send.Groups["to"].Value, verbText + " " + send.Groups["what"].Value.Trim()));
                    continue;
                }
                var m = MessageClause.Match(step);
                if (!m.Success) continue;
                var verb = Regex.Replace(m.Groups["verb"].Value.ToLowerInvariant(), @"\s+", " ", RegexOptions.CultureInvariant, RegexTimeout);
                var what = m.Groups["what"].Success ? m.Groups["what"].Value.Trim() : string.Empty;
                string message;
                if (what.StartsWith("to ", StringComparison.OrdinalIgnoreCase)) message = what.Substring(3).Trim(); // "X asks Y to Z" → Z
                else message = what.Length > 0 ? verb + " " + what : verb;
                if (message.Length == 0) message = verb;
                messages.Add((m.Groups["from"].Value, m.Groups["to"].Value, message));
            }
            if (messages.Count == 0) return false;

            var participants = new List<string>();
            foreach (var (from, to, _) in messages)
            {
                if (!participants.Contains(from, StringComparer.OrdinalIgnoreCase)) participants.Add(from);
                if (!participants.Contains(to, StringComparer.OrdinalIgnoreCase)) participants.Add(to);
            }

            var ids = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            var builder = new StringBuilder("sequenceDiagram");
            foreach (var name in participants)
            {
                var id = UniqueId(SafeId(name, "P"), ids.Values);
                ids[name] = id;
                builder.Append("\n    participant ").Append(id);
                if (!string.Equals(id, name, StringComparison.Ordinal)) builder.Append(" as ").Append(MessageText(name));
            }
            foreach (var (from, to, message) in messages)
            {
                builder.Append("\n    ").Append(ids[from]).Append("->>").Append(ids[to]).Append(": ").Append(MessageText(message));
            }
            result = builder.ToString();
            return true;
        }

        private static string SequenceFromSteps(IReadOnlyList<string> steps)
        {
            var builder = new StringBuilder("sequenceDiagram\n    participant User\n    participant System");
            var list = steps.Count > 0 ? steps : new[] { "Request" };
            for (var i = 0; i < list.Count; i++)
            {
                var (from, to) = i % 2 == 0 ? ("User", "System") : ("System", "User");
                builder.Append("\n    ").Append(from).Append("->>").Append(to).Append(": ").Append(MessageText(list[i]));
            }
            return builder.ToString();
        }

        private static string Er(string text, IReadOnlyList<string> steps)
        {
            var entities = new List<string>();
            var relations = new List<string>();
            void AddEntity(string name)
            {
                if (name.Length > 0 && !entities.Contains(name, StringComparer.Ordinal)) entities.Add(name);
            }

            foreach (var piece in RelationSplitter.Split(text))
            {
                var r = Relation.Match(piece.Trim());
                if (r.Success)
                {
                    var left = EntityName(r.Groups["left"].Value);
                    var right = EntityName(r.Groups["right"].Value);
                    AddEntity(left);
                    AddEntity(right);
                    var rel = Regex.Replace(r.Groups["rel"].Value.ToLowerInvariant(), @"\s+", " ", RegexOptions.CultureInvariant, RegexTimeout);
                    relations.Add(rel switch
                    {
                        "has many" => $"{left} ||--o{{ {right} : has",
                        "has one" => $"{left} ||--|| {right} : has",
                        _ => $"{left} }}o--|| {right} : \"belongs to\"",
                    });
                }
            }

            var list = EntityList.Match(text);
            if (list.Success)
            {
                foreach (var name in Regex.Split(list.Groups["names"].Value, @"\s*(?:,|\band\b|;|\n)\s*", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase, RegexTimeout))
                {
                    var word = name.Trim().Split(' ', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() ?? string.Empty;
                    AddEntity(EntityName(word));
                    if (entities.Count >= MaxSteps) break;
                }
            }

            if (entities.Count == 0)
            {
                entities.Add("CUSTOMER");
                entities.Add("ORDER");
                relations.Add("CUSTOMER ||--o{ ORDER : places");
            }

            var builder = new StringBuilder("erDiagram");
            foreach (var relation in relations) builder.Append("\n    ").Append(relation);
            foreach (var entity in entities)
            {
                builder.Append("\n    ").Append(entity).Append(" {\n        int id\n    }");
            }
            return builder.ToString();
        }

        private static string State(IReadOnlyList<string> steps)
        {
            var list = steps.Count > 0 ? steps : new[] { "Start" };
            var builder = new StringBuilder("stateDiagram-v2");
            for (var i = 0; i < list.Count; i++)
            {
                builder.Append("\n    s").Append((i + 1).ToString(CultureInfo.InvariantCulture)).Append(" : ").Append(MessageText(list[i]));
            }
            builder.Append("\n    [*] --> s1");
            for (var i = 1; i < list.Count; i++)
            {
                builder.Append("\n    s").Append(i.ToString(CultureInfo.InvariantCulture)).Append(" --> s").Append((i + 1).ToString(CultureInfo.InvariantCulture));
            }
            builder.Append("\n    s").Append(list.Count.ToString(CultureInfo.InvariantCulture)).Append(" --> [*]");
            return builder.ToString();
        }

        private static string Template(string type, string title)
        {
            var header = "---\ntitle: \"" + title.Replace("\"", "'", StringComparison.Ordinal).Replace("\\", "/", StringComparison.Ordinal) + "\"\n---\n";
            var plain = Regex.Replace(title, @"[^\w\s.-]", " ", RegexOptions.CultureInvariant, RegexTimeout).Trim();
            if (plain.Length == 0) plain = "Diagram";
            var body = type switch
            {
                "class" => "classDiagram\n    class Main {\n        +String name\n        +run()\n    }\n    class Detail\n    Main --> Detail",
                "gantt" => "gantt\n    dateFormat YYYY-MM-DD\n    section Plan\n    First step :a1, 2027-01-04, 3d\n    Second step :after a1, 2d",
                "pie" => "pie\n    \"Part A\" : 60\n    \"Part B\" : 40",
                "mindmap" => "mindmap\n  root((" + plain + "))\n    Idea one\n    Idea two",
                "timeline" => "timeline\n    Start : First event\n    Next : Second event",
                "journey" => "journey\n    section Steps\n      Begin: 5: User\n      Finish: 4: User",
                "architecture" => "architecture-beta\n    group app(cloud)[App]\n    service api(server)[API] in app\n    service db(database)[Database] in app\n    api:R --> L:db",
                "kanban" => "kanban\n  todo[To do]\n    t1[First task]\n  done[Done]\n    t2[Finished task]",
                "block" => "block-beta\n    columns 2\n    a[\"Start\"] b[\"Finish\"]",
                "packet" => "packet-beta\n    0-15: \"Source\"\n    16-31: \"Destination\"",
                "sankey" => "sankey-beta\n    Source,Target,10",
                "gitgraph" => "gitGraph\n    commit\n    branch feature\n    commit\n    checkout main\n    merge feature",
                "quadrant" => "quadrantChart\n    x-axis Low --> High\n    y-axis Low --> High\n    Item A: [0.3, 0.6]",
                _ => "flowchart TD\n    n1[\"" + Label(title) + "\"]",
            };
            return header + body;
        }

        private static string Title(string text)
        {
            var firstLine = text.Split('\n')[0].Trim();
            if (firstLine.Length == 0) return "Diagram";
            return firstLine.Length > MaxLabelChars ? firstLine.Substring(0, MaxLabelChars).TrimEnd() : firstLine;
        }

        /// <summary>Text for a quoted node label: capped, quotes → <c>#quot;</c>, no brackets breaking out.</summary>
        internal static string Label(string text)
        {
            var t = Regex.Replace(text ?? string.Empty, @"\s+", " ", RegexOptions.CultureInvariant, RegexTimeout).Trim();
            if (t.Length > MaxLabelChars) t = t.Substring(0, MaxLabelChars).TrimEnd();
            if (t.Length == 0) t = "Step";
            return t.Replace("\"", "#quot;", StringComparison.Ordinal);
        }

        /// <summary>Text after a sequence message colon / state colon: single line, no <c>;</c> or <c>#</c> surprises.</summary>
        private static string MessageText(string text)
        {
            var t = Regex.Replace(text ?? string.Empty, @"\s+", " ", RegexOptions.CultureInvariant, RegexTimeout).Trim();
            t = t.Replace(";", ",", StringComparison.Ordinal).Replace("#", string.Empty, StringComparison.Ordinal).Replace("%%", "%", StringComparison.Ordinal);
            if (t.Length > MaxLabelChars) t = t.Substring(0, MaxLabelChars).TrimEnd();
            return t.Length == 0 ? "message" : t;
        }

        private static string SafeId(string name, string fallbackPrefix)
        {
            var builder = new StringBuilder();
            foreach (var ch in name)
            {
                if (ch < 128 && (char.IsLetterOrDigit(ch) || ch == '_')) builder.Append(ch);
            }
            var id = builder.ToString();
            if (id.Length == 0 || !char.IsLetter(id[0])) id = fallbackPrefix + id;
            if (id.Length > 32) id = id.Substring(0, 32);
            return IsReserved(id) ? id + "_" : id;
        }

        private static string EntityName(string word)
        {
            var id = SafeId(word, "E").ToUpperInvariant();
            // Simple singular so "orders" and "order" name one entity.
            if (id.Length > 4 && id.EndsWith("IES", StringComparison.Ordinal)) return id.Substring(0, id.Length - 3) + "Y";
            if (id.Length > 3 && id.EndsWith("S", StringComparison.Ordinal) && !id.EndsWith("SS", StringComparison.Ordinal)
                && !id.EndsWith("US", StringComparison.Ordinal) && !id.EndsWith("IS", StringComparison.Ordinal)) return id.Substring(0, id.Length - 1);
            return id;
        }

        private static string UniqueId(string id, IEnumerable<string> taken)
        {
            var set = new HashSet<string>(taken, StringComparer.OrdinalIgnoreCase);
            if (!set.Contains(id)) return id;
            for (var n = 2; ; n++)
            {
                var candidate = id + n.ToString(CultureInfo.InvariantCulture);
                if (!set.Contains(candidate)) return candidate;
            }
        }

        private static bool IsReserved(string id) =>
            id.Equals("end", StringComparison.OrdinalIgnoreCase) || id.Equals("participant", StringComparison.OrdinalIgnoreCase)
            || id.Equals("actor", StringComparison.OrdinalIgnoreCase) || id.Equals("note", StringComparison.OrdinalIgnoreCase)
            || id.Equals("loop", StringComparison.OrdinalIgnoreCase) || id.Equals("alt", StringComparison.OrdinalIgnoreCase)
            || id.Equals("opt", StringComparison.OrdinalIgnoreCase) || id.Equals("par", StringComparison.OrdinalIgnoreCase)
            || id.Equals("box", StringComparison.OrdinalIgnoreCase) || id.Equals("rect", StringComparison.OrdinalIgnoreCase);
    }
}
