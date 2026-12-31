using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace MermaidDiagramApp.Services
{
    /// <summary>What a line of an ER diagram block is (see <see cref="ErStatementParser"/>).</summary>
    internal enum ErDiagramLineKind
    {
        Blank,
        /// <summary><c>%%</c> comment; also front matter and <c>%%{init}%%</c> lines before the header.</summary>
        Comment,
        Header,
        /// <summary><c>Name {</c> (or a one-line <c>Name { }</c>).</summary>
        BlockStart,
        /// <summary>A line inside an entity block.</summary>
        Attribute,
        BlockEnd,
        /// <summary>A bare <c>Name</c> line.</summary>
        Entity,
        Relationship,
        /// <summary><c>style|classDef|class|direction|title|accTitle|accDescr</c>.</summary>
        Directive,
        Other
    }

    /// <summary>One line of an ER block: 1-based document <paramref name="Line"/>, its kind and raw text.</summary>
    internal sealed record ErDiagramLine(int Line, ErDiagramLineKind Kind, string Text);

    /// <summary>An attribute line of an entity block (<c>type name PK, FK "comment"</c>) on 1-based <paramref name="Line"/>.</summary>
    internal sealed record ErDiagramAttribute(string Type, string Name, string? Keys, string? Comment, int Line);

    /// <summary>
    /// An entity block from 1-based <paramref name="StartLine"/> (<c>Name {</c>) to <paramref name="EndLine"/>
    /// (<c>}</c>; equal to the start for a one-line <c>Name { }</c>; 0 when never closed).
    /// </summary>
    internal sealed record ErDiagramEntityBlock(int StartLine, int EndLine, IReadOnlyList<ErDiagramAttribute> Attributes);

    /// <summary>
    /// An entity: its blocks (Mermaid merges several), bare <c>Name</c> lines, and the first
    /// 1-based line it is mentioned on. Implicit entities appear only in relationships.
    /// </summary>
    internal sealed class ErDiagramEntity
    {
        public ErDiagramEntity(string name, int firstLine)
        {
            Name = name;
            FirstLine = firstLine;
        }

        public string Name { get; }

        public int FirstLine { get; }

        public List<ErDiagramEntityBlock> Blocks { get; } = new();

        public List<int> BareLines { get; } = new();

        public bool IsImplicit => Blocks.Count == 0 && BareLines.Count == 0;

        public IEnumerable<ErDiagramAttribute> Attributes => Blocks.SelectMany(b => b.Attributes);
    }

    /// <summary>
    /// A relationship line <c>Left ||--o{ Right : label</c>. <paramref name="Occurrence"/> counts
    /// earlier relationships with the same <paramref name="Left"/>/<paramref name="Right"/> (written order).
    /// <paramref name="Label"/> is the label without surrounding quotes.
    /// </summary>
    internal sealed record ErDiagramRelationship(string Left, string Right, string LeftSymbol, string RightSymbol, bool Identifying,
                                          string Label, int Line, int Occurrence);

    /// <summary>A parsed ER diagram block. <paramref name="Entities"/> are in first-seen order.</summary>
    internal sealed record ErDiagramModel(DiagramBlock Block, IReadOnlyList<ErDiagramLine> Lines, IReadOnlyList<ErDiagramEntity> Entities,
                                   IReadOnlyList<ErDiagramRelationship> Relationships)
    {
        /// <summary>True when an entity block is never closed.</summary>
        public bool HasOpenBlock { get; init; }

        /// <summary>The entity named <paramref name="name"/> (case-sensitive); null when unknown.</summary>
        public ErDiagramEntity? Find(string? name) => name == null ? null : Entities.FirstOrDefault(e => e.Name == name);
    }

    /// <summary>
    /// Line-based tokenizer for <c>erDiagram</c> blocks, used by <see cref="MermaidExtendedCanvasEditService"/>.
    /// All line numbers are 1-based document lines.
    /// </summary>
    internal static class ErStatementParser
    {
        private const RegexOptions Options = RegexOptions.Compiled | RegexOptions.CultureInvariant;
        private static readonly TimeSpan Timeout = TimeSpan.FromMilliseconds(200);

        internal static readonly Regex BlockStartLine = new(
            @"^\s*(?<name>[A-Za-z_][A-Za-z0-9_-]*)(?:\[""[^""]*""\])?\s*\{\s*$", Options, Timeout);

        private static readonly Regex OneLineBlock = new(
            @"^\s*(?<name>[A-Za-z_][A-Za-z0-9_-]*)(?:\[""[^""]*""\])?\s*\{\s*\}\s*$", Options, Timeout);

        private static readonly Regex BlockEndLine = new(@"^\s*\}\s*$", Options, Timeout);

        private static readonly Regex BareEntityLine = new(
            @"^\s*(?<name>[A-Za-z_][A-Za-z0-9_-]*)(?:\[""[^""]*""\])?\s*$", Options, Timeout);

        internal static readonly Regex RelationshipLine = new(
            @"^\s*(?<l>\S+)\s+(?<lc>\|o|\|\||\}o|\}\|)(?<line>--|\.\.)(?<rc>o\||\|\||o\{|\|\{)\s+(?<r>\S+)\s*:\s*(?<label>""[^""]*""|\S.*?)\s*$", Options, Timeout);

        private static readonly Regex AttributeLine = new(
            @"^\s*(?<type>\S+)\s+(?<name>[^\s""]+)(?:\s+(?<keys>(?:PK|FK|UK)(?:\s*,\s*(?:PK|FK|UK))*))?(?:\s+""(?<comment>[^""]*)"")?\s*$", Options, Timeout);

        private static readonly Regex DirectiveLine = new(@"^\s*(?:style|classDef|class|direction|title|accTitle|accDescr)(?:\s|:|\{|$)", Options, Timeout);

        private static readonly Regex EntityName = new(@"^[A-Za-z_][A-Za-z0-9_-]*", Options, Timeout);

        private static readonly string[] Keywords = { "style", "classDef", "class", "direction", "title", "accTitle", "accDescr", "erDiagram" };

        /// <summary>
        /// Parses <paramref name="block"/> of <paramref name="lines"/>. Null when the block is not an
        /// ER diagram or has no header line.
        /// </summary>
        public static ErDiagramModel? Parse(string[] lines, DiagramBlock block)
        {
            if (lines == null) throw new ArgumentNullException(nameof(lines));
            if (block == null) throw new ArgumentNullException(nameof(block));
            if (block.Type != "er" || block.HeaderLine <= 0 || block.HeaderLine > lines.Length) return null;

            var records = new List<ErDiagramLine>();
            var entities = new List<ErDiagramEntity>();
            var byName = new Dictionary<string, ErDiagramEntity>(StringComparer.Ordinal);
            var relationships = new List<ErDiagramRelationship>();
            ErDiagramEntity See(string name, int line)
            {
                if (!byName.TryGetValue(name, out var entity))
                {
                    entity = new ErDiagramEntity(name, line);
                    byName[name] = entity;
                    entities.Add(entity);
                }
                return entity;
            }

            ErDiagramEntity? current = null;
            var blockStart = 0;
            var attributes = new List<ErDiagramAttribute>();
            var lastLine = System.Math.Min(block.ContentEndLine, lines.Length);

            for (var lineNumber = block.ContentStartLine; lineNumber <= lastLine; lineNumber++)
            {
                var line = lines[lineNumber - 1];
                var trimmed = line.Trim();

                if (lineNumber < block.HeaderLine)
                {
                    records.Add(new ErDiagramLine(lineNumber, trimmed.Length == 0 ? ErDiagramLineKind.Blank : ErDiagramLineKind.Comment, line));
                    continue;
                }
                if (lineNumber == block.HeaderLine)
                {
                    records.Add(new ErDiagramLine(lineNumber, ErDiagramLineKind.Header, line));
                    continue;
                }
                if (trimmed.Length == 0) { records.Add(new ErDiagramLine(lineNumber, ErDiagramLineKind.Blank, line)); continue; }
                if (trimmed.StartsWith("%%", StringComparison.Ordinal)) { records.Add(new ErDiagramLine(lineNumber, ErDiagramLineKind.Comment, line)); continue; }

                if (current != null)
                {
                    if (BlockEndLine.IsMatch(line))
                    {
                        current.Blocks.Add(new ErDiagramEntityBlock(blockStart, lineNumber, attributes));
                        current = null;
                        attributes = new List<ErDiagramAttribute>();
                        records.Add(new ErDiagramLine(lineNumber, ErDiagramLineKind.BlockEnd, line));
                        continue;
                    }
                    var attribute = AttributeLine.Match(line);
                    if (attribute.Success)
                    {
                        attributes.Add(new ErDiagramAttribute(attribute.Groups["type"].Value, attribute.Groups["name"].Value,
                            attribute.Groups["keys"].Success ? attribute.Groups["keys"].Value : null,
                            attribute.Groups["comment"].Success ? attribute.Groups["comment"].Value : null, lineNumber));
                    }
                    records.Add(new ErDiagramLine(lineNumber, ErDiagramLineKind.Attribute, line));
                    continue;
                }

                var relationship = RelationshipLine.Match(line);
                if (relationship.Success)
                {
                    var left = NameOf(relationship.Groups["l"].Value);
                    var right = NameOf(relationship.Groups["r"].Value);
                    See(left, lineNumber);
                    See(right, lineNumber);
                    var occurrence = relationships.Count(r => r.Left == left && r.Right == right);
                    var label = relationship.Groups["label"].Value;
                    if (label.Length >= 2 && label[0] == '"' && label[^1] == '"') label = label.Substring(1, label.Length - 2);
                    relationships.Add(new ErDiagramRelationship(left, right, relationship.Groups["lc"].Value, relationship.Groups["rc"].Value,
                        relationship.Groups["line"].Value == "--", label, lineNumber, occurrence));
                    records.Add(new ErDiagramLine(lineNumber, ErDiagramLineKind.Relationship, line));
                    continue;
                }

                if (DirectiveLine.IsMatch(line))
                {
                    records.Add(new ErDiagramLine(lineNumber, ErDiagramLineKind.Directive, line));
                    continue;
                }

                var oneLine = OneLineBlock.Match(line);
                if (oneLine.Success)
                {
                    See(oneLine.Groups["name"].Value, lineNumber).Blocks.Add(new ErDiagramEntityBlock(lineNumber, lineNumber, Array.Empty<ErDiagramAttribute>()));
                    records.Add(new ErDiagramLine(lineNumber, ErDiagramLineKind.BlockStart, line));
                    continue;
                }

                var start = BlockStartLine.Match(line);
                if (start.Success)
                {
                    current = See(start.Groups["name"].Value, lineNumber);
                    blockStart = lineNumber;
                    records.Add(new ErDiagramLine(lineNumber, ErDiagramLineKind.BlockStart, line));
                    continue;
                }

                var bare = BareEntityLine.Match(line);
                if (bare.Success && !Keywords.Contains(bare.Groups["name"].Value, StringComparer.Ordinal))
                {
                    See(bare.Groups["name"].Value, lineNumber).BareLines.Add(lineNumber);
                    records.Add(new ErDiagramLine(lineNumber, ErDiagramLineKind.Entity, line));
                    continue;
                }

                records.Add(new ErDiagramLine(lineNumber, ErDiagramLineKind.Other, line));
            }

            var open = current != null;
            if (current != null) current.Blocks.Add(new ErDiagramEntityBlock(blockStart, 0, attributes));
            return new ErDiagramModel(block, records, entities, relationships) { HasOpenBlock = open };
        }

        /// <summary>The entity name of a relationship token (an alias <c>["…"]</c> or other suffix dropped).</summary>
        internal static string NameOf(string token)
        {
            var match = EntityName.Match(token);
            return match.Success ? match.Value : token;
        }
    }
}
