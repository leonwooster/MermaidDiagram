using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace MermaidDiagramApp.Services
{
    /// <summary>What a state node is.</summary>
    internal enum StateNodeKind { Normal, Start, End, Choice, Fork, Join, Composite }

    /// <summary>
    /// A state. <see cref="Id"/> is the Mermaid id; start/end pseudo-states (<c>[*]</c>) get synthetic ids scoped per
    /// composite: <c>__start</c>/<c>__end</c> at the top level, <c>&lt;composite&gt;__start</c>/<c>&lt;composite&gt;__end</c> inside
    /// one. <see cref="ParentId"/> is the composite the state was first seen in (null = top level);
    /// <see cref="RegionIndex"/> is the concurrency region (<c>--</c>) inside that composite.
    /// </summary>
    internal sealed class StateNode
    {
        public StateNode(string id, StateNodeKind kind, string? parentId, int firstLine)
        {
            Id = id;
            Kind = kind;
            ParentId = parentId;
            FirstLine = firstLine;
        }

        public string Id { get; }

        public StateNodeKind Kind { get; internal set; }

        public string? ParentId { get; }

        public int FirstLine { get; }

        /// <summary>Display name from <c>state "Name" as id</c>; null when none.</summary>
        public string? DisplayName { get; internal set; }

        /// <summary>Descriptions from <c>id : text</c> lines, in order.</summary>
        public List<string> Descriptions { get; } = new();

        /// <summary>Classes from <c>class id name</c> and <c>id:::name</c>.</summary>
        public List<string> CssClasses { get; } = new();

        public int RegionIndex { get; internal set; }

        /// <summary>Number of concurrency regions of a composite (1 when there is no <c>--</c>).</summary>
        public int RegionCount { get; internal set; } = 1;

        /// <summary><c>direction</c> inside a composite; null when none.</summary>
        public string? Direction { get; internal set; }

        /// <summary>Line of <c>state X {</c> (0 when the state is not a composite).</summary>
        public int BlockStartLine { get; internal set; }

        /// <summary>Line of the closing <c>}</c> (0 when never closed or not a composite).</summary>
        public int BlockEndLine { get; internal set; }

        public bool IsPseudo => Kind is StateNodeKind.Start or StateNodeKind.End;

        /// <summary>The label to show: display name (or id) plus descriptions, joined with line breaks; empty for pseudo-states.</summary>
        public string Label
        {
            get
            {
                if (IsPseudo) return string.Empty;
                var head = DisplayName ?? Id;
                return Descriptions.Count == 0 ? head : head + "\n" + string.Join("\n", Descriptions);
            }
        }
    }

    /// <summary>A transition <c>From --&gt; To : Label</c> on 1-based <paramref name="Line"/>; <paramref name="ParentId"/> is the enclosing composite.</summary>
    internal sealed record StateTransition(string From, string To, string? Label, int Line, string? ParentId, int Ordinal);

    /// <summary>A note (skipped by the draw.io export with a warning).</summary>
    internal sealed record StateNote(string Target, string Position, string Text, int StartLine, int EndLine);

    /// <summary>A <c>style id …</c> line.</summary>
    internal sealed record StateStyleDirective(string Id, string Style, int Line);

    /// <summary>A parsed <c>stateDiagram</c>/<c>stateDiagram-v2</c> block.</summary>
    internal sealed class StateDiagramModel
    {
        public StateDiagramModel(DiagramBlock block) => Block = block;

        public DiagramBlock Block { get; }

        /// <summary>The header line text (e.g. <c>stateDiagram-v2</c>).</summary>
        public string Header { get; internal set; } = "stateDiagram-v2";

        /// <summary>Top-level <c>direction</c>; null when none.</summary>
        public string? Direction { get; internal set; }

        /// <summary>States in first-seen order.</summary>
        public List<StateNode> States { get; } = new();

        public List<StateTransition> Transitions { get; } = new();

        public List<StateNote> Notes { get; } = new();

        /// <summary><c>classDef name styles</c> in written order (later duplicates replace).</summary>
        public List<KeyValuePair<string, string>> ClassDefs { get; } = new();

        public List<StateStyleDirective> Styles { get; } = new();

        /// <summary>Lines that were not understood (1-based line, text).</summary>
        public List<KeyValuePair<int, string>> UnparsedLines { get; } = new();

        public List<string> Warnings { get; } = new();

        /// <summary>A composite block was never closed.</summary>
        public bool HasOpenBlock { get; internal set; }

        /// <summary>Composite nesting exceeded <see cref="StateStatementParser.MaxNesting"/> (deeper blocks were flattened).</summary>
        public bool ExceededNesting { get; internal set; }

        public StateNode? Find(string? id) => id == null ? null : States.FirstOrDefault(s => s.Id == id);

        /// <summary>Direct children of <paramref name="parentId"/> (null = top level) in first-seen order.</summary>
        public IEnumerable<StateNode> ChildrenOf(string? parentId) => States.Where(s => s.ParentId == parentId);
    }

    /// <summary>
    /// Line-based parser for <c>stateDiagram</c>/<c>stateDiagram-v2</c> blocks (C24): states (<c>id</c>, <c>id : desc</c>,
    /// <c>state "desc" as id</c>), transitions <c>a --&gt; b : label</c>, <c>[*]</c> start/end scoped per composite,
    /// composites <c>state X { … }</c> (nesting ≤ <see cref="MaxNesting"/>), <c>&lt;&lt;choice&gt;&gt;</c>,
    /// <c>&lt;&lt;fork&gt;&gt;</c>, <c>&lt;&lt;join&gt;&gt;</c>, <c>--</c> concurrency separators, <c>direction</c>,
    /// <c>classDef</c>/<c>class</c>/<c>:::</c>, <c>style</c>, notes (recorded, skipped), comments.
    /// </summary>
    internal static class StateStatementParser
    {
        public const int MaxNesting = 16;

        /// <summary>Id suffix of the start pseudo-state of a scope (<c>__start</c> at the top level).</summary>
        public const string StartSuffix = "__start";

        /// <summary>Id suffix of the end pseudo-state of a scope (<c>__end</c> at the top level).</summary>
        public const string EndSuffix = "__end";

        private const RegexOptions Options = RegexOptions.Compiled | RegexOptions.CultureInvariant;
        private static readonly TimeSpan Timeout = TimeSpan.FromMilliseconds(200);

        private const string Id = @"[\w.]+(?:-[\w.]+)*";
        private const string Cls = @"(?::::(?<{0}>[\w-]+))?";

        private static readonly Regex TransitionLine = new(
            @"^\s*(?<a>\[\*\]|" + Id + ")" + string.Format(Cls, "ac") + @"\s*-->\s*(?<b>\[\*\]|" + Id + ")" + string.Format(Cls, "bc") +
            @"\s*(?::\s*(?<label>.*?))?\s*$", Options, Timeout);

        private static readonly Regex AliasLine = new(
            @"^\s*state\s+""(?<label>[^""]*)""\s+as\s+(?<id>" + Id + @")\s*(?<rest>.*?)\s*$", Options, Timeout);

        private static readonly Regex AliasAfterLine = new(
            @"^\s*state\s+(?<id>" + Id + @")\s+as\s+""(?<label>[^""]*)""\s*(?<rest>.*?)\s*$", Options, Timeout);

        private static readonly Regex StateLine = new(
            @"^\s*state\s+(?<id>" + Id + ")" + string.Format(Cls, "cls") + @"\s*(?<rest>.*?)\s*$", Options, Timeout);

        private static readonly Regex DescriptionLine = new(
            @"^\s*(?<id>" + Id + ")" + string.Format(Cls, "cls") + @"\s*:(?!:)\s*(?<label>.*?)\s*$", Options, Timeout);

        private static readonly Regex BareLine = new(@"^\s*(?<id>" + Id + ")" + string.Format(Cls, "cls") + @"\s*$", Options, Timeout);

        private static readonly Regex DirectionLine = new(@"^\s*direction\s+(?<d>TB|TD|BT|LR|RL)\s*$", Options, Timeout);

        private static readonly Regex ClassDefLine = new(@"^\s*classDef\s+(?<name>[\w-]+)\s+(?<style>.*?)\s*;?\s*$", Options, Timeout);

        private static readonly Regex ClassLine = new(@"^\s*class\s+(?<ids>" + Id + @"(?:\s*,\s*" + Id + @")*)\s+(?<name>[\w-]+)\s*;?\s*$", Options, Timeout);

        private static readonly Regex StyleLine = new(@"^\s*style\s+(?<id>" + Id + @")\s+(?<style>.*?)\s*;?\s*$", Options, Timeout);

        private static readonly Regex NoteLine = new(
            @"^\s*note\s+(?<pos>left of|right of|over)\s+(?<target>" + Id + @")\s*(?::\s*(?<text>.*?))?\s*$", Options | RegexOptions.IgnoreCase, Timeout);

        private static readonly Regex IgnoredDirective = new(
            @"^\s*(?:hide\s+empty\s+description|scale\s+\d+|title\b|accTitle\s*:|accDescr\s*:)", Options, Timeout);

        private static readonly Regex AccDescrBlock = new(@"^\s*accDescr\s*\{", Options, Timeout);

        /// <summary>Parses <paramref name="block"/> of <paramref name="lines"/>; null when it is not a state diagram with a header.</summary>
        public static StateDiagramModel? Parse(string[] lines, DiagramBlock block)
        {
            if (lines == null) throw new ArgumentNullException(nameof(lines));
            if (block == null) throw new ArgumentNullException(nameof(block));
            if (block.Type != "state" || block.HeaderLine <= 0 || block.HeaderLine > lines.Length) return null;

            var model = new StateDiagramModel(block) { Header = lines[block.HeaderLine - 1].Trim() };
            var byId = new Dictionary<string, StateNode>(StringComparer.Ordinal);
            var regions = new Dictionary<string, int>(StringComparer.Ordinal); // composite → current region index
            var stack = new List<(string? Id, bool Real)>();

            string? Scope()
            {
                for (var i = stack.Count - 1; i >= 0; i--)
                {
                    if (stack[i].Real) return stack[i].Id;
                }
                return null;
            }

            int RealDepth() => stack.Count(e => e.Real);

            StateNode See(string id, int line)
            {
                if (byId.TryGetValue(id, out var existing)) return existing;
                var scope = Scope();
                var node = new StateNode(id, StateNodeKind.Normal, scope, line)
                {
                    RegionIndex = scope != null && regions.TryGetValue(scope, out var region) ? region : 0
                };
                byId[id] = node;
                model.States.Add(node);
                return node;
            }

            StateNode Pseudo(bool start, int line)
            {
                var scope = Scope();
                var id = (scope ?? string.Empty) + (start ? StartSuffix : EndSuffix);
                var node = See(id, line);
                if (node.Kind == StateNodeKind.Normal) node.Kind = start ? StateNodeKind.Start : StateNodeKind.End;
                return node;
            }

            void AddClass(StateNode node, Group group)
            {
                if (group.Success && !node.CssClasses.Contains(group.Value)) node.CssClasses.Add(group.Value);
            }

            void OpenComposite(StateNode node, int line, string rest)
            {
                if (node.IsPseudo) return;
                node.Kind = StateNodeKind.Composite;
                if (node.BlockStartLine == 0) node.BlockStartLine = line;
                var inline = rest.Trim();
                if (inline == "{}" || Regex.IsMatch(inline, @"^\{\s*\}$", RegexOptions.None, Timeout))
                {
                    if (node.BlockEndLine == 0) node.BlockEndLine = line;
                    return;
                }
                if (RealDepth() >= MaxNesting)
                {
                    model.ExceededNesting = true;
                    stack.Add((node.Id, false));
                    return;
                }
                stack.Add((node.Id, true));
                if (!regions.ContainsKey(node.Id)) regions[node.Id] = 0;
            }

            void ApplyRest(StateNode node, int line, string rest)
            {
                var trimmed = rest.Trim();
                if (trimmed.Length == 0) return;
                if (trimmed.StartsWith("{", StringComparison.Ordinal))
                {
                    OpenComposite(node, line, trimmed);
                    return;
                }
                switch (trimmed.ToLowerInvariant())
                {
                    case "<<choice>>": node.Kind = StateNodeKind.Choice; return;
                    case "<<fork>>": node.Kind = StateNodeKind.Fork; return;
                    case "<<join>>": node.Kind = StateNodeKind.Join; return;
                }
                if (trimmed.StartsWith(":", StringComparison.Ordinal))
                {
                    var description = trimmed.Substring(1).Trim();
                    if (description.Length > 0) node.Descriptions.Add(description);
                    return;
                }
                model.Warnings.Add($"Line {line}: '{trimmed}' after the state declaration was ignored");
            }

            var lastLine = System.Math.Min(block.ContentEndLine, lines.Length);
            var inNote = false;
            var inAccDescr = false;
            var noteStart = 0;
            string noteTarget = string.Empty, notePosition = string.Empty;
            var noteText = new List<string>();

            for (var lineNumber = block.HeaderLine + 1; lineNumber <= lastLine; lineNumber++)
            {
                var line = lines[lineNumber - 1];
                var trimmed = line.Trim();

                if (inAccDescr)
                {
                    if (trimmed.Contains('}')) inAccDescr = false;
                    continue;
                }
                if (inNote)
                {
                    if (trimmed.StartsWith("end note", StringComparison.OrdinalIgnoreCase))
                    {
                        inNote = false;
                        model.Notes.Add(new StateNote(noteTarget, notePosition, string.Join("\n", noteText), noteStart, lineNumber));
                    }
                    else
                    {
                        noteText.Add(trimmed);
                    }
                    continue;
                }

                if (trimmed.Length == 0 || trimmed.StartsWith("%%", StringComparison.Ordinal)) continue;

                if (trimmed == "}")
                {
                    if (stack.Count == 0)
                    {
                        model.Warnings.Add($"Line {lineNumber}: unmatched '}}'");
                        continue;
                    }
                    var closed = stack[^1];
                    stack.RemoveAt(stack.Count - 1);
                    if (closed.Id != null && byId.TryGetValue(closed.Id, out var composite) && composite.BlockEndLine == 0)
                        composite.BlockEndLine = lineNumber;
                    continue;
                }

                if (trimmed == "--")
                {
                    var scope = Scope();
                    if (scope == null)
                    {
                        model.Warnings.Add($"Line {lineNumber}: '--' outside a composite state was ignored");
                        continue;
                    }
                    regions[scope] = regions.TryGetValue(scope, out var r) ? r + 1 : 1;
                    byId[scope].RegionCount = regions[scope] + 1;
                    continue;
                }

                if (AccDescrBlock.IsMatch(line))
                {
                    if (!trimmed.Contains('}')) inAccDescr = true;
                    continue;
                }
                if (IgnoredDirective.IsMatch(line)) continue;

                var note = NoteLine.Match(line);
                if (note.Success)
                {
                    noteTarget = note.Groups["target"].Value;
                    notePosition = note.Groups["pos"].Value.ToLowerInvariant();
                    if (note.Groups["text"].Success)
                    {
                        model.Notes.Add(new StateNote(noteTarget, notePosition, note.Groups["text"].Value, lineNumber, lineNumber));
                    }
                    else
                    {
                        inNote = true;
                        noteStart = lineNumber;
                        noteText = new List<string>();
                    }
                    continue;
                }

                var direction = DirectionLine.Match(line);
                if (direction.Success)
                {
                    var value = direction.Groups["d"].Value == "TD" ? "TB" : direction.Groups["d"].Value;
                    var scope = Scope();
                    if (scope == null) model.Direction = value;
                    else byId[scope].Direction = value;
                    continue;
                }

                var classDef = ClassDefLine.Match(line);
                if (classDef.Success)
                {
                    var name = classDef.Groups["name"].Value;
                    var entry = new KeyValuePair<string, string>(name, classDef.Groups["style"].Value);
                    var index = model.ClassDefs.FindIndex(p => p.Key == name);
                    if (index >= 0) model.ClassDefs[index] = entry;
                    else model.ClassDefs.Add(entry);
                    continue;
                }

                var classLine = ClassLine.Match(line);
                if (classLine.Success)
                {
                    foreach (var id in classLine.Groups["ids"].Value.Split(','))
                    {
                        var node = See(id.Trim(), lineNumber);
                        var name = classLine.Groups["name"].Value;
                        if (!node.CssClasses.Contains(name)) node.CssClasses.Add(name);
                    }
                    continue;
                }

                var style = StyleLine.Match(line);
                if (style.Success)
                {
                    model.Styles.Add(new StateStyleDirective(style.Groups["id"].Value, style.Groups["style"].Value, lineNumber));
                    continue;
                }

                var transition = TransitionLine.Match(line);
                if (transition.Success)
                {
                    var a = transition.Groups["a"].Value;
                    var b = transition.Groups["b"].Value;
                    var from = a == "[*]" ? Pseudo(true, lineNumber) : See(a, lineNumber);
                    var to = b == "[*]" ? Pseudo(false, lineNumber) : See(b, lineNumber);
                    AddClass(from, transition.Groups["ac"]);
                    AddClass(to, transition.Groups["bc"]);
                    var label = transition.Groups["label"].Success ? transition.Groups["label"].Value : null;
                    if (label != null && label.Length == 0) label = null;
                    model.Transitions.Add(new StateTransition(from.Id, to.Id, label, lineNumber, Scope(), model.Transitions.Count));
                    continue;
                }

                var alias = AliasLine.Match(line);
                if (!alias.Success) alias = AliasAfterLine.Match(line);
                if (alias.Success)
                {
                    var node = See(alias.Groups["id"].Value, lineNumber);
                    node.DisplayName = alias.Groups["label"].Value;
                    ApplyRest(node, lineNumber, alias.Groups["rest"].Value);
                    continue;
                }

                var stateLine = StateLine.Match(line);
                if (stateLine.Success)
                {
                    var node = See(stateLine.Groups["id"].Value, lineNumber);
                    AddClass(node, stateLine.Groups["cls"]);
                    ApplyRest(node, lineNumber, stateLine.Groups["rest"].Value);
                    continue;
                }

                var description = DescriptionLine.Match(line);
                if (description.Success)
                {
                    var node = See(description.Groups["id"].Value, lineNumber);
                    AddClass(node, description.Groups["cls"]);
                    var text = description.Groups["label"].Value;
                    if (text.Length > 0) node.Descriptions.Add(text);
                    continue;
                }

                var bare = BareLine.Match(line);
                if (bare.Success)
                {
                    var node = See(bare.Groups["id"].Value, lineNumber);
                    AddClass(node, bare.Groups["cls"]);
                    continue;
                }

                model.UnparsedLines.Add(new KeyValuePair<int, string>(lineNumber, line));
                model.Warnings.Add($"Line {lineNumber}: '{trimmed}' was not understood");
            }

            if (inNote)
            {
                model.Notes.Add(new StateNote(noteTarget, notePosition, string.Join("\n", noteText), noteStart, 0));
                model.Warnings.Add($"Line {noteStart}: note is never closed with 'end note'");
            }
            if (stack.Count > 0)
            {
                model.HasOpenBlock = true;
                model.Warnings.Add("A composite state block is never closed");
            }
            if (model.ExceededNesting) model.Warnings.Add($"Composite states nested deeper than {MaxNesting} levels were flattened");
            return model;
        }

        /// <summary>Parses the first diagram of a Mermaid (non-Markdown) text; null when it is not a state diagram.</summary>
        public static StateDiagramModel? Parse(string? text)
        {
            var lines = MarkdownFenceScanner.SplitLines(text);
            var block = MermaidElementLocator.EnumerateBlocks(text, false).FirstOrDefault();
            return block == null ? null : Parse(lines, block);
        }
    }
}
