using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace MermaidDiagramApp.Services
{
    /// <summary>What a line of a class diagram block is (see <see cref="ClassStatementParser"/>).</summary>
    internal enum ClassLineKind
    {
        Blank,
        /// <summary><c>%%</c> comment; also front matter and <c>%%{init}%%</c> lines before the header.</summary>
        Comment,
        Header,
        /// <summary><c>class Name…</c> without a body.</summary>
        ClassDeclaration,
        /// <summary><c>class Name… {</c>.</summary>
        ClassBlockStart,
        /// <summary>A line inside a class body (member or <c>&lt;&lt;annotation&gt;&gt;</c>).</summary>
        ClassBodyLine,
        /// <summary>The <c>}</c> closing a class body.</summary>
        ClassBlockEnd,
        /// <summary><c>namespace X {</c>.</summary>
        NamespaceStart,
        /// <summary>The <c>}</c> closing a namespace.</summary>
        NamespaceEnd,
        /// <summary><c>&lt;&lt;stereotype&gt;&gt; Name</c>.</summary>
        Stereotype,
        /// <summary><c>Name : member</c>.</summary>
        Member,
        Relationship,
        /// <summary><c>note</c> / <c>note for Name</c>.</summary>
        Note,
        /// <summary><c>click|link|callback|style|cssClass|classDef|direction|title|accTitle|accDescr</c>.</summary>
        Directive,
        Other
    }

    /// <summary>
    /// One line of a class block: 1-based document <paramref name="Line"/>, its kind, raw text, the
    /// namespace it sits in (null at top level) and the class name it refers to (null when none).
    /// </summary>
    internal sealed record ClassLine(int Line, ClassLineKind Kind, string Text, string? Namespace = null, string? Target = null);

    /// <summary>
    /// A class declaration: a <c>class Name</c> line (<paramref name="EndLine"/> == <paramref name="StartLine"/>)
    /// or a body <c>class Name {</c> … <c>}</c> (<paramref name="EndLine"/> 0 when never closed). 1-based lines.
    /// </summary>
    internal sealed record ClassDeclaration(string Name, string? Generic, string? Label, int StartLine, int EndLine, bool HasBody, string? Namespace);

    /// <summary>A member written as <c>Name : +sig</c> (one-liner) or inside a body, on 1-based <paramref name="Line"/>.</summary>
    internal sealed record ClassMember(string ClassName, string Text, int Line, bool InBody);

    /// <summary>
    /// A class: its declarations, members, <c>&lt;&lt;…&gt;&gt; Name</c> lines and first 1-based line.
    /// Implicit classes appear only in relationships or one-liner members.
    /// </summary>
    internal sealed class ClassInfo
    {
        public ClassInfo(string name, int firstLine)
        {
            Name = name;
            FirstLine = firstLine;
        }

        /// <summary>The bare name (without <c>~T~</c>).</summary>
        public string Name { get; }

        public int FirstLine { get; }

        public string? Generic { get; set; }

        public List<ClassDeclaration> Declarations { get; } = new();

        public List<ClassMember> Members { get; } = new();

        public List<int> StereotypeLines { get; } = new();

        public List<string> Stereotypes { get; } = new();

        public bool IsDeclared => Declarations.Count > 0;
    }

    /// <summary>
    /// A relationship line as written: <paramref name="Left"/> and <paramref name="Right"/> are the
    /// bare class names (generics dropped) in source order; <paramref name="Occurrence"/> counts earlier
    /// relationships with the same left/right pair.
    /// </summary>
    internal sealed record ClassRelationship(string Left, string Right, string Arrow, string? LeftCardinality, string? RightCardinality,
                                             string? Label, int Line, int Occurrence);

    /// <summary>A <c>namespace X {</c> … <c>}</c> block (1-based lines; <paramref name="EndLine"/> 0 when never closed).</summary>
    internal sealed record ClassNamespace(string Name, int StartLine, int EndLine);

    /// <summary>A parsed class diagram block. <paramref name="Classes"/> are in first-seen order.</summary>
    internal sealed record ClassModel(DiagramBlock Block, IReadOnlyList<ClassLine> Lines, IReadOnlyList<ClassInfo> Classes,
                                      IReadOnlyList<ClassRelationship> Relationships, IReadOnlyList<ClassNamespace> Namespaces)
    {
        /// <summary>True when a class body or namespace is never closed.</summary>
        public bool HasOpenBlock { get; init; }

        /// <summary>The class named <paramref name="name"/> (bare name, case-sensitive; a <c>~T~</c> suffix is ignored); null when unknown.</summary>
        public ClassInfo? Find(string? name)
        {
            if (name == null) return null;
            var bare = ClassStatementParser.BareName(name);
            return Classes.FirstOrDefault(c => c.Name == bare);
        }
    }

    /// <summary>
    /// Line-based tokenizer for <c>classDiagram</c> blocks, used by <see cref="MermaidExtendedCanvasEditService"/>.
    /// All line numbers are 1-based document lines.
    /// </summary>
    internal static class ClassStatementParser
    {
        private const RegexOptions Options = RegexOptions.Compiled | RegexOptions.CultureInvariant;
        private static readonly TimeSpan Timeout = TimeSpan.FromMilliseconds(200);

        private static readonly Regex ClassLineRegex = new(
            @"^\s*class\s+(?<name>[A-Za-z0-9_\-]+)(?<generic>~[^~]+~)?(?:\s*\[\s*""(?<label>[^""]*)""\s*\])?(?::::(?<css>[A-Za-z0-9_\-]+))?\s*(?<brace>\{)?\s*(?<close>\})?\s*$", Options, Timeout);

        private static readonly Regex NamespaceLine = new(@"^\s*namespace\s+(?<name>[A-Za-z0-9_.\-]+)\s*\{\s*$", Options, Timeout);

        private static readonly Regex CloseLine = new(@"^\s*\}\s*$", Options, Timeout);

        private static readonly Regex StereotypeLine = new(@"^\s*<<(?<st>[^>]+)>>\s*(?<name>[A-Za-z0-9_\-]+)(?:~[^~]+~)?\s*$", Options, Timeout);

        private static readonly Regex AnnotationLine = new(@"^\s*<<(?<st>[^>]+)>>\s*$", Options, Timeout);

        private static readonly Regex NoteLine = new(@"^\s*note(?:\s+for\s+(?<name>[A-Za-z0-9_\-]+))?(?:\s|$)", Options, Timeout);

        private static readonly Regex DirectiveLine = new(
            @"^\s*(?<kw>click|link|callback|style|cssClass|classDef|direction|title|accTitle|accDescr)(?:\s|:|\{|$)", Options, Timeout);

        private static readonly Regex DirectiveTarget = new(@"^\s*(?:click|link|callback|style)\s+(?<name>[A-Za-z0-9_\-]+)", Options, Timeout);

        // Spec regex, with the left token kept free of arrow characters (other than - and o) so "A<|--B" splits at the arrow.
        internal static readonly Regex RelationshipLine = new(
            @"^\s*(?<l>[^\s""<>*|.:~]+(?:~[^~]*~)?)\s*(?:""(?<lcard>[^""]*)""\s*)?(?<arrow><\|--|--\|>|\*--|--\*|o--|--o|-->|<--|\.\.>|<\.\.|<\|\.\.|\.\.\|>|--|\.\.)\s*(?:""(?<rcard>[^""]*)""\s*)?(?<r>[^\s:""]+)\s*(?::\s*(?<label>.*))?$", Options, Timeout);

        private static readonly Regex MemberLine = new(@"^\s*(?<name>[A-Za-z0-9_\-]+)(?:~[^~]+~)?\s*:\s*(?<member>.*?)\s*$", Options, Timeout);

        private static readonly Regex Generic = new(@"~[^~]*~", Options, Timeout);

        /// <summary>
        /// Parses <paramref name="block"/> of <paramref name="lines"/>. Null when the block is not a
        /// class diagram or has no header line.
        /// </summary>
        public static ClassModel? Parse(string[] lines, DiagramBlock block)
        {
            if (lines == null) throw new ArgumentNullException(nameof(lines));
            if (block == null) throw new ArgumentNullException(nameof(block));
            if (block.Type != "class" || block.HeaderLine <= 0 || block.HeaderLine > lines.Length) return null;

            var records = new List<ClassLine>();
            var classes = new List<ClassInfo>();
            var byName = new Dictionary<string, ClassInfo>(StringComparer.Ordinal);
            var relationships = new List<ClassRelationship>();
            var namespaces = new List<ClassNamespace>();
            ClassInfo See(string name, int line)
            {
                if (!byName.TryGetValue(name, out var info))
                {
                    info = new ClassInfo(name, line);
                    byName[name] = info;
                    classes.Add(info);
                }
                return info;
            }

            (string Name, int Start)? currentNamespace = null;
            ClassInfo? bodyClass = null;
            (string? Generic, string? Label, int Start) body = default;
            var lastLine = System.Math.Min(block.ContentEndLine, lines.Length);

            for (var lineNumber = block.ContentStartLine; lineNumber <= lastLine; lineNumber++)
            {
                var line = lines[lineNumber - 1];
                var trimmed = line.Trim();
                var ns = currentNamespace?.Name;

                if (lineNumber < block.HeaderLine)
                {
                    records.Add(new ClassLine(lineNumber, trimmed.Length == 0 ? ClassLineKind.Blank : ClassLineKind.Comment, line));
                    continue;
                }
                if (lineNumber == block.HeaderLine)
                {
                    records.Add(new ClassLine(lineNumber, ClassLineKind.Header, line));
                    continue;
                }
                if (trimmed.Length == 0) { records.Add(new ClassLine(lineNumber, ClassLineKind.Blank, line, ns)); continue; }
                if (trimmed.StartsWith("%%", StringComparison.Ordinal)) { records.Add(new ClassLine(lineNumber, ClassLineKind.Comment, line, ns)); continue; }

                if (bodyClass != null)
                {
                    if (CloseLine.IsMatch(line))
                    {
                        bodyClass.Declarations.Add(new ClassDeclaration(bodyClass.Name, body.Generic, body.Label, body.Start, lineNumber, true, ns));
                        records.Add(new ClassLine(lineNumber, ClassLineKind.ClassBlockEnd, line, ns, bodyClass.Name));
                        bodyClass = null;
                        continue;
                    }
                    var annotation = AnnotationLine.Match(line);
                    if (annotation.Success) bodyClass.Stereotypes.Add(annotation.Groups["st"].Value.Trim());
                    else bodyClass.Members.Add(new ClassMember(bodyClass.Name, trimmed, lineNumber, true));
                    records.Add(new ClassLine(lineNumber, ClassLineKind.ClassBodyLine, line, ns, bodyClass.Name));
                    continue;
                }

                var nsMatch = NamespaceLine.Match(line);
                if (nsMatch.Success && currentNamespace == null)
                {
                    currentNamespace = (nsMatch.Groups["name"].Value, lineNumber);
                    records.Add(new ClassLine(lineNumber, ClassLineKind.NamespaceStart, line));
                    continue;
                }
                if (currentNamespace != null && CloseLine.IsMatch(line))
                {
                    namespaces.Add(new ClassNamespace(currentNamespace.Value.Name, currentNamespace.Value.Start, lineNumber));
                    records.Add(new ClassLine(lineNumber, ClassLineKind.NamespaceEnd, line, ns));
                    currentNamespace = null;
                    continue;
                }

                var declaration = ClassLineRegex.Match(line);
                if (declaration.Success)
                {
                    var name = declaration.Groups["name"].Value;
                    var info = See(name, lineNumber);
                    var generic = declaration.Groups["generic"].Success ? declaration.Groups["generic"].Value : null;
                    if (generic != null) info.Generic = generic;
                    var label = declaration.Groups["label"].Success ? declaration.Groups["label"].Value : null;
                    var hasBrace = declaration.Groups["brace"].Success;
                    if (hasBrace && !declaration.Groups["close"].Success)
                    {
                        bodyClass = info;
                        body = (generic, label, lineNumber);
                        records.Add(new ClassLine(lineNumber, ClassLineKind.ClassBlockStart, line, ns, name));
                    }
                    else
                    {
                        info.Declarations.Add(new ClassDeclaration(name, generic, label, lineNumber, lineNumber, false, ns));
                        records.Add(new ClassLine(lineNumber, ClassLineKind.ClassDeclaration, line, ns, name));
                    }
                    continue;
                }

                var stereotype = StereotypeLine.Match(line);
                if (stereotype.Success)
                {
                    var info = See(stereotype.Groups["name"].Value, lineNumber);
                    info.StereotypeLines.Add(lineNumber);
                    info.Stereotypes.Add(stereotype.Groups["st"].Value.Trim());
                    records.Add(new ClassLine(lineNumber, ClassLineKind.Stereotype, line, ns, info.Name));
                    continue;
                }

                var note = NoteLine.Match(line);
                if (note.Success)
                {
                    records.Add(new ClassLine(lineNumber, ClassLineKind.Note, line, ns, note.Groups["name"].Success ? note.Groups["name"].Value : null));
                    continue;
                }

                if (DirectiveLine.IsMatch(line))
                {
                    var target = DirectiveTarget.Match(line);
                    records.Add(new ClassLine(lineNumber, ClassLineKind.Directive, line, ns, target.Success ? target.Groups["name"].Value : null));
                    continue;
                }

                var relationship = RelationshipLine.Match(line);
                if (relationship.Success)
                {
                    var left = BareName(relationship.Groups["l"].Value);
                    var right = BareName(relationship.Groups["r"].Value);
                    See(left, lineNumber);
                    See(right, lineNumber);
                    var occurrence = relationships.Count(r => r.Left == left && r.Right == right);
                    relationships.Add(new ClassRelationship(left, right, relationship.Groups["arrow"].Value,
                        relationship.Groups["lcard"].Success ? relationship.Groups["lcard"].Value : null,
                        relationship.Groups["rcard"].Success ? relationship.Groups["rcard"].Value : null,
                        relationship.Groups["label"].Success ? relationship.Groups["label"].Value.Trim() : null,
                        lineNumber, occurrence));
                    records.Add(new ClassLine(lineNumber, ClassLineKind.Relationship, line, ns));
                    continue;
                }

                var member = MemberLine.Match(line);
                if (member.Success)
                {
                    var info = See(member.Groups["name"].Value, lineNumber);
                    info.Members.Add(new ClassMember(info.Name, member.Groups["member"].Value, lineNumber, false));
                    records.Add(new ClassLine(lineNumber, ClassLineKind.Member, line, ns, info.Name));
                    continue;
                }

                records.Add(new ClassLine(lineNumber, ClassLineKind.Other, line, ns));
            }

            var open = bodyClass != null || currentNamespace != null;
            if (bodyClass != null)
            {
                bodyClass.Declarations.Add(new ClassDeclaration(bodyClass.Name, body.Generic, body.Label, body.Start, 0, true, currentNamespace?.Name));
            }
            if (currentNamespace != null) namespaces.Add(new ClassNamespace(currentNamespace.Value.Name, currentNamespace.Value.Start, 0));
            return new ClassModel(block, records, classes, relationships, namespaces) { HasOpenBlock = open };
        }

        /// <summary>A class token without its <c>~T~</c> generic part.</summary>
        internal static string BareName(string token) => Generic.Replace(token ?? string.Empty, string.Empty).Trim();
    }
}
