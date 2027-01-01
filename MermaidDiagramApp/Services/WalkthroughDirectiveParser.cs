using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using MermaidDiagramApp.Models;

namespace MermaidDiagramApp.Services
{
    /// <summary>
    /// Parses walkthrough directives written as Mermaid comments (spec §5.1), one per line:
    /// <code>
    /// %% @step [title="…"] [show=&lt;targets&gt;] [hide=&lt;targets&gt;] [focus=&lt;targets&gt;|none] [zoom=&lt;1.0–4.0&gt;|fit|auto]
    /// %% @note &lt;text&gt;
    /// </code>
    /// Targets are comma-separated: node <c>A</c>, subgraph <c>s:G</c>, edge <c>A&gt;B</c> / <c>A&gt;B#2</c>,
    /// participant <c>p:Alice</c>, message <c>m:3</c>, <c>*</c>. A value with spaces is written in double quotes
    /// (<c>\"</c> and <c>\\</c> escape). <c>show</c>/<c>hide</c> apply in written order and are cumulative across
    /// steps; <c>focus</c> defaults to the targets shown by the step; <c>zoom</c> defaults to <c>auto</c>.
    /// Unknown ids give a warning (with the line) and are kept. Pure, deterministic, never throws.
    /// </summary>
    public static class WalkthroughDirectiveParser
    {
        public const int MaxSteps = 200;
        public const int MaxTargetsPerStep = 2000;
        public const int MaxNotesLength = 2000;
        public const int MaxTitleLength = 200;
        public const int MaxLines = 50_000;
        public const int MaxSourceLength = 2_000_000;
        public const double MinZoom = 1.0;
        public const double MaxZoom = 4.0;

        public const string ZoomAuto = "auto";
        public const string ZoomFit = "fit";

        /// <summary>True when <paramref name="line"/> is a <c>%% @step</c> or <c>%% @note</c> line.</summary>
        public static bool IsDirectiveLine(string? line) => TryMatchDirective(line, out _, out _);

        /// <summary>True when the diagram source has at least one <c>%% @step</c> line.</summary>
        public static bool HasSteps(string? diagramSource)
        {
            foreach (var line in Lines(diagramSource))
            {
                if (TryMatchDirective(line, out var keyword, out _) && keyword == "step") return true;
            }
            return false;
        }

        /// <summary>True when the diagram source has any <c>%% @step</c> / <c>%% @note</c> line.</summary>
        public static bool HasDirectives(string? diagramSource) => Lines(diagramSource).Any(IsDirectiveLine);

        /// <summary>
        /// The source of diagram <paramref name="diagramIndex"/> of a document (the fence content for
        /// Markdown, the whole text for a <c>.mmd</c>) and the 1-based document line of its first line.
        /// Null when there is no such diagram.
        /// </summary>
        public static string? ExtractDiagramSource(string? text, bool isMarkdown, int diagramIndex, out int firstLine)
        {
            firstLine = 0;
            try
            {
                var blocks = MermaidElementLocator.EnumerateBlocks(text, isMarkdown);
                if (diagramIndex < 0 || diagramIndex >= blocks.Count) return null;
                var block = blocks[diagramIndex];
                var lines = MarkdownFenceScanner.SplitLines(text);
                var start = System.Math.Max(1, block.ContentStartLine);
                var end = System.Math.Min(block.ContentEndLine, lines.Length);
                firstLine = start;
                if (end < start) return string.Empty;
                return string.Join("\n", lines, start - 1, end - start + 1);
            }
            catch (Exception)
            {
                return null;
            }
        }

        /// <summary>
        /// Parses diagram <paramref name="diagramIndex"/> of a document; step <see cref="WalkthroughStep.SourceLine"/>s
        /// stay relative to the diagram source (add <paramref name="firstLine"/> − 1 for document lines). Null when there is no such diagram.
        /// </summary>
        public static WalkthroughDocument? ParseInDocument(string? text, bool isMarkdown, int diagramIndex, out int firstLine)
        {
            var source = ExtractDiagramSource(text, isMarkdown, diagramIndex, out firstLine);
            return source == null ? null : Parse(source, diagramIndex);
        }

        /// <summary>Parses the directives of one diagram's source (no fences).</summary>
        public static WalkthroughDocument Parse(string? diagramSource, int diagramIndex)
        {
            var warnings = new List<string>();
            try
            {
                return ParseCore(diagramSource, System.Math.Max(0, diagramIndex), warnings);
            }
            catch (Exception ex)
            {
                // Defensive: the parser is exception-free by design
                warnings.Add("The walkthrough steps couldn't be read: " + ex.GetType().Name);
                return new WalkthroughDocument(System.Math.Max(0, diagramIndex), $"Diagram {System.Math.Max(0, diagramIndex) + 1}", null,
                    Array.Empty<WalkthroughStep>(), warnings);
            }
        }

        private static WalkthroughDocument ParseCore(string? source, int diagramIndex, List<string> warnings)
        {
            if (source != null && source.Length > MaxSourceLength)
            {
                warnings.Add($"The diagram is longer than {MaxSourceLength:N0} characters; only the start was read.");
                source = source.Substring(0, MaxSourceLength);
            }

            var hasDirectives = HasDirectives(source);
            var info = WalkthroughDiagramInfo.Analyze(source, diagramIndex, collectTargets: hasDirectives);
            warnings.AddRange(info.Warnings);
            if (!hasDirectives)
            {
                return new WalkthroughDocument(diagramIndex, info.Title, null, Array.Empty<WalkthroughStep>(), warnings) { DiagramType = info.Type };
            }

            var lines = info.Lines;
            var steps = new List<WalkthroughStep>();
            var intro = new NotesBuilder();
            NotesBuilder? currentNotes = null;
            StepDraft? current = null;
            var visible = new List<WalkthroughTarget>();
            var skipping = false;

            void Flush()
            {
                if (current == null) return;
                steps.Add(new WalkthroughStep(steps.Count, current.Title, currentNotes?.Build(), current.Visible, current.Focus, current.Zoom, current.Line));
                current = null;
                currentNotes = null;
            }

            var limit = System.Math.Min(lines.Length, MaxLines);
            if (lines.Length > MaxLines) warnings.Add($"Only the first {MaxLines:N0} lines were read for walkthrough steps.");

            for (var i = 0; i < limit; i++)
            {
                if (!TryMatchDirective(lines[i], out var keyword, out var rest)) continue;
                var lineNumber = i + 1;

                if (keyword == "note")
                {
                    if (skipping) continue;
                    var target = currentNotes ?? intro;
                    if (target.Append(rest.Trim()))
                    {
                        warnings.Add($"Line {lineNumber}: notes are limited to {MaxNotesLength:N0} characters per step; the rest was cut.");
                    }
                    continue;
                }

                // @step
                if (steps.Count + (current != null ? 1 : 0) >= MaxSteps)
                {
                    if (!skipping) warnings.Add($"Line {lineNumber}: a walkthrough can have up to {MaxSteps} steps; later steps were ignored.");
                    skipping = true;
                    Flush();
                    continue;
                }

                Flush();
                current = ParseStep(rest, lineNumber, steps.Count, visible, info, warnings);
                visible = current.Visible.ToList();
                currentNotes = new NotesBuilder();
            }
            Flush();

            return new WalkthroughDocument(diagramIndex, info.Title, intro.Build(), steps, warnings)
            {
                FromDirectives = steps.Count > 0,
                DiagramType = info.Type
            };
        }

        private sealed class StepDraft
        {
            public string Title = string.Empty;
            public List<WalkthroughTarget> Visible = new();
            public List<WalkthroughTarget> Focus = new();
            public string Zoom = ZoomAuto;
            public int Line;
        }

        private sealed class NotesBuilder
        {
            private readonly StringBuilder _text = new();
            private bool _any;
            private bool _cut;

            /// <summary>Appends a line; true the first time the cap cuts text.</summary>
            public bool Append(string line)
            {
                if (_cut) return false;
                var addition = (_any ? "\n" : string.Empty) + line;
                if (_text.Length + addition.Length > MaxNotesLength)
                {
                    var room = MaxNotesLength - _text.Length;
                    if (room > 0)
                    {
                        var cut = addition.Substring(0, room);
                        if (cut.Length > 0 && char.IsHighSurrogate(cut[^1])) cut = cut.Substring(0, cut.Length - 1);
                        _text.Append(cut);
                    }
                    _any = true;
                    _cut = true;
                    return true;
                }
                _text.Append(addition);
                _any = true;
                return false;
            }

            public string? Build()
            {
                if (!_any) return null;
                var text = _text.ToString().Trim('\n');
                return text.Trim().Length == 0 ? null : text;
            }
        }

        private static StepDraft ParseStep(string rest, int lineNumber, int index, List<WalkthroughTarget> previous, WalkthroughDiagramInfo info, List<string> warnings)
        {
            var draft = new StepDraft { Line = lineNumber, Title = $"Step {index + 1}" };
            var visible = previous.ToList();
            var shown = new List<WalkthroughTarget>();
            List<WalkthroughTarget>? focus = null;
            var capWarned = false;

            foreach (var (key, value, hasValue) in Tokenize(rest))
            {
                if (!hasValue)
                {
                    warnings.Add($"Line {lineNumber}: \"{Shorten(key)}\" isn't a step option (use key=value).");
                    continue;
                }

                switch (key.ToLowerInvariant())
                {
                    case "title":
                    {
                        var title = value.Trim();
                        if (title.Length > MaxTitleLength) title = title.Substring(0, MaxTitleLength).TrimEnd();
                        if (title.Length > 0) draft.Title = title;
                        break;
                    }
                    case "show":
                        foreach (var target in ParseTargets(value, lineNumber, info, warnings))
                        {
                            if (!shown.Contains(target)) shown.Add(target);
                            Show(visible, target, lineNumber, warnings, ref capWarned);
                        }
                        break;
                    case "hide":
                        foreach (var target in ParseTargets(value, lineNumber, info, warnings))
                        {
                            Hide(visible, target, lineNumber, info, warnings);
                        }
                        break;
                    case "focus":
                        focus ??= new List<WalkthroughTarget>();
                        if (string.Equals(value.Trim(), "none", StringComparison.OrdinalIgnoreCase))
                        {
                            focus.Clear();
                            break;
                        }
                        foreach (var target in ParseTargets(value, lineNumber, info, warnings))
                        {
                            if (focus.Count >= MaxTargetsPerStep) break;
                            if (!focus.Contains(target)) focus.Add(target);
                        }
                        break;
                    case "zoom":
                        draft.Zoom = ParseZoom(value, lineNumber, warnings);
                        break;
                    default:
                        warnings.Add($"Line {lineNumber}: unknown step option \"{Shorten(key)}\".");
                        break;
                }
            }

            draft.Visible = visible;
            draft.Focus = focus ?? shown.Take(MaxTargetsPerStep).ToList();
            return draft;
        }

        private static void Show(List<WalkthroughTarget> visible, WalkthroughTarget target, int lineNumber, List<string> warnings, ref bool capWarned)
        {
            if (target.Kind == WalkthroughTargetKinds.All)
            {
                visible.Clear();
                visible.Add(target);
                return;
            }
            if (visible.Contains(target) || visible.Contains(WalkthroughTarget.Everything)) return;
            if (visible.Count >= MaxTargetsPerStep)
            {
                if (!capWarned) warnings.Add($"Line {lineNumber}: a step can show up to {MaxTargetsPerStep:N0} targets; the rest were ignored.");
                capWarned = true;
                return;
            }
            visible.Add(target);
        }

        private static void Hide(List<WalkthroughTarget> visible, WalkthroughTarget target, int lineNumber, WalkthroughDiagramInfo info, List<string> warnings)
        {
            if (target.Kind == WalkthroughTargetKinds.All)
            {
                visible.Clear();
                return;
            }
            if (visible.Contains(WalkthroughTarget.Everything))
            {
                if (!info.CanValidate || info.Targets.Count == 0)
                {
                    warnings.Add($"Line {lineNumber}: can't hide \"{Shorten(target.ToToken())}\" after show=* in this diagram type.");
                    return;
                }
                visible.Clear();
                visible.AddRange(info.Targets.Take(MaxTargetsPerStep));
            }
            visible.Remove(target);
        }

        private static string ParseZoom(string value, int lineNumber, List<string> warnings)
        {
            var text = value.Trim();
            if (string.Equals(text, ZoomAuto, StringComparison.OrdinalIgnoreCase)) return ZoomAuto;
            if (string.Equals(text, ZoomFit, StringComparison.OrdinalIgnoreCase)) return ZoomFit;
            if (double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var number) && !double.IsNaN(number) && !double.IsInfinity(number))
            {
                if (number < MinZoom || number > MaxZoom)
                {
                    warnings.Add($"Line {lineNumber}: zoom must be between 1 and 4; {Shorten(text)} was clamped.");
                    number = System.Math.Clamp(number, MinZoom, MaxZoom);
                }
                return WalkthroughDiagramInfo.Format(number);
            }
            warnings.Add($"Line {lineNumber}: zoom \"{Shorten(text)}\" isn't fit, auto or a number; auto is used.");
            return ZoomAuto;
        }

        /// <summary>Parses a comma-separated target list; invalid tokens give warnings and are skipped.</summary>
        internal static List<WalkthroughTarget> ParseTargets(string value, int lineNumber, WalkthroughDiagramInfo info, List<string> warnings)
        {
            var result = new List<WalkthroughTarget>();
            var count = 0;
            foreach (var raw in value.Split(','))
            {
                var token = raw.Trim();
                if (token.Length == 0) continue;
                if (++count > MaxTargetsPerStep * 2) break;

                if (!TryParseTarget(token, info.Type, id => info.CanValidate && info.IsKnown(WalkthroughTarget.ForParticipant(id)), out var target, out var error))
                {
                    warnings.Add($"Line {lineNumber}: {error}");
                    continue;
                }
                if (!info.IsKnown(target!))
                {
                    warnings.Add($"Line {lineNumber}: unknown target \"{Shorten(token)}\".");
                }
                result.Add(target!);
            }
            return result;
        }

        /// <summary>Parses one target token (see the class summary). <paramref name="isParticipant"/> lets a bare id name a sequence participant.</summary>
        internal static bool TryParseTarget(string token, string diagramType, Func<string, bool>? isParticipant, out WalkthroughTarget? target, out string? error)
        {
            target = null;
            error = null;
            token = token.Trim();
            if (token.Length == 0) { error = "empty target."; return false; }
            if (token.Length > 400) { error = "a target is longer than 400 characters."; return false; }
            if (token == "*") { target = WalkthroughTarget.Everything; return true; }

            if (token.Length > 2 && token[1] == ':')
            {
                var prefix = token[0];
                var id = token.Substring(2).Trim();
                switch (prefix)
                {
                    case 'n':
                        if (id.Length == 0) break;
                        target = WalkthroughTarget.ForNode(id);
                        return true;
                    case 's':
                        if (id.Length == 0) break;
                        target = WalkthroughTarget.ForCluster(id);
                        return true;
                    case 'p':
                        if (id.Length == 0) break;
                        target = WalkthroughTarget.ForParticipant(id);
                        return true;
                    case 'm':
                        if (int.TryParse(id, NumberStyles.None, CultureInfo.InvariantCulture, out var number) && number >= 1)
                        {
                            target = WalkthroughTarget.ForMessage(number);
                            return true;
                        }
                        error = $"message \"{Shorten(token)}\" needs a number from 1 (m:1 is the first message).";
                        return false;
                    case 'e':
                        return TryParseEdge(id, diagramType, token, out target, out error);
                }
            }

            if (token.Contains('>')) return TryParseEdge(token, diagramType, token, out target, out error);

            if (diagramType == "sequence" && isParticipant != null && isParticipant(token))
            {
                target = WalkthroughTarget.ForParticipant(token);
                return true;
            }
            target = WalkthroughTarget.ForNode(token);
            return true;
        }

        private static bool TryParseEdge(string text, string diagramType, string token, out WalkthroughTarget? target, out string? error)
        {
            target = null;
            error = null;
            var occurrence = 1;
            var hash = text.LastIndexOf('#');
            var arrow = text.IndexOf('>');
            if (hash > arrow && arrow >= 0)
            {
                if (!int.TryParse(text.Substring(hash + 1), NumberStyles.None, CultureInfo.InvariantCulture, out occurrence) || occurrence < 1 || occurrence > 100_000)
                {
                    error = $"edge \"{Shorten(token)}\" has an invalid #k (use #2 for the second A>B edge).";
                    return false;
                }
                text = text.Substring(0, hash);
            }
            arrow = text.IndexOf('>');
            var from = arrow < 0 ? string.Empty : text.Substring(0, arrow).Trim();
            var to = arrow < 0 ? string.Empty : text.Substring(arrow + 1).Trim();
            if (from.Length == 0 || to.Length == 0 || to.Contains('>'))
            {
                error = $"edge \"{Shorten(token)}\" must be written A>B or A>B#k.";
                return false;
            }
            if (diagramType == "state")
            {
                if (from == "[*]") from = "[*]start";
                if (to == "[*]") to = "[*]end";
            }
            target = WalkthroughTarget.ForEdge(from, to, occurrence);
            return true;
        }

        /// <summary>key=value tokens separated by whitespace; a value may be "quoted" with \" and \\ escapes.</summary>
        internal static IEnumerable<(string Key, string Value, bool HasValue)> Tokenize(string text)
        {
            var i = 0;
            var n = text.Length;
            while (i < n)
            {
                while (i < n && char.IsWhiteSpace(text[i])) i++;
                if (i >= n) yield break;

                var keyStart = i;
                while (i < n && !char.IsWhiteSpace(text[i]) && text[i] != '=') i++;
                var key = text.Substring(keyStart, i - keyStart);
                if (i >= n || text[i] != '=')
                {
                    yield return (key, string.Empty, false);
                    continue;
                }
                i++; // '='
                var value = new StringBuilder();
                while (i < n && !char.IsWhiteSpace(text[i]))
                {
                    if (text[i] == '"')
                    {
                        i++;
                        while (i < n && text[i] != '"')
                        {
                            if (text[i] == '\\' && i + 1 < n && (text[i + 1] == '"' || text[i + 1] == '\\')) i++;
                            value.Append(text[i]);
                            i++;
                        }
                        if (i < n) i++; // closing quote
                    }
                    else
                    {
                        value.Append(text[i]);
                        i++;
                    }
                }
                yield return (key, value.ToString(), true);
            }
        }

        /// <summary><c>%%</c> (after optional whitespace), optional whitespace, <c>@step</c>/<c>@note</c>, then whitespace or the end.</summary>
        internal static bool TryMatchDirective(string? line, out string keyword, out string rest)
        {
            keyword = string.Empty;
            rest = string.Empty;
            if (string.IsNullOrEmpty(line)) return false;
            var i = 0;
            while (i < line.Length && (line[i] == ' ' || line[i] == '\t')) i++;
            if (i + 1 >= line.Length || line[i] != '%' || line[i + 1] != '%') return false;
            i += 2;
            while (i < line.Length && (line[i] == ' ' || line[i] == '\t')) i++;
            if (i >= line.Length || line[i] != '@') return false;
            i++;
            string word;
            if (string.CompareOrdinal(line, i, "step", 0, 4) == 0) word = "step";
            else if (string.CompareOrdinal(line, i, "note", 0, 4) == 0) word = "note";
            else return false;
            i += 4;
            if (i < line.Length && !char.IsWhiteSpace(line[i])) return false;
            keyword = word;
            rest = i < line.Length ? line.Substring(i) : string.Empty;
            return true;
        }

        private static IEnumerable<string> Lines(string? text) => MarkdownFenceScanner.SplitLines(text);

        private static string Shorten(string text) => text.Length <= 60 ? text : text.Substring(0, 59) + "…";
    }

    /// <summary>
    /// What a walkthrough can point at in one diagram: its family, a title and every concrete target
    /// (Mermaid 13 <c>data-ast</c> conventions) in source order. Shared by
    /// <see cref="WalkthroughDirectiveParser"/> (unknown-id warnings, <c>hide</c> after <c>*</c>) and
    /// <see cref="WalkthroughAutoStepper"/>. Reuses the statement parsers read-only; never throws.
    /// </summary>
    internal sealed class WalkthroughDiagramInfo
    {
        private static readonly TimeSpan RegexTimeout = TimeSpan.FromMilliseconds(250);

        private static readonly Regex FrontMatterTitle = new(@"^\s*title\s*:\s*(?<v>.+?)\s*$", RegexOptions.CultureInvariant, RegexTimeout);

        private static readonly Regex AccTitle = new(@"^\s*accTitle\s*:\s*(?<v>.+?)\s*$", RegexOptions.CultureInvariant, RegexTimeout);

        private static readonly Regex HtmlBreak = new(@"<br\s*/?>", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase, RegexTimeout);

        public string Type { get; private set; } = "diagram";

        public string Title { get; private set; } = string.Empty;

        /// <summary>True when the family's ids can be checked (flowchart, sequence, state, ER, class).</summary>
        public bool CanValidate { get; private set; }

        public string[] Lines { get; private set; } = Array.Empty<string>();

        public DiagramBlock? Block { get; private set; }

        /// <summary>Concrete targets in source order (nodes/clusters/participants first-seen, then edges/messages).</summary>
        public List<WalkthroughTarget> Targets { get; } = new();

        /// <summary>Node / participant / cluster id → display label.</summary>
        public Dictionary<string, string> Labels { get; } = new(StringComparer.Ordinal);

        public List<string> Warnings { get; } = new();

        private readonly HashSet<WalkthroughTarget> _known = new();

        public bool IsKnown(WalkthroughTarget target) =>
            target.Kind == WalkthroughTargetKinds.All || !CanValidate || _known.Contains(target);

        public void AddTarget(WalkthroughTarget target)
        {
            if (_known.Add(target)) Targets.Add(target);
        }

        /// <summary>Analyzes <paramref name="diagramSource"/> (one Mermaid diagram, no fences).</summary>
        public static WalkthroughDiagramInfo Analyze(string? diagramSource, int diagramIndex, bool collectTargets = true)
        {
            var info = new WalkthroughDiagramInfo();
            try
            {
                info.Lines = MarkdownFenceScanner.SplitLines(diagramSource);
                info.Block = MermaidElementLocator.EnumerateBlocks(diagramSource, false).FirstOrDefault();
                info.Type = info.Block?.Type ?? "diagram";
                info.Title = FindTitle(info.Lines) ?? $"Diagram {diagramIndex + 1}";
                if (info.Block != null && collectTargets) info.Collect();
            }
            catch (RegexMatchTimeoutException)
            {
                info.Warnings.Add("The diagram took too long to analyze; ids are not checked.");
                info.CanValidate = false;
            }
            catch (Exception)
            {
                info.Warnings.Add("The diagram couldn't be analyzed; ids are not checked.");
                info.CanValidate = false;
            }
            if (string.IsNullOrEmpty(info.Title)) info.Title = $"Diagram {diagramIndex + 1}";
            return info;
        }

        /// <summary>A label cleaned for a title: <c>&lt;br&gt;</c> → space, whitespace collapsed, ≤ <paramref name="max"/> characters.</summary>
        public static string CleanTitle(string? label, int max = 60)
        {
            if (string.IsNullOrWhiteSpace(label)) return string.Empty;
            string text;
            try { text = HtmlBreak.Replace(label, " "); }
            catch (RegexMatchTimeoutException) { text = label; }
            text = string.Join(" ", text.Split(new[] { ' ', '\t', '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries));
            if (text.Length > max)
            {
                var cut = max - 1;
                if (char.IsHighSurrogate(text[cut - 1])) cut--;
                text = text.Substring(0, cut).TrimEnd() + "…";
            }
            return text;
        }

        private static string? FindTitle(string[] lines)
        {
            // Front matter title (only when the first non-blank line is ---)
            var first = Array.FindIndex(lines, l => !string.IsNullOrWhiteSpace(l));
            if (first >= 0 && lines[first].Trim() == "---")
            {
                for (var i = first + 1; i < lines.Length && i < first + 200; i++)
                {
                    if (lines[i].Trim() == "---") break;
                    var match = FrontMatterTitle.Match(lines[i]);
                    if (match.Success) return CleanTitle(Unquote(match.Groups["v"].Value), 120);
                }
            }
            foreach (var line in lines.Take(5000))
            {
                var match = AccTitle.Match(line);
                if (match.Success) return CleanTitle(match.Groups["v"].Value, 120);
            }
            return null;
        }

        private static string Unquote(string value)
        {
            value = value.Trim();
            if (value.Length >= 2 && (value[0] == '"' || value[0] == '\'') && value[^1] == value[0]) value = value.Substring(1, value.Length - 2);
            return value;
        }

        private void Collect()
        {
            var block = Block!;
            switch (Type)
            {
                case "flowchart":
                {
                    var model = FlowchartStatementParser.Parse(Lines, block);
                    if (model == null) return;
                    CanValidate = true;
                    var structure = DrawioFlowchartStructure.Build(model, Lines);
                    foreach (var id in model.NodeIds)
                    {
                        if (model.SubgraphIds.Contains(id)) continue;
                        AddTarget(WalkthroughTarget.ForNode(id));
                        Labels[id] = model.Declarations.TryGetValue(id, out var decl) && !string.IsNullOrWhiteSpace(decl.Label) ? decl.Label! : id;
                    }
                    foreach (var subgraph in structure.Subgraphs)
                    {
                        AddTarget(WalkthroughTarget.ForCluster(subgraph.Id));
                        Labels[subgraph.Id] = string.IsNullOrWhiteSpace(subgraph.Title) ? subgraph.Id : subgraph.Title;
                    }
                    foreach (var id in model.SubgraphIds)
                    {
                        AddTarget(WalkthroughTarget.ForCluster(id));
                        if (!Labels.ContainsKey(id)) Labels[id] = id;
                    }
                    foreach (var edge in model.Edges) AddTarget(WalkthroughTarget.ForEdge(edge.From, edge.To, edge.Occurrence + 1));
                    return;
                }
                case "sequence":
                {
                    var model = SequenceStatementParser.Parse(Lines, block);
                    if (model == null) return;
                    CanValidate = true;
                    foreach (var id in model.ParticipantIds)
                    {
                        AddTarget(WalkthroughTarget.ForParticipant(id));
                        var alias = model.Declarations.FirstOrDefault(d => d.Id == id)?.Alias;
                        Labels[id] = string.IsNullOrWhiteSpace(alias) ? id : alias!;
                    }
                    foreach (var message in model.Messages) AddTarget(WalkthroughTarget.ForMessage(message.Index + 1));
                    return;
                }
                case "state":
                {
                    var model = StateStatementParser.Parse(Lines, block);
                    if (model == null) return;
                    CanValidate = true;
                    foreach (var state in model.States)
                    {
                        var id = MapStateId(model, state.Id);
                        AddTarget(WalkthroughTarget.ForNode(id));
                        Labels[id] = state.IsPseudo ? id : (state.DisplayName ?? state.Id);
                    }
                    var counts = new Dictionary<string, int>(StringComparer.Ordinal);
                    foreach (var transition in model.Transitions)
                    {
                        var from = MapStateId(model, transition.From);
                        var to = MapStateId(model, transition.To);
                        var key = from + ">" + to;
                        counts[key] = counts.TryGetValue(key, out var n) ? n + 1 : 1;
                        AddTarget(WalkthroughTarget.ForEdge(from, to, counts[key]));
                    }
                    return;
                }
                case "er":
                {
                    var model = ErStatementParser.Parse(Lines, block);
                    if (model == null) return;
                    CanValidate = true;
                    foreach (var entity in model.Entities)
                    {
                        AddTarget(WalkthroughTarget.ForNode(entity.Name));
                        Labels[entity.Name] = entity.Name;
                    }
                    foreach (var rel in model.Relationships) AddTarget(WalkthroughTarget.ForEdge(rel.Left, rel.Right, rel.Occurrence + 1));
                    return;
                }
                case "class":
                {
                    var model = ClassStatementParser.Parse(Lines, block);
                    if (model == null) return;
                    CanValidate = true;
                    foreach (var cls in model.Classes)
                    {
                        AddTarget(WalkthroughTarget.ForNode(cls.Name));
                        var label = cls.Declarations.Select(d => d.Label).FirstOrDefault(l => !string.IsNullOrWhiteSpace(l));
                        Labels[cls.Name] = label ?? cls.Name;
                    }
                    foreach (var rel in model.Relationships) AddTarget(WalkthroughTarget.ForEdge(rel.Left, rel.Right, rel.Occurrence + 1));
                    return;
                }
            }
        }

        /// <summary>
        /// Maps a <see cref="StateStatementParser"/> id to the Mermaid 13 <c>data-ast</c> node id:
        /// <c>__start</c> → <c>[*]start</c>, <c>Comp__end</c> → <c>Outer/Comp/[*]end</c> (unverified on Mermaid 13
        /// beyond the renderer's <c>computeLayoutHintFor</c> mapping); other ids are unchanged.
        /// </summary>
        internal static string MapStateId(StateDiagramModel model, string id)
        {
            string? suffix = null;
            if (id.EndsWith(StateStatementParser.StartSuffix, StringComparison.Ordinal)) suffix = "start";
            else if (id.EndsWith(StateStatementParser.EndSuffix, StringComparison.Ordinal)) suffix = "end";
            var node = model.Find(id);
            if (suffix == null || node == null || !node.IsPseudo) return id;

            var composite = id.Substring(0, id.Length - (suffix == "start" ? StateStatementParser.StartSuffix.Length : StateStatementParser.EndSuffix.Length));
            if (composite.Length == 0) return "[*]" + suffix;

            var path = new List<string> { composite };
            var parent = model.Find(composite)?.ParentId;
            var guard = 0;
            while (parent != null && guard++ < StateStatementParser.MaxNesting + 2)
            {
                path.Insert(0, parent);
                parent = model.Find(parent)?.ParentId;
            }
            return string.Join("/", path) + "/[*]" + suffix;
        }

        internal static string Format(double value) => value.ToString("0.##", CultureInfo.InvariantCulture);
    }
}
