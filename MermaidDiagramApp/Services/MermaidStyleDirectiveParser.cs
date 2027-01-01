using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;
using MermaidDiagramApp.Models;

namespace MermaidDiagramApp.Services
{
    /// <summary>
    /// Reads the styling directives of one flowchart block (spec §3.2.3) on top of
    /// <see cref="FlowchartStatementParser"/>: <c>classDef</c>, <c>class</c>, <c>style</c>,
    /// <c>linkStyle</c> (lines of kind <see cref="FlowchartLineKind.Directive"/>), <c>%% @icon</c>
    /// comments and inline <c>A:::cls</c> uses. Style strings split on <c>,</c> outside parentheses
    /// (so <c>rgb(1,2,3)</c> stays one value) and each pair on its first <c>:</c>; unknown pairs are
    /// kept verbatim in <see cref="MermaidStyle.Extra"/>. A trailing <c>;</c> and a trailing
    /// <c>%%</c> comment are tolerated.
    /// </summary>
    internal static class MermaidStyleDirectiveParser
    {
        private static readonly Regex ClassDefLine = new(@"^(?<lead>\s*classDef\s+)(?<names>[^\s]+)(?:\s+(?<style>.*?))?\s*;?\s*$", RegexOptions.Compiled);

        private static readonly Regex ClassLine = new(@"^(?<lead>\s*class\s+)(?<ids>[^\s,]+(?:\s*,\s*[^\s,]+)*)\s+(?<cls>[^\s;]+)\s*;?\s*$", RegexOptions.Compiled);

        private static readonly Regex StyleLine = new(@"^(?<lead>\s*style\s+)(?<id>[^\s]+)(?:\s+(?<style>.*?))?\s*;?\s*$", RegexOptions.Compiled);

        private static readonly Regex LinkStyleLine = new(@"^(?<lead>\s*linkStyle\s+)(?<list>default|\d+(?:\s*,\s*\d+)*)(?:\s+(?<style>.*?))?\s*;?\s*$", RegexOptions.Compiled);

        private static readonly Regex IconLine = new(@"^\s*%%\s*@icon\s+(?<id>[^\s]+)\s+(?<icon>[^\s]+)\s*$", RegexOptions.Compiled);

        /// <summary>The parsed parts of a <c>classDef</c> line (comment removed).</summary>
        internal sealed record ClassDefParts(string Indent, IReadOnlyList<string> Names, string StyleText, string? Comment);

        /// <summary>The parsed parts of a <c>class</c> line (comment removed).</summary>
        internal sealed record ClassParts(string Indent, IReadOnlyList<string> Ids, string ClassName, string? Comment);

        /// <summary>The parsed parts of a <c>style</c> line (comment removed).</summary>
        internal sealed record StyleParts(string Indent, string Id, string StyleText, string? Comment);

        /// <summary>The parsed parts of a <c>linkStyle</c> line; <see cref="Ordinals"/> is null for <c>default</c>.</summary>
        internal sealed record LinkStyleParts(string Indent, IReadOnlyList<int>? Ordinals, string StyleText, string? Comment);

        #region Document

        /// <summary>Every styling directive of <paramref name="model"/>'s block, in source order.</summary>
        public static StyleDocument Parse(FlowchartModel model)
        {
            if (model == null) throw new ArgumentNullException(nameof(model));

            var classDefs = new List<ClassDefDirective>();
            var assignments = new List<ClassAssignDirective>();
            var nodeStyles = new List<NodeStyleDirective>();
            var linkStyles = new List<LinkStyleDirective>();
            var icons = new List<IconDirective>();
            var inline = new List<InlineClassUse>();

            foreach (var line in model.Lines)
            {
                if (line.Kind == FlowchartLineKind.Comment)
                {
                    // Comments before the header are front matter / %%{init}%% lines
                    if (line.Line <= model.Block.HeaderLine) continue;
                    if (TryParseIcon(line.Text, out var iconNode, out var iconId)) icons.Add(new IconDirective(line.Line, iconNode, iconId));
                    continue;
                }
                if (line.Kind != FlowchartLineKind.Directive) continue;

                if (TryParseClassDef(line.Text, out var classDef))
                {
                    classDefs.Add(new ClassDefDirective(line.Line, classDef.Names, ParseStyle(classDef.StyleText)));
                }
                else if (TryParseClass(line.Text, out var assign))
                {
                    assignments.Add(new ClassAssignDirective(line.Line, assign.Ids, assign.ClassName));
                }
                else if (TryParseStyle(line.Text, out var style))
                {
                    nodeStyles.Add(new NodeStyleDirective(line.Line, style.Id, ParseStyle(style.StyleText)));
                }
                else if (TryParseLinkStyle(line.Text, out var linkStyle))
                {
                    linkStyles.Add(new LinkStyleDirective(line.Line, linkStyle.Ordinals, ParseStyle(linkStyle.StyleText)));
                }
            }

            foreach (var statement in model.Statements)
            {
                foreach (var node in statement.Groups.SelectMany(g => g))
                {
                    var className = node.ClassSuffix?.Length > 3 ? node.ClassSuffix.Substring(3).TrimEnd('-') : string.Empty;
                    if (className.Length == 0) continue;
                    inline.Add(new InlineClassUse(statement.Line, node.Id, className));
                }
            }

            return new StyleDocument(model.Block, classDefs, assignments, nodeStyles, linkStyles, icons, inline,
                model.Edges.Count, EdgeStylingUnsupportedReason: null);
        }

        #endregion

        #region Lines

        /// <summary>Splits a directive line into its code and its trailing <c>%%</c> comment (null when none).</summary>
        internal static (string Code, string? Comment) SplitComment(string line)
        {
            var start = FlowchartStatementParser.FindCommentStart(line, Array.Empty<FlowStatement>());
            if (start < 0) return (line, null);
            return (line.Substring(0, start).TrimEnd(), line.Substring(start).TrimEnd());
        }

        /// <summary>Parses <c>classDef a,b fill:…</c>.</summary>
        internal static bool TryParseClassDef(string line, out ClassDefParts parts)
        {
            parts = null!;
            var (code, comment) = SplitComment(line);
            var match = ClassDefLine.Match(code);
            if (!match.Success) return false;
            var names = SplitList(match.Groups["names"].Value);
            if (names.Count == 0) return false;
            parts = new ClassDefParts(Indent(line), names, match.Groups["style"].Value, comment);
            return true;
        }

        /// <summary>Parses <c>class A,B cls</c>.</summary>
        internal static bool TryParseClass(string line, out ClassParts parts)
        {
            parts = null!;
            var (code, comment) = SplitComment(line);
            var match = ClassLine.Match(code);
            if (!match.Success) return false;
            parts = new ClassParts(Indent(line), SplitList(match.Groups["ids"].Value), match.Groups["cls"].Value, comment);
            return true;
        }

        /// <summary>Parses <c>style A fill:…</c>.</summary>
        internal static bool TryParseStyle(string line, out StyleParts parts)
        {
            parts = null!;
            var (code, comment) = SplitComment(line);
            var match = StyleLine.Match(code);
            if (!match.Success) return false;
            parts = new StyleParts(Indent(line), match.Groups["id"].Value, match.Groups["style"].Value, comment);
            return true;
        }

        /// <summary>Parses <c>linkStyle 0,2 …</c> and <c>linkStyle default …</c>.</summary>
        internal static bool TryParseLinkStyle(string line, out LinkStyleParts parts)
        {
            parts = null!;
            var (code, comment) = SplitComment(line);
            var match = LinkStyleLine.Match(code);
            if (!match.Success) return false;
            IReadOnlyList<int>? ordinals = null;
            var list = match.Groups["list"].Value;
            if (list != "default")
            {
                var values = new List<int>();
                foreach (var item in SplitList(list))
                {
                    if (!int.TryParse(item, NumberStyles.None, CultureInfo.InvariantCulture, out var n)) return false;
                    values.Add(n);
                }
                ordinals = values;
            }
            parts = new LinkStyleParts(Indent(line), ordinals, match.Groups["style"].Value, comment);
            return true;
        }

        /// <summary>Parses <c>%% @icon NodeId pack:name</c>.</summary>
        internal static bool TryParseIcon(string line, out string nodeId, out string iconId)
        {
            nodeId = iconId = string.Empty;
            var match = IconLine.Match(line ?? string.Empty);
            if (!match.Success) return false;
            nodeId = match.Groups["id"].Value;
            iconId = match.Groups["icon"].Value;
            return true;
        }

        private static List<string> SplitList(string list) =>
            list.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();

        private static string Indent(string line) => MermaidSourceEditService.LeadingWhitespace(line);

        #endregion

        #region Style strings

        /// <summary>
        /// Parses a CSS-like style string (<c>fill:#f9f,stroke:#333,stroke-width:4px</c>). Keys are
        /// lower-cased and trimmed; <c>fill</c>, <c>stroke</c>, <c>stroke-width</c> (<c>px</c>
        /// optional), <c>stroke-dasharray</c>, <c>color</c>, <c>font-weight</c>, <c>rx</c>/<c>ry</c>
        /// map to <see cref="MermaidStyle"/> (later pairs win); everything else (including
        /// non-numeric widths/radii) goes to <see cref="MermaidStyle.Extra"/> in order.
        /// </summary>
        public static MermaidStyle ParseStyle(string? text)
        {
            string? fill = null, stroke = null, dash = null, color = null, weight = null;
            double? width = null, rx = null, ry = null;
            var extra = new List<KeyValuePair<string, string>>();

            var body = (text ?? string.Empty).Trim();
            while (body.EndsWith(';')) body = body.Substring(0, body.Length - 1).TrimEnd();

            foreach (var raw in SplitOutsideParentheses(body, ','))
            {
                var pair = raw.Trim();
                if (pair.Length == 0) continue;
                var colon = pair.IndexOf(':');
                if (colon < 0)
                {
                    extra.Add(new KeyValuePair<string, string>(pair.ToLowerInvariant(), string.Empty));
                    continue;
                }
                var key = pair.Substring(0, colon).Trim().ToLowerInvariant();
                var value = pair.Substring(colon + 1).Trim();
                switch (key)
                {
                    case "fill": fill = value; break;
                    case "stroke": stroke = value; break;
                    case "stroke-dasharray": dash = value; break;
                    case "color": color = value; break;
                    case "font-weight": weight = value; break;
                    case "stroke-width" when TryParsePixels(value, out var w): width = w; break;
                    case "rx" when TryParsePixels(value, out var x): rx = x; break;
                    case "ry" when TryParsePixels(value, out var y): ry = y; break;
                    default: extra.Add(new KeyValuePair<string, string>(key, value)); break;
                }
            }

            return new MermaidStyle(fill, stroke, width, dash, color, weight, rx ?? ry) { Extra = extra };
        }

        /// <summary>Splits on <paramref name="separator"/> outside parentheses.</summary>
        internal static IReadOnlyList<string> SplitOutsideParentheses(string text, char separator)
        {
            var parts = new List<string>();
            var depth = 0;
            var start = 0;
            for (var i = 0; i < text.Length; i++)
            {
                var c = text[i];
                if (c == '(') depth++;
                else if (c == ')' && depth > 0) depth--;
                else if (c == separator && depth == 0)
                {
                    parts.Add(text.Substring(start, i - start));
                    start = i + 1;
                }
            }
            parts.Add(text.Substring(start));
            return parts;
        }

        /// <summary>Parses <c>4</c>, <c>4.5</c> or <c>4px</c> (invariant culture, non-negative).</summary>
        internal static bool TryParsePixels(string value, out double pixels)
        {
            var text = value.Trim();
            if (text.EndsWith("px", StringComparison.OrdinalIgnoreCase)) text = text.Substring(0, text.Length - 2).TrimEnd();
            return double.TryParse(text, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out pixels)
                && !double.IsInfinity(pixels);
        }

        #endregion
    }
}
