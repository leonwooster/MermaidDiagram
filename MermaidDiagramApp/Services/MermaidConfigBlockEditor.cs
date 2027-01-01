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
    /// A managed layout value to write: <see cref="Text"/> is the invariant scalar (<c>50</c>,
    /// <c>12.5</c>, <c>dagre</c>); numbers are written bare in YAML and JSON5, strings bare in YAML
    /// and single-quoted in <c>%%{init}%%</c>.
    /// </summary>
    internal sealed record ManagedConfigValue(string Text, bool IsNumber)
    {
        public static ManagedConfigValue Number(double value) => new(value.ToString(CultureInfo.InvariantCulture), true);

        public static ManagedConfigValue String(string value) => new(value, false);
    }

    /// <summary>
    /// The managed layout keys as read from a diagram (null = absent): <c>config.layout</c> and
    /// <c>config.flowchart.{nodeSpacing, rankSpacing, diagramPadding, curve}</c>. Numbers that don't
    /// parse are reported as absent in the numeric slot and verbatim in <see cref="Raw"/>.
    /// </summary>
    internal sealed record ManagedLayoutSettings(string? Layout, double? NodeSpacing, double? RankSpacing, double? DiagramPadding, string? Curve)
    {
        public IReadOnlyDictionary<string, string> Raw { get; init; } = new Dictionary<string, string>();
    }

    /// <summary>
    /// Writes Mermaid layout config safely (spec §3.2.7). Front matter (<c>---</c> … <c>---</c> as the
    /// first non-blank lines of the block) is edited with a YAML <b>subset</b> editor that touches
    /// only <c>config.layout</c> and <c>config.flowchart.{nodeSpacing, rankSpacing, diagramPadding,
    /// curve}</c> and leaves every other line byte-identical; flow style, anchors/aliases, tags,
    /// multi-document markers and tab indentation are refused. An existing <c>%%{init: …}%%</c>
    /// directive is read with a lenient JSON5-subset reader and re-serialized (single quotes, other
    /// keys kept in order) only when it round-trips. Without either, front matter is created at the
    /// top of the block content. The header direction (<c>flowchart|graph DIR</c>) is replaced or appended.
    /// All operations add to a <see cref="SingleSourceEditPlan"/> so the caller emits one <see cref="SourceEdit"/>.
    /// </summary>
    internal static class MermaidConfigBlockEditor
    {
        public const string UnsupportedYamlMessage = "The front matter uses YAML this editor doesn't change safely";
        public const string UnreadableInitMessage = "The %%{init}%% directive couldn't be read. Fix or remove it first.";
        public const string MultipleInitMessage = "The diagram has more than one %%{init}%% directive. Merge them first.";
        /// <summary>Front matter config edited while an unreadable / repeated init directive may still override it.</summary>
        public const string FrontMatterKeptWarning = "The %%{init}%% directive was kept; it may override the front matter config";

        /// <summary>Both exist and the readable init directive (which wins in Mermaid 13, R7) was edited.</summary>
        public const string BothPresentWarning = "Changed the %%{init}%% directive, which overrides the front matter config";

        public const string LayoutKey = "layout";
        public const string FlowchartKey = "flowchart";

        /// <summary>The managed <c>flowchart.*</c> keys, in the order they are written.</summary>
        public static readonly IReadOnlyList<string> FlowchartKeys = new[] { "nodeSpacing", "rankSpacing", "diagramPadding", "curve" };

        private static readonly Regex InitStart = new(@"^\s*%%\{\s*(?:init|initialize)\s*:", RegexOptions.Compiled);

        private static readonly Regex InitWhole = new(@"^\s*%%\{\s*(?<kw>init|initialize)\s*:(?<body>.*)\}%%\s*\z", RegexOptions.Compiled | RegexOptions.Singleline);

        private static readonly Regex Header = new(
            @"^(?<lead>\s*(?:flowchart-elk|flowchart|graph))(?<dir>[ \t]+(?:TD|TB|BT|RL|LR)(?![A-Za-z0-9_\-]))?(?<rest>.*)\z",
            RegexOptions.Compiled | RegexOptions.IgnoreCase);

        #region Scanning

        /// <summary>Front matter and <c>%%{init}%%</c> line ranges of a block (1-based, 0 when absent).</summary>
        internal sealed record ConfigRegions(int FrontMatterStart, int FrontMatterEnd, int InitStart, int InitEnd, int InitCount);

        /// <summary>Finds the front matter (first non-blank lines of the block) and the init directive(s) before the header.</summary>
        internal static ConfigRegions Scan(string[] lines, DiagramBlock block)
        {
            int fmStart = 0, fmEnd = 0, initStart = 0, initEnd = 0, initCount = 0;
            var last = System.Math.Min(block.HeaderLine > 0 ? block.HeaderLine - 1 : block.ContentEndLine, lines.Length);
            var i = block.ContentStartLine;
            while (i <= last && string.IsNullOrWhiteSpace(lines[i - 1])) i++;
            if (i <= last && lines[i - 1].Trim() == "---")
            {
                var close = i + 1;
                while (close <= last && lines[close - 1].Trim() != "---") close++;
                if (close <= last)
                {
                    fmStart = i;
                    fmEnd = close;
                    i = close + 1;
                }
            }

            for (; i <= last; i++)
            {
                var trimmed = lines[i - 1].TrimStart();
                if (!trimmed.StartsWith("%%{", StringComparison.Ordinal)) continue;
                var end = i;
                while (end <= last && !lines[end - 1].Contains("}%%", StringComparison.Ordinal)) end++;
                if (end > last) end = last;
                if (InitStart.IsMatch(lines[i - 1]))
                {
                    initCount++;
                    if (initCount == 1) { initStart = i; initEnd = end; }
                }
                i = end;
            }
            return new ConfigRegions(fmStart, fmEnd, initStart, initEnd, initCount);
        }

        /// <summary>
        /// Where the block's layout config lives (§3.2.6 <c>FindConfig</c>): front matter with
        /// <c>config:</c> (preferred), an init directive (also when front matter exists without
        /// <c>config:</c>, and when both exist: Mermaid 13 lets a readable <c>%%{init}%%</c> override the
        /// front matter config, verified by Chrome QA R7), front matter without config, nothing, or
        /// <see cref="LayoutConfigKind.Unsupported"/> with the reason.
        /// </summary>
        internal static LayoutConfigLocation Locate(string[] lines, DiagramBlock block)
        {
            if (block.HeaderLine <= 0) return new LayoutConfigLocation(LayoutConfigKind.Unsupported, 0, 0, "The diagram has no header line.");
            var regions = Scan(lines, block);

            if (regions.FrontMatterStart > 0)
            {
                var yaml = YamlFrontMatter.Parse(lines, regions.FrontMatterStart, regions.FrontMatterEnd);
                if (yaml.Error != null) return new LayoutConfigLocation(LayoutConfigKind.Unsupported, regions.FrontMatterStart, regions.FrontMatterEnd, yaml.Error);
                if (yaml.FindRootKey("config") != null)
                {
                    // R7: a single readable init directive wins over front matter config in Mermaid 13
                    if (regions.InitCount == 1 && TryReadInit(lines, regions, out _, out _))
                        return new LayoutConfigLocation(LayoutConfigKind.InitDirective, regions.InitStart, regions.InitEnd, null);
                    return new LayoutConfigLocation(LayoutConfigKind.FrontMatterConfig, regions.FrontMatterStart, regions.FrontMatterEnd, null);
                }
                if (regions.InitCount == 0)
                    return new LayoutConfigLocation(LayoutConfigKind.FrontMatterNoConfig, regions.FrontMatterStart, regions.FrontMatterEnd, null);
            }

            if (regions.InitCount > 1) return new LayoutConfigLocation(LayoutConfigKind.Unsupported, regions.InitStart, regions.InitEnd, MultipleInitMessage);
            if (regions.InitCount == 1)
            {
                return TryReadInit(lines, regions, out _, out _)
                    ? new LayoutConfigLocation(LayoutConfigKind.InitDirective, regions.InitStart, regions.InitEnd, null)
                    : new LayoutConfigLocation(LayoutConfigKind.Unsupported, regions.InitStart, regions.InitEnd, UnreadableInitMessage);
            }
            return new LayoutConfigLocation(LayoutConfigKind.None, 0, 0, null);
        }

        #endregion

        #region Reading

        /// <summary>The managed keys where <see cref="Locate"/> points; all null for None / FrontMatterNoConfig / Unsupported.</summary>
        internal static ManagedLayoutSettings ReadSettings(string[] lines, DiagramBlock block)
        {
            var empty = new ManagedLayoutSettings(null, null, null, null, null);
            var location = Locate(lines, block);
            var regions = Scan(lines, block);
            var raw = new Dictionary<string, string>(StringComparer.Ordinal);

            if (location.Kind == LayoutConfigKind.FrontMatterConfig)
            {
                var yaml = YamlFrontMatter.Parse(lines, regions.FrontMatterStart, regions.FrontMatterEnd);
                var config = yaml.FindRootKey("config");
                if (config == null) return empty;
                var layout = yaml.FindChild(config, LayoutKey);
                if (layout != null) raw[LayoutKey] = layout.Scalar;
                var flowchart = yaml.FindChild(config, FlowchartKey);
                if (flowchart != null)
                {
                    foreach (var key in FlowchartKeys)
                    {
                        var child = yaml.FindChild(flowchart, key);
                        if (child != null) raw[key] = child.Scalar;
                    }
                }
            }
            else if (location.Kind == LayoutConfigKind.InitDirective)
            {
                if (!TryReadInit(lines, regions, out _, out var root)) return empty;
                if (root!.Get(LayoutKey) is Json5Scalar layout) raw[LayoutKey] = layout.Value;
                if (root.Get(FlowchartKey) is Json5Object flowchart)
                {
                    foreach (var key in FlowchartKeys)
                    {
                        if (flowchart.Get(key) is Json5Scalar value) raw[key] = value.Value;
                    }
                }
            }
            else
            {
                return empty;
            }

            static double? Num(Dictionary<string, string> map, string key) =>
                map.TryGetValue(key, out var text) && double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var n) ? n : null;
            static string? Str(Dictionary<string, string> map, string key) => map.TryGetValue(key, out var text) ? text : null;

            return new ManagedLayoutSettings(Str(raw, LayoutKey), Num(raw, "nodeSpacing"), Num(raw, "rankSpacing"), Num(raw, "diagramPadding"), Str(raw, "curve"))
            {
                Raw = raw
            };
        }

        /// <summary>The header direction normalized to upper case with <c>TD</c> read as <c>TB</c>; null when the header has none.</summary>
        internal static string? ReadDirection(string headerLine)
        {
            var match = Header.Match(headerLine ?? string.Empty);
            if (!match.Success || !match.Groups["dir"].Success) return null;
            var dir = match.Groups["dir"].Value.Trim().ToUpperInvariant();
            return dir == "TD" ? "TB" : dir;
        }

        #endregion

        #region Writing

        /// <summary>
        /// Plans the managed keys: a non-null value is set, a null value is removed (and a
        /// <c>flowchart:</c> / <c>config:</c> mapping / front matter / init directive left empty by
        /// removals is removed too). False with <paramref name="error"/> when the config can't be
        /// edited safely. <paramref name="warning"/> is set when both front matter config and an init
        /// directive exist (the init directive is edited because it wins, R7; an unreadable or repeated
        /// init leaves the front matter as the edit target).
        /// </summary>
        internal static bool TryPlanSettings(string[] lines, DiagramBlock block, IReadOnlyDictionary<string, ManagedConfigValue?> desired,
                                             SingleSourceEditPlan plan, out string? warning, out string? error)
        {
            warning = null;
            error = null;
            var location = Locate(lines, block);
            var regions = Scan(lines, block);
            var anySet = desired.Values.Any(v => v != null);

            switch (location.Kind)
            {
                case LayoutConfigKind.Unsupported:
                    error = location.Reason;
                    return false;

                case LayoutConfigKind.FrontMatterConfig:
                case LayoutConfigKind.FrontMatterNoConfig:
                {
                    var yaml = YamlFrontMatter.Parse(lines, regions.FrontMatterStart, regions.FrontMatterEnd);
                    if (!yaml.TryPlan(desired, plan, out error)) return false;
                    if (location.Kind == LayoutConfigKind.FrontMatterConfig && regions.InitCount > 0) warning = FrontMatterKeptWarning;
                    return true;
                }

                case LayoutConfigKind.InitDirective:
                    if (!TryPlanInit(lines, regions, desired, plan, out error)) return false;
                    if (regions.FrontMatterStart > 0 && YamlFrontMatter.Parse(lines, regions.FrontMatterStart, regions.FrontMatterEnd).FindRootKey("config") != null)
                        warning = BothPresentWarning;
                    return true;

                default:
                {
                    if (!anySet) return true;
                    var indent = block.IsMarkdownFence ? MermaidSourceEditService.LeadingWhitespace(lines[block.FenceLine - 1]) : string.Empty;
                    var created = new List<string> { "---", "config:" };
                    created.AddRange(YamlFrontMatter.RenderConfigChildren(desired, "  ", "  ", includeLayout: true));
                    created.Add("---");
                    foreach (var line in created) plan.InsertBefore(block.ContentStartLine, indent + line);
                    return true;
                }
            }
        }

        /// <summary>Replaces (or appends) the header direction; a trailing <c>;</c>, statements or comment are kept. Null direction = no change.</summary>
        internal static bool TryPlanDirection(string[] lines, DiagramBlock block, string? direction, SingleSourceEditPlan plan)
        {
            if (direction == null) return true;
            var headerText = plan.Current(block.HeaderLine) ?? lines[block.HeaderLine - 1];
            var match = Header.Match(headerText);
            if (!match.Success) return false;
            var wanted = direction.ToUpperInvariant();
            var current = ReadDirection(headerText);
            if (current == (wanted == "TD" ? "TB" : wanted)) return true;

            var rest = match.Groups["rest"].Value;
            var separator = match.Groups["dir"].Success ? match.Groups["dir"].Value.Substring(0, match.Groups["dir"].Value.Length - match.Groups["dir"].Value.TrimStart().Length) : " ";
            plan.Replace(block.HeaderLine, match.Groups["lead"].Value + separator + wanted + rest);
            return true;
        }

        #endregion

        #region Init directive

        private static bool TryReadInit(string[] lines, ConfigRegions regions, out string keyword, out Json5Object? root)
        {
            keyword = "init";
            root = null;
            if (regions.InitStart <= 0) return false;
            var text = string.Join("\n", lines.Skip(regions.InitStart - 1).Take(regions.InitEnd - regions.InitStart + 1));
            var match = InitWhole.Match(text);
            if (!match.Success) return false;
            keyword = match.Groups["kw"].Value;
            if (!Json5Subset.TryParse(match.Groups["body"].Value, out var node) || node is not Json5Object obj) return false;
            if (!Json5Subset.RoundTrips(obj)) return false;
            root = obj;
            return true;
        }

        private static bool TryPlanInit(string[] lines, ConfigRegions regions, IReadOnlyDictionary<string, ManagedConfigValue?> desired, SingleSourceEditPlan plan, out string? error)
        {
            error = null;
            if (!TryReadInit(lines, regions, out var keyword, out var root))
            {
                error = UnreadableInitMessage;
                return false;
            }
            var updated = (Json5Object)root!.Clone();

            if (desired.TryGetValue(LayoutKey, out var layout)) Set(updated, LayoutKey, layout);

            var flowchartKeys = FlowchartKeys.Where(desired.ContainsKey).ToList();
            if (flowchartKeys.Count > 0)
            {
                var existing = updated.Get(FlowchartKey);
                if (existing != null && existing is not Json5Object)
                {
                    error = UnreadableInitMessage;
                    return false;
                }
                var flowchart = (Json5Object?)existing;
                var anySet = flowchartKeys.Any(k => desired[k] != null);
                if (flowchart == null && anySet)
                {
                    flowchart = new Json5Object();
                    updated.Members.Add(new KeyValuePair<string, Json5Node>(FlowchartKey, flowchart));
                }
                if (flowchart != null)
                {
                    foreach (var key in flowchartKeys) Set(flowchart, key, desired[key]);
                    if (flowchart.Members.Count == 0) updated.Remove(FlowchartKey);
                }
            }

            if (Json5Subset.TreeEquals(updated, root)) return true;

            var indent = MermaidSourceEditService.LeadingWhitespace(lines[regions.InitStart - 1]);
            if (updated.Members.Count == 0)
            {
                for (var line = regions.InitStart; line <= regions.InitEnd; line++) plan.Delete(line);
                return true;
            }
            plan.Replace(regions.InitStart, indent + "%%{" + keyword + ": " + Json5Subset.Serialize(updated) + "}%%");
            for (var line = regions.InitStart + 1; line <= regions.InitEnd; line++) plan.Delete(line);
            return true;
        }

        /// <summary>Sets (keeping the member's position) or removes a scalar; an equal value is left as written.</summary>
        private static void Set(Json5Object obj, string key, ManagedConfigValue? value)
        {
            if (value == null)
            {
                obj.Remove(key);
                return;
            }
            var current = obj.Get(key);
            if (current is Json5Scalar scalar && ScalarEquals(scalar.Value, value)) return;
            Json5Node node = value.IsNumber ? new Json5Scalar(value.Text, Json5ScalarKind.Number) : new Json5Scalar(value.Text, Json5ScalarKind.String);
            var index = obj.Members.FindIndex(m => m.Key == key);
            if (index >= 0) obj.Members[index] = new KeyValuePair<string, Json5Node>(key, node);
            else obj.Members.Add(new KeyValuePair<string, Json5Node>(key, node));
        }

        /// <summary>Numbers compare numerically (<c>50</c> = <c>50.0</c>), strings ordinally.</summary>
        internal static bool ScalarEquals(string? existing, ManagedConfigValue wanted)
        {
            if (existing == null) return false;
            if (wanted.IsNumber)
            {
                return double.TryParse(existing, NumberStyles.Float, CultureInfo.InvariantCulture, out var a)
                    && double.TryParse(wanted.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out var b)
                    && System.Math.Abs(a - b) < 1e-9;
            }
            return string.Equals(existing, wanted.Text, StringComparison.Ordinal);
        }

        #endregion
    }

    #region YAML subset

    /// <summary>
    /// A line model of a YAML front matter block: block mappings indented with spaces, plain or
    /// quoted scalars, comments, blank lines and block scalars (<c>|</c> / <c>&gt;</c>) outside the
    /// managed paths. Anything it can't reason about sets <see cref="Error"/>.
    /// </summary>
    internal sealed class YamlFrontMatter
    {
        internal enum Kind { Blank, Comment, Key, ListItem, Content }

        internal sealed record Line(int Number, string Raw, int Indent, Kind Kind, string? Key, string Value, string? Comment, int ColonIndex)
        {
            /// <summary>The value unquoted (quotes removed; <c>''</c> inside single quotes unescaped).</summary>
            public string Scalar => YamlFrontMatter.Unquote(Value);
        }

        private static readonly Regex KeyLine = new(@"^(?<key>""[^""]*""|'[^']*'|[A-Za-z0-9_$][^:#]*?)\s*:(?=\s|\z)", RegexOptions.Compiled);

        private static readonly Regex BlockScalar = new(@"^[|>][+-]?[0-9]?[+-]?\z", RegexOptions.Compiled);

        private readonly List<Line> _lines;
        private readonly int _open;
        private readonly int _close;
        private readonly int _rootIndent;
        private readonly int _unit;

        public string? Error { get; }

        private YamlFrontMatter(List<Line> lines, int open, int close, string? error)
        {
            _lines = lines;
            _open = open;
            _close = close;
            Error = error;
            var keys = lines.Where(l => l.Kind is Kind.Key).ToList();
            _rootIndent = keys.Count > 0 ? keys.Min(l => l.Indent) : 0;
            var deeper = lines.Where(l => l.Kind is Kind.Key or Kind.ListItem && l.Indent > _rootIndent).Select(l => l.Indent - _rootIndent).ToList();
            _unit = deeper.Count > 0 ? deeper.Min() : 2;
        }

        /// <summary>The detected indentation unit (2 when the front matter is flat).</summary>
        public int IndentUnit => _unit;

        /// <summary>Parses the body between the <paramref name="open"/> and <paramref name="close"/> delimiter lines (1-based).</summary>
        public static YamlFrontMatter Parse(string[] lines, int open, int close)
        {
            var result = new List<Line>();
            string? error = null;
            var scalarIndent = -1;

            for (var number = open + 1; number < close; number++)
            {
                var raw = lines[number - 1];
                var trimmed = raw.Trim();
                var leading = raw.Length - raw.TrimStart().Length;
                if (raw.Substring(0, leading).Contains('\t')) error ??= MermaidConfigBlockEditor.UnsupportedYamlMessage;
                var indent = leading;

                if (trimmed.Length == 0) { result.Add(new Line(number, raw, indent, Kind.Blank, null, string.Empty, null, -1)); continue; }
                if (scalarIndent >= 0 && indent > scalarIndent) { result.Add(new Line(number, raw, indent, Kind.Content, null, string.Empty, null, -1)); continue; }
                scalarIndent = -1;

                if (trimmed.StartsWith('#')) { result.Add(new Line(number, raw, indent, Kind.Comment, null, string.Empty, trimmed, -1)); continue; }
                if (trimmed == "..." || trimmed == "---" || trimmed.StartsWith('%') || trimmed.StartsWith('?') || trimmed.StartsWith('!'))
                {
                    error ??= MermaidConfigBlockEditor.UnsupportedYamlMessage;
                    result.Add(new Line(number, raw, indent, Kind.Content, null, string.Empty, null, -1));
                    continue;
                }

                if (trimmed == "-" || trimmed.StartsWith("- ", StringComparison.Ordinal))
                {
                    var item = trimmed.Substring(1).Trim();
                    if (item.StartsWith('&') || item.StartsWith('*') || item.StartsWith('!')) error ??= MermaidConfigBlockEditor.UnsupportedYamlMessage;
                    result.Add(new Line(number, raw, indent, Kind.ListItem, null, item, null, -1));
                    continue;
                }

                var match = KeyLine.Match(raw.Substring(indent));
                if (!match.Success)
                {
                    result.Add(new Line(number, raw, indent, Kind.Content, null, string.Empty, null, -1));
                    continue;
                }

                var key = Unquote(match.Groups["key"].Value.Trim());
                var colon = indent + match.Length - 1;
                var (value, comment, closed) = SplitValue(raw.Substring(colon + 1));
                if (!closed || key == "<<" || value.StartsWith('&') || value.StartsWith('*') || value.StartsWith('!'))
                    error ??= MermaidConfigBlockEditor.UnsupportedYamlMessage;
                if (BlockScalar.IsMatch(value)) scalarIndent = indent;
                result.Add(new Line(number, raw, indent, Kind.Key, key, value, comment, colon));
            }

            var doc = new YamlFrontMatter(result, open, close, error);
            if (doc.Error == null) return doc.ValidateConfigSubtree();
            return doc;
        }

        /// <summary>Flow style, list items or unparsed lines under <c>config:</c> (or a junk top-level line) make the front matter unsupported.</summary>
        private YamlFrontMatter ValidateConfigSubtree()
        {
            if (_lines.Any(l => l.Kind == Kind.Content && l.Indent <= _rootIndent && !IsInsideBlockScalar(l)))
                return new YamlFrontMatter(_lines, _open, _close, MermaidConfigBlockEditor.UnsupportedYamlMessage);

            var config = FindRootKey("config");
            if (config == null) return this;
            var subtree = Subtree(config).Prepend(config).ToList();
            foreach (var line in subtree)
            {
                var flow = line.Kind == Kind.Key && (line.Value.StartsWith('{') || line.Value.StartsWith('['));
                var scalarMapping = (line == config || line.Key == MermaidConfigBlockEditor.FlowchartKey && line.Indent == ChildIndent(config))
                    && line.Kind == Kind.Key && line.Value.Length > 0;
                if (flow || scalarMapping || line.Kind == Kind.ListItem && IsManagedParent(line) || line.Kind == Kind.Content && !IsInsideBlockScalar(line))
                    return new YamlFrontMatter(_lines, _open, _close, MermaidConfigBlockEditor.UnsupportedYamlMessage);
            }
            return this;
        }

        private bool IsManagedParent(Line item)
        {
            var parent = ParentOf(item);
            return parent != null && (parent.Key == "config" && parent.Indent == _rootIndent || parent.Key == MermaidConfigBlockEditor.FlowchartKey);
        }

        private bool IsInsideBlockScalar(Line line)
        {
            var parent = ParentOf(line);
            return parent != null && parent.Kind == Kind.Key && BlockScalar.IsMatch(parent.Value);
        }

        private Line? ParentOf(Line line)
        {
            var index = _lines.IndexOf(line);
            for (var i = index - 1; i >= 0; i--)
            {
                var candidate = _lines[i];
                if (candidate.Kind is Kind.Key or Kind.ListItem && candidate.Indent < line.Indent) return candidate;
            }
            return null;
        }

        #region Navigation

        public Line? FindRootKey(string key) =>
            _lines.FirstOrDefault(l => l.Kind == Kind.Key && l.Indent == _rootIndent && l.Key == key);

        /// <summary>The lines after <paramref name="parent"/> that belong to it (deeper indentation; blank/comment lines in between).</summary>
        private IEnumerable<Line> Subtree(Line parent)
        {
            var index = _lines.IndexOf(parent);
            for (var i = index + 1; i < _lines.Count; i++)
            {
                var line = _lines[i];
                if (line.Kind is Kind.Blank or Kind.Comment) { yield return line; continue; }
                if (line.Indent <= parent.Indent) yield break;
                yield return line;
            }
        }

        private int ChildIndent(Line parent)
        {
            var children = Subtree(parent).Where(l => l.Kind is Kind.Key or Kind.ListItem or Kind.Content).ToList();
            return children.Count > 0 ? children.Min(l => l.Indent) : parent.Indent + _unit;
        }

        private List<Line> Children(Line parent)
        {
            var indent = ChildIndent(parent);
            return Subtree(parent).Where(l => l.Kind == Kind.Key && l.Indent == indent).ToList();
        }

        public Line? FindChild(Line parent, string key) => Children(parent).FirstOrDefault(l => l.Key == key);

        /// <summary>The last non-blank, non-comment line of the subtree; the key line itself when it has none.</summary>
        private int LastRealLine(Line parent)
        {
            var last = Subtree(parent).LastOrDefault(l => l.Kind is not (Kind.Blank or Kind.Comment));
            return last?.Number ?? parent.Number;
        }

        #endregion

        #region Planning

        /// <summary>Plans the managed keys of <paramref name="desired"/> (see <see cref="MermaidConfigBlockEditor.TryPlanSettings"/>).</summary>
        public bool TryPlan(IReadOnlyDictionary<string, ManagedConfigValue?> desired, SingleSourceEditPlan plan, out string? error)
        {
            error = Error;
            if (error != null) return false;
            var deleted = new HashSet<int>();
            var config = FindRootKey("config");
            var unit = new string(' ', _unit);

            if (config == null)
            {
                if (!desired.Values.Any(v => v != null)) return true;
                var root = new string(' ', _rootIndent);
                var anchor = _lines.LastOrDefault(l => l.Kind is not (Kind.Blank or Kind.Comment))?.Number ?? _open;
                plan.InsertAfter(anchor, root + "config:");
                foreach (var line in RenderConfigChildren(desired, root + unit, unit, includeLayout: true)) plan.InsertAfter(anchor, line);
                return true;
            }

            var configIndent = new string(' ', ChildIndent(config));
            var pending = new List<string>();
            var flowchartKeys = MermaidConfigBlockEditor.FlowchartKeys.Where(desired.ContainsKey).ToList();

            // flowchart first: its inserts must precede a layout line appended at the same anchor
            var flowchart = FindChild(config, MermaidConfigBlockEditor.FlowchartKey);
            var flowchartRemoved = false;
            if (flowchart != null && flowchartKeys.Count > 0)
            {
                var keyIndent = new string(' ', ChildIndent(flowchart));
                var inserts = new List<string>();
                var removedAny = false;
                foreach (var key in flowchartKeys)
                {
                    var existing = FindChild(flowchart, key);
                    var value = desired[key];
                    if (value == null)
                    {
                        if (existing != null) { DeleteKey(existing, plan, deleted); removedAny = true; }
                    }
                    else if (existing != null)
                    {
                        if (!MermaidConfigBlockEditor.ScalarEquals(existing.Scalar, value)) plan.Replace(existing.Number, WithValue(existing, value.Text));
                    }
                    else
                    {
                        inserts.Add(keyIndent + key + ": " + value.Text);
                    }
                }
                foreach (var line in inserts) plan.InsertAfter(LastRealLine(flowchart), line);
                if (removedAny && inserts.Count == 0 && Children(flowchart).All(c => deleted.Contains(c.Number)))
                {
                    DeleteKey(flowchart, plan, deleted);
                    flowchartRemoved = true;
                }
            }
            else if (flowchart == null && flowchartKeys.Any(k => desired[k] != null))
            {
                pending.Add(configIndent + MermaidConfigBlockEditor.FlowchartKey + ":");
                pending.AddRange(flowchartKeys.Where(k => desired[k] != null).Select(k => configIndent + unit + k + ": " + desired[k]!.Text));
            }

            if (desired.TryGetValue(MermaidConfigBlockEditor.LayoutKey, out var layoutValue))
            {
                var layout = FindChild(config, MermaidConfigBlockEditor.LayoutKey);
                if (layoutValue == null)
                {
                    if (layout != null) DeleteKey(layout, plan, deleted);
                }
                else if (layout != null)
                {
                    if (!MermaidConfigBlockEditor.ScalarEquals(layout.Scalar, layoutValue)) plan.Replace(layout.Number, WithValue(layout, layoutValue.Text));
                }
                else
                {
                    pending.Insert(0, configIndent + MermaidConfigBlockEditor.LayoutKey + ": " + layoutValue.Text);
                }
            }

            foreach (var line in pending) plan.InsertAfter(LastRealLine(config), line);

            // An emptied config: mapping goes; an emptied front matter (nothing but blank lines) goes too
            var configEmptied = pending.Count == 0 && (deleted.Count > 0 || flowchartRemoved)
                && Children(config).All(c => deleted.Contains(c.Number));
            if (configEmptied)
            {
                DeleteKey(config, plan, deleted);
                if (_lines.All(l => deleted.Contains(l.Number) || l.Kind == Kind.Blank))
                {
                    for (var number = _open; number <= _close; number++) plan.Delete(number);
                }
            }
            return true;
        }

        /// <summary>Deletes a key line and its subtree up to the subtree's last real line.</summary>
        private void DeleteKey(Line key, SingleSourceEditPlan plan, HashSet<int> deleted)
        {
            var last = LastRealLine(key);
            foreach (var line in _lines.Where(l => l.Number >= key.Number && l.Number <= last))
            {
                plan.Delete(line.Number);
                deleted.Add(line.Number);
            }
        }

        /// <summary>The key line with a new value; the key text and a trailing comment are kept.</summary>
        private static string WithValue(Line line, string value) =>
            line.Raw.Substring(0, line.ColonIndex + 1) + " " + value + (line.Comment != null ? " " + line.Comment : string.Empty);

        /// <summary>The children of a new <c>config:</c>: <c>layout</c> then <c>flowchart:</c> with its set keys.</summary>
        internal static IEnumerable<string> RenderConfigChildren(IReadOnlyDictionary<string, ManagedConfigValue?> desired, string indent, string unit, bool includeLayout)
        {
            if (includeLayout && desired.TryGetValue(MermaidConfigBlockEditor.LayoutKey, out var layout) && layout != null)
                yield return indent + MermaidConfigBlockEditor.LayoutKey + ": " + layout.Text;
            var keys = MermaidConfigBlockEditor.FlowchartKeys.Where(k => desired.TryGetValue(k, out var v) && v != null).ToList();
            if (keys.Count == 0) yield break;
            yield return indent + MermaidConfigBlockEditor.FlowchartKey + ":";
            foreach (var key in keys) yield return indent + unit + key + ": " + desired[key]!.Text;
        }

        #endregion

        #region Scalars

        /// <summary>Splits <c> value # comment</c>; closed is false for a quoted scalar that doesn't end on the line.</summary>
        private static (string Value, string? Comment, bool Closed) SplitValue(string text)
        {
            var value = text.Trim();
            if (value.StartsWith('#')) return (string.Empty, value, true);
            if (value.StartsWith('"') || value.StartsWith('\''))
            {
                var quote = value[0];
                var i = 1;
                while (i < value.Length)
                {
                    if (quote == '"' && value[i] == '\\') { i += 2; continue; }
                    if (value[i] == quote)
                    {
                        if (quote == '\'' && i + 1 < value.Length && value[i + 1] == '\'') { i += 2; continue; }
                        break;
                    }
                    i++;
                }
                if (i >= value.Length) return (value, null, false);
                var scalar = value.Substring(0, i + 1);
                var after = value.Substring(i + 1).Trim();
                return after.Length == 0 ? (scalar, null, true)
                    : after.StartsWith('#') ? (scalar, after, true)
                    : (value, null, false);
            }
            for (var i = 0; i < value.Length; i++)
            {
                if (value[i] == '#' && i > 0 && char.IsWhiteSpace(value[i - 1]))
                    return (value.Substring(0, i).TrimEnd(), value.Substring(i), true);
            }
            return (value, null, true);
        }

        internal static string Unquote(string value)
        {
            if (value.Length >= 2 && value[0] == '"' && value[^1] == '"') return value.Substring(1, value.Length - 2).Replace("\\\"", "\"");
            if (value.Length >= 2 && value[0] == '\'' && value[^1] == '\'') return value.Substring(1, value.Length - 2).Replace("''", "'");
            return value;
        }

        #endregion
    }

    #endregion

    #region JSON5 subset

    internal enum Json5ScalarKind { String, Number, Literal }

    /// <summary>A node of the lenient JSON5-subset tree used for <c>%%{init}%%</c>.</summary>
    internal abstract class Json5Node
    {
        public abstract Json5Node Clone();
    }

    /// <summary>A string, a number (raw text kept) or <c>true|false|null</c>.</summary>
    internal sealed class Json5Scalar : Json5Node
    {
        public Json5Scalar(string value, Json5ScalarKind kind)
        {
            Value = value;
            Kind = kind;
        }

        public string Value { get; }

        public Json5ScalarKind Kind { get; }

        public override Json5Node Clone() => new Json5Scalar(Value, Kind);
    }

    internal sealed class Json5Array : Json5Node
    {
        public List<Json5Node> Items { get; } = new();

        public override Json5Node Clone()
        {
            var copy = new Json5Array();
            copy.Items.AddRange(Items.Select(i => i.Clone()));
            return copy;
        }
    }

    /// <summary>An object with members in source order (duplicates kept).</summary>
    internal sealed class Json5Object : Json5Node
    {
        public List<KeyValuePair<string, Json5Node>> Members { get; } = new();

        /// <summary>The last member named <paramref name="key"/> (what a JSON reader would keep).</summary>
        public Json5Node? Get(string key)
        {
            for (var i = Members.Count - 1; i >= 0; i--)
            {
                if (Members[i].Key == key) return Members[i].Value;
            }
            return null;
        }

        public void Remove(string key) => Members.RemoveAll(m => m.Key == key);

        public override Json5Node Clone()
        {
            var copy = new Json5Object();
            copy.Members.AddRange(Members.Select(m => new KeyValuePair<string, Json5Node>(m.Key, m.Value.Clone())));
            return copy;
        }
    }

    /// <summary>
    /// Lenient JSON5 subset: objects, arrays, single- or double-quoted strings (with <c>\</c>
    /// escapes), unquoted identifier keys, numbers (raw text kept), <c>true|false|null</c>,
    /// trailing commas. No comments. Serialization uses single quotes and <c>, </c> / <c>: </c>.
    /// </summary>
    internal static class Json5Subset
    {
        private const int MaxDepth = 32;

        private static readonly Regex NumberToken = new(@"\G[+-]?(?:[0-9]+(?:\.[0-9]*)?|\.[0-9]+)(?:[eE][+-]?[0-9]+)?", RegexOptions.Compiled);

        private static readonly Regex IdentifierToken = new(@"\G[A-Za-z_$][A-Za-z0-9_$]*", RegexOptions.Compiled);

        /// <summary>Parses the whole of <paramref name="text"/> (surrounding whitespace allowed).</summary>
        public static bool TryParse(string text, out Json5Node? node)
        {
            node = null;
            if (text == null) return false;
            var pos = 0;
            if (!TryValue(text, ref pos, 0, out node)) return false;
            SkipWhitespace(text, ref pos);
            if (pos != text.Length) { node = null; return false; }
            return true;
        }

        /// <summary>True when <c>Parse(Serialize(node))</c> yields the same tree.</summary>
        public static bool RoundTrips(Json5Node node) =>
            TryParse(Serialize(node), out var again) && again != null && TreeEquals(node, again);

        public static string Serialize(Json5Node node)
        {
            var builder = new StringBuilder();
            Write(node, builder);
            return builder.ToString();
        }

        /// <summary>Structural equality (member order and duplicates included; numbers by raw text).</summary>
        public static bool TreeEquals(Json5Node? a, Json5Node? b)
        {
            switch (a)
            {
                case null: return b == null;
                case Json5Scalar sa: return b is Json5Scalar sb && sa.Kind == sb.Kind && sa.Value == sb.Value;
                case Json5Array aa:
                    return b is Json5Array ab && aa.Items.Count == ab.Items.Count && aa.Items.Zip(ab.Items).All(p => TreeEquals(p.First, p.Second));
                case Json5Object oa:
                    return b is Json5Object ob && oa.Members.Count == ob.Members.Count
                        && oa.Members.Zip(ob.Members).All(p => p.First.Key == p.Second.Key && TreeEquals(p.First.Value, p.Second.Value));
                default: return false;
            }
        }

        private static void Write(Json5Node node, StringBuilder builder)
        {
            switch (node)
            {
                case Json5Scalar scalar:
                    if (scalar.Kind == Json5ScalarKind.String) WriteString(scalar.Value, builder);
                    else builder.Append(scalar.Value);
                    break;
                case Json5Array array:
                    builder.Append('[');
                    for (var i = 0; i < array.Items.Count; i++)
                    {
                        if (i > 0) builder.Append(", ");
                        Write(array.Items[i], builder);
                    }
                    builder.Append(']');
                    break;
                case Json5Object obj:
                    builder.Append('{');
                    for (var i = 0; i < obj.Members.Count; i++)
                    {
                        if (i > 0) builder.Append(", ");
                        WriteString(obj.Members[i].Key, builder);
                        builder.Append(": ");
                        Write(obj.Members[i].Value, builder);
                    }
                    builder.Append('}');
                    break;
            }
        }

        private static void WriteString(string value, StringBuilder builder)
        {
            builder.Append('\'');
            foreach (var c in value)
            {
                switch (c)
                {
                    case '\\': builder.Append("\\\\"); break;
                    case '\'': builder.Append("\\'"); break;
                    case '\n': builder.Append("\\n"); break;
                    case '\r': builder.Append("\\r"); break;
                    case '\t': builder.Append("\\t"); break;
                    default:
                        if (char.IsControl(c)) builder.Append("\\u").Append(((int)c).ToString("x4", CultureInfo.InvariantCulture));
                        else builder.Append(c);
                        break;
                }
            }
            builder.Append('\'');
        }

        private static void SkipWhitespace(string text, ref int pos)
        {
            while (pos < text.Length && char.IsWhiteSpace(text[pos])) pos++;
        }

        private static bool TryValue(string text, ref int pos, int depth, out Json5Node? node)
        {
            node = null;
            if (depth > MaxDepth) return false;
            SkipWhitespace(text, ref pos);
            if (pos >= text.Length) return false;
            var c = text[pos];

            if (c == '{') return TryObject(text, ref pos, depth, out node);
            if (c == '[') return TryArray(text, ref pos, depth, out node);
            if (c is '"' or '\'')
            {
                if (!TryString(text, ref pos, out var s)) return false;
                node = new Json5Scalar(s, Json5ScalarKind.String);
                return true;
            }

            var number = NumberToken.Match(text, pos);
            if (number.Success && number.Length > 0)
            {
                pos += number.Length;
                node = new Json5Scalar(number.Value, Json5ScalarKind.Number);
                return true;
            }

            var identifier = IdentifierToken.Match(text, pos);
            if (identifier.Success && identifier.Value is "true" or "false" or "null")
            {
                pos += identifier.Length;
                node = new Json5Scalar(identifier.Value, Json5ScalarKind.Literal);
                return true;
            }
            return false;
        }

        private static bool TryObject(string text, ref int pos, int depth, out Json5Node? node)
        {
            node = null;
            var obj = new Json5Object();
            pos++; // {
            while (true)
            {
                SkipWhitespace(text, ref pos);
                if (pos >= text.Length) return false;
                if (text[pos] == '}') { pos++; node = obj; return true; }

                string key;
                if (text[pos] is '"' or '\'')
                {
                    if (!TryString(text, ref pos, out key)) return false;
                }
                else
                {
                    var identifier = IdentifierToken.Match(text, pos);
                    if (!identifier.Success || identifier.Length == 0) return false;
                    key = identifier.Value;
                    pos += identifier.Length;
                }

                SkipWhitespace(text, ref pos);
                if (pos >= text.Length || text[pos] != ':') return false;
                pos++;
                if (!TryValue(text, ref pos, depth + 1, out var value)) return false;
                obj.Members.Add(new KeyValuePair<string, Json5Node>(key, value!));

                SkipWhitespace(text, ref pos);
                if (pos >= text.Length) return false;
                if (text[pos] == ',') { pos++; continue; }
                if (text[pos] == '}') { pos++; node = obj; return true; }
                return false;
            }
        }

        private static bool TryArray(string text, ref int pos, int depth, out Json5Node? node)
        {
            node = null;
            var array = new Json5Array();
            pos++; // [
            while (true)
            {
                SkipWhitespace(text, ref pos);
                if (pos >= text.Length) return false;
                if (text[pos] == ']') { pos++; node = array; return true; }
                if (!TryValue(text, ref pos, depth + 1, out var value)) return false;
                array.Items.Add(value!);
                SkipWhitespace(text, ref pos);
                if (pos >= text.Length) return false;
                if (text[pos] == ',') { pos++; continue; }
                if (text[pos] == ']') { pos++; node = array; return true; }
                return false;
            }
        }

        private static bool TryString(string text, ref int pos, out string value)
        {
            value = string.Empty;
            var quote = text[pos];
            var builder = new StringBuilder();
            pos++;
            while (pos < text.Length)
            {
                var c = text[pos];
                if (c == quote) { pos++; value = builder.ToString(); return true; }
                if (c is '\n' or '\r') return false;
                if (c == '\\')
                {
                    if (pos + 1 >= text.Length) return false;
                    var e = text[pos + 1];
                    pos += 2;
                    switch (e)
                    {
                        case 'n': builder.Append('\n'); break;
                        case 'r': builder.Append('\r'); break;
                        case 't': builder.Append('\t'); break;
                        case 'b': builder.Append('\b'); break;
                        case 'f': builder.Append('\f'); break;
                        case 'u':
                            if (pos + 4 > text.Length || !int.TryParse(text.AsSpan(pos, 4), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var code)) return false;
                            builder.Append((char)code);
                            pos += 4;
                            break;
                        case '\\': case '\'': case '"': case '/': builder.Append(e); break;
                        default: return false;
                    }
                    continue;
                }
                builder.Append(c);
                pos++;
            }
            return false;
        }
    }

    #endregion
}
