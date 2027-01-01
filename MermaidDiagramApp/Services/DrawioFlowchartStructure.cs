using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace MermaidDiagramApp.Services
{
    /// <summary>A flowchart subgraph: id, title, parent subgraph id (null at top level), inner <c>direction</c> and depth.</summary>
    internal sealed record FlowSubgraphInfo(string Id, string Title, string? ParentId, string? Direction, int Depth, int Order);

    /// <summary>A <c>click</c> line: <paramref name="Href"/> for links, <paramref name="IsCallback"/> for <c>call</c>/callback forms.</summary>
    internal sealed record FlowClickInfo(string NodeId, string? Href, string? Tooltip, bool IsCallback);

    /// <summary>Arrow heads and line kind of one flowchart link token: <paramref name="Line"/> is <c>solid</c>, <c>dotted</c>, <c>thick</c> or <c>invisible</c>; heads are <c>arrow</c>, <c>circle</c>, <c>cross</c> or null.</summary>
    internal sealed record FlowLinkShape(string Line, string? StartHead, string? EndHead);

    /// <summary>
    /// Everything <see cref="FlowchartStatementParser"/> does not model but draw.io export needs:
    /// the header direction, subgraph titles/nesting/directions, node membership, node labels and
    /// shapes (including <c>@{ shape, label }</c>), link arrow shapes and <c>click</c> lines.
    /// Membership follows Mermaid: a node belongs to the innermost subgraph it is first mentioned in
    /// (a node first used at top level and then mentioned inside a subgraph moves into it).
    /// </summary>
    internal sealed class DrawioFlowchartStructure
    {
        private static readonly Regex HeaderDirection = new(@"^\s*(?:graph|flowchart|flowchart-elk)\s+(?<dir>TB|TD|BT|LR|RL)\b", RegexOptions.Compiled | RegexOptions.IgnoreCase);

        private static readonly Regex DirectionLine = new(@"^\s*direction\s+(?<dir>TB|TD|BT|LR|RL)\s*;?\s*(?:%%.*)?$", RegexOptions.Compiled);

        private static readonly Regex SubgraphBracket = new(@"^\s*subgraph\s+(?<id>[^\s\[""]+)\s*\[\s*(?:""(?<qt>[^""]*)""|(?<t>[^\]]*))\s*\]", RegexOptions.Compiled);

        private static readonly Regex SubgraphPlain = new(@"^\s*subgraph\s+(?:""(?<qt>[^""]*)""|(?<t>[^%;]*?))\s*;?\s*(?:%%.*)?$", RegexOptions.Compiled);

        private static readonly Regex ClickHref = new(@"^\s*click\s+(?<id>[^\s]+)\s+(?:href\s+)?""(?<url>[^""]*)""(?:\s+""(?<tip>[^""]*)"")?(?:\s+_(?:blank|self|parent|top))?\s*;?\s*$", RegexOptions.Compiled);

        private static readonly Regex ClickCall = new(@"^\s*click\s+(?<id>[^\s]+)\s+(?:call\s+|callback\b|[A-Za-z_]\w*\s*(?:\(|$|\s))", RegexOptions.Compiled);

        private static readonly Regex AttributePair = new(@"(?<k>[A-Za-z]+)\s*:\s*(?:""(?<qv>[^""]*)""|(?<v>[^,}]+))", RegexOptions.Compiled);

        public string Direction { get; private set; } = "TD";

        public bool HasExplicitDirection { get; private set; }

        /// <summary>Subgraphs in source order.</summary>
        public List<FlowSubgraphInfo> Subgraphs { get; } = new();

        /// <summary>Node id → subgraph id (only nodes inside a subgraph).</summary>
        public Dictionary<string, string> Membership { get; } = new(StringComparer.Ordinal);

        public List<FlowClickInfo> Clicks { get; } = new();

        public static DrawioFlowchartStructure Build(FlowchartModel model, string[] lines)
        {
            var result = new DrawioFlowchartStructure();
            if (model.Block.HeaderLine > 0 && model.Block.HeaderLine <= lines.Length)
            {
                var header = HeaderDirection.Match(lines[model.Block.HeaderLine - 1]);
                if (header.Success)
                {
                    result.Direction = NormalizeDirection(header.Groups["dir"].Value);
                    result.HasExplicitDirection = true;
                }
            }

            var stack = new Stack<string>();
            var directions = new Dictionary<string, string>(StringComparer.Ordinal);
            var raw = new List<(string Id, string Title, string? Parent, int Depth)>();
            var seenIds = new HashSet<string>(StringComparer.Ordinal);
            var statementsByLine = model.Statements.GroupBy(s => s.Line).ToDictionary(g => g.Key, g => g.ToList());

            foreach (var line in model.Lines)
            {
                switch (line.Kind)
                {
                    case FlowchartLineKind.SubgraphStart:
                    {
                        var (id, title) = ParseSubgraph(line.Text);
                        if (id.Length == 0) id = "subgraph" + (raw.Count + 1);
                        var unique = id;
                        var n = 2;
                        while (!seenIds.Add(unique)) unique = id + "~" + n++;
                        raw.Add((unique, title, stack.Count > 0 ? stack.Peek() : null, stack.Count));
                        stack.Push(unique);
                        break;
                    }
                    case FlowchartLineKind.SubgraphEnd:
                        if (stack.Count > 0) stack.Pop();
                        break;
                    case FlowchartLineKind.Directive:
                    {
                        var direction = DirectionLine.Match(line.Text);
                        if (direction.Success && stack.Count > 0) directions[stack.Peek()] = NormalizeDirection(direction.Groups["dir"].Value);
                        var click = ParseClick(line.Text);
                        if (click != null) result.Clicks.Add(click);
                        break;
                    }
                }

                if (stack.Count > 0 && statementsByLine.TryGetValue(line.Line, out var statements))
                {
                    foreach (var statement in statements)
                    {
                        foreach (var node in statement.Groups.SelectMany(g => g))
                        {
                            if (model.SubgraphIds.Contains(node.Id) || seenIds.Contains(node.Id)) continue;
                            if (!result.Membership.ContainsKey(node.Id)) result.Membership[node.Id] = stack.Peek();
                        }
                    }
                }
            }

            for (var i = 0; i < raw.Count; i++)
            {
                var (id, title, parent, depth) = raw[i];
                directions.TryGetValue(id, out var direction);
                result.Subgraphs.Add(new FlowSubgraphInfo(id, title, parent, direction, depth, i));
            }
            return result;
        }

        /// <summary>The subgraph id and title of a <c>subgraph …</c> line.</summary>
        internal static (string Id, string Title) ParseSubgraph(string line)
        {
            var bracket = SubgraphBracket.Match(line);
            if (bracket.Success)
            {
                var title = bracket.Groups["qt"].Success ? bracket.Groups["qt"].Value : bracket.Groups["t"].Value.Trim();
                return (bracket.Groups["id"].Value, title);
            }
            var plain = SubgraphPlain.Match(line);
            if (plain.Success)
            {
                var title = plain.Groups["qt"].Success ? plain.Groups["qt"].Value : plain.Groups["t"].Value.Trim();
                return (title, title);
            }
            return (string.Empty, string.Empty);
        }

        internal static FlowClickInfo? ParseClick(string line)
        {
            var href = ClickHref.Match(line);
            if (href.Success)
            {
                return new FlowClickInfo(href.Groups["id"].Value, href.Groups["url"].Value,
                    href.Groups["tip"].Success ? href.Groups["tip"].Value : null, false);
            }
            var call = ClickCall.Match(line);
            return call.Success ? new FlowClickInfo(call.Groups["id"].Value, null, null, true) : null;
        }

        /// <summary><c>TD</c> → <c>TB</c> is not applied: Mermaid treats both the same, the writer keeps <c>TD</c>.</summary>
        internal static string NormalizeDirection(string value)
        {
            var upper = value.ToUpperInvariant();
            return upper is "TB" or "TD" or "BT" or "LR" or "RL" ? upper : "TD";
        }

        /// <summary>The <c>shape</c> and <c>label</c> of a Mermaid 11 <c>@{ … }</c> block (either may be null).</summary>
        internal static (string? Shape, string? Label) ParseAttributes(string? attributes)
        {
            if (string.IsNullOrEmpty(attributes)) return (null, null);
            string? shape = null, label = null;
            foreach (Match pair in AttributePair.Matches(attributes))
            {
                var key = pair.Groups["k"].Value;
                var value = pair.Groups["qv"].Success ? pair.Groups["qv"].Value : pair.Groups["v"].Value.Trim();
                if (key.Equals("shape", StringComparison.OrdinalIgnoreCase)) shape = value.ToLowerInvariant();
                else if (key.Equals("label", StringComparison.OrdinalIgnoreCase)) label = value;
            }
            return (shape, label);
        }

        /// <summary>Line kind and heads of a link token (<c>--></c>, <c>-.-</c>, <c>==>|x|</c>, <c>-- x --o</c>, <c>&lt;--></c>, <c>~~~</c>).</summary>
        internal static FlowLinkShape ParseLink(string text)
        {
            var token = text ?? string.Empty;
            var pipe = token.IndexOf('|');
            if (pipe >= 0) token = token.Substring(0, pipe);
            token = token.Trim();

            if (token.Contains("~~~", StringComparison.Ordinal)) return new FlowLinkShape("invisible", null, null);

            // "-- text -->": keep only the arrow tail after the text
            var tail = token;
            var textLink = Regex.Match(token, @"^(?:--|==|-\.)(?![-=.>])\s*.+?\s*(?<tail>(?:-{2,}|={2,}|\.+-)(?:>|[ox])?)$");
            var head = token;
            if (textLink.Success)
            {
                tail = textLink.Groups["tail"].Value;
                head = token.Substring(0, 2);
            }

            var line = token.Contains('=') ? "thick" : (token.Contains("-.", StringComparison.Ordinal) || token.Contains(".-", StringComparison.Ordinal)) ? "dotted" : "solid";
            string? end = tail.Length > 0 ? tail[^1] switch { '>' => "arrow", 'o' => "circle", 'x' => "cross", _ => null } : null;
            string? start = head.StartsWith('<') ? "arrow" : null;
            return new FlowLinkShape(line, start, end);
        }
    }
}
