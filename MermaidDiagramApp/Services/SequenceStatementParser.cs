using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace MermaidDiagramApp.Services
{
    /// <summary>What a line of a sequence diagram block is (see <see cref="SequenceStatementParser"/>).</summary>
    internal enum SequenceLineKind
    {
        Blank,
        /// <summary><c>%%</c> comment; also front matter and <c>%%{init}%%</c> lines before the header.</summary>
        Comment,
        Header,
        /// <summary><c>participant</c> / <c>actor</c> (optionally <c>create</c>).</summary>
        Declaration,
        Message,
        Note,
        /// <summary><c>loop|alt|opt|par|critical|break|rect|box</c> opening a block.</summary>
        BlockStart,
        /// <summary><c>else|and|option</c> inside a block.</summary>
        BlockContinuation,
        BlockEnd,
        /// <summary><c>title|accTitle|accDescr|autonumber</c> (including an <c>accDescr { … }</c> block).</summary>
        Directive,
        /// <summary><c>activate X</c> / <c>deactivate X</c>.</summary>
        Activation,
        /// <summary><c>destroy X</c>.</summary>
        Destroy,
        /// <summary><c>link X: …</c> / <c>links X: …</c>.</summary>
        Link,
        /// <summary>Anything else (kept verbatim).</summary>
        Other
    }

    /// <summary>
    /// One line of a sequence block: 1-based document <paramref name="Line"/>, its kind, raw text and
    /// the block nesting <paramref name="Depth"/> it sits at (0 = top level; a block's start and
    /// <c>end</c> lines are at the depth outside the block). <paramref name="Target"/> is the participant id
    /// named by activation, destroy and link lines.
    /// </summary>
    internal sealed record SequenceLine(int Line, SequenceLineKind Kind, string Text, int Depth, string? Target = null);

    /// <summary>A <c>participant</c> / <c>actor</c> declaration on 1-based document <paramref name="Line"/>.</summary>
    internal sealed record SequenceDeclaration(string Id, string? Alias, SequenceParticipantKind Kind, int Line, int Depth, bool IsCreate);

    /// <summary>
    /// A message line. <paramref name="Index"/> is the 0-based document order of message lines in the
    /// diagram (the canvas <c>messageIndex</c>); <paramref name="Line"/> the 1-based document line;
    /// <paramref name="ColonIndex"/> the 0-based column of the <c>:</c> before the label;
    /// <paramref name="Label"/> the trimmed label text; <paramref name="Activation"/> <c>+</c>, <c>-</c> or null.
    /// </summary>
    internal sealed record SequenceMessage(int Index, string From, string To, string Arrow, string? Activation, string Label, int Line, int ColonIndex, int Depth);

    /// <summary>A note (<c>Note left of|right of|over A[,B]: text</c>) on 1-based document <paramref name="Line"/>.</summary>
    internal sealed record SequenceNote(int Line, string Placement, IReadOnlyList<string> Participants, string Text, int Depth);

    /// <summary>
    /// A <c>loop|alt|opt|par|critical|break|rect|box … end</c> block: 1-based document lines of its
    /// start and its <c>end</c> (<paramref name="EndLine"/> is 0 when the block is never closed).
    /// </summary>
    internal sealed record SequenceBlockSpan(string Keyword, int StartLine, int EndLine, int Depth);

    /// <summary>
    /// A parsed sequence diagram block. <paramref name="ParticipantIds"/> holds every participant in
    /// first-seen order: declared ones and the implicit message endpoints (see <see cref="IsImplicit"/>).
    /// </summary>
    internal sealed record SequenceModel(
        DiagramBlock Block,
        IReadOnlyList<SequenceLine> Lines,
        IReadOnlyList<SequenceDeclaration> Declarations,
        IReadOnlyList<SequenceMessage> Messages,
        IReadOnlyList<SequenceNote> Notes,
        IReadOnlyList<SequenceBlockSpan> Blocks,
        IReadOnlyList<string> ParticipantIds)
    {
        /// <summary>Block depth after the last line (0 when every block is closed).</summary>
        public int OpenDepth { get; init; }

        /// <summary>True when <paramref name="id"/> is a participant (declared or implicit; case-sensitive).</summary>
        public bool HasParticipant(string? id) => id != null && ParticipantIds.Contains(id, StringComparer.Ordinal);

        /// <summary>True when <paramref name="id"/> is used by messages but never declared.</summary>
        public bool IsImplicit(string id) => HasParticipant(id) && !Declarations.Any(d => d.Id == id);

        /// <summary>The line record for 1-based document <paramref name="line"/>; null outside the block.</summary>
        public SequenceLine? GetLine(int line) => Lines.FirstOrDefault(l => l.Line == line);
    }

    /// <summary>
    /// Line-based tokenizer for <c>sequenceDiagram</c> blocks, used by
    /// <see cref="MermaidExtendedCanvasEditService"/> and its canvas map. All line numbers are
    /// 1-based document lines (like <see cref="DiagramBlock"/> and <see cref="FlowchartStatementParser"/>).
    /// </summary>
    internal static class SequenceStatementParser
    {
        private const RegexOptions Options = RegexOptions.Compiled | RegexOptions.CultureInvariant;
        private static readonly TimeSpan Timeout = TimeSpan.FromMilliseconds(200);

        // Same family as MermaidElementLocator.ParticipantLine
        internal static readonly Regex DeclarationLine = new(
            @"^\s*(?<create>create\s+)?(?<kw>participant|actor)\s+(?<id>[^\s@]+)(?:@\{[^}]*\})?(?:\s+as\s+(?<alias>.+?))?\s*$", Options, Timeout);

        internal static readonly Regex MessageLine = new(
            @"^\s*(?<from>[^\s:+\-<>]+?)\s*(?<arrow><<-->>|<<->>|-->>|->>|-->|->|--x|-x|--\)|-\))\s*(?<act>[+-])?\s*(?<to>[^\s:+\-<>]+?)\s*:(?<label>.*)$", Options, Timeout);

        private static readonly Regex NoteLine = new(
            @"^\s*note\s+(?<place>left\s+of|right\s+of|over)\s+(?<ps>[^:]+?)\s*:(?<text>.*)$", Options | RegexOptions.IgnoreCase, Timeout);

        private static readonly Regex BlockStartLine = new(@"^\s*(?<kw>loop|alt|opt|par|critical|break|rect|box)(?:\s|$)", Options, Timeout);

        private static readonly Regex ContinuationLine = new(@"^\s*(?:else|and|option)(?:\s|$)", Options, Timeout);

        private static readonly Regex EndLine = new(@"^\s*end\s*$", Options, Timeout);

        private static readonly Regex DirectiveLine = new(@"^\s*(?:title|accTitle|accDescr|autonumber)(?:\s|:|\{|$)", Options, Timeout);

        private static readonly Regex AccDescrBlock = new(@"^\s*accDescr\s*\{", Options, Timeout);

        private static readonly Regex ActivationLine = new(@"^\s*(?:activate|deactivate)\s+(?<id>\S+)\s*$", Options, Timeout);

        private static readonly Regex DestroyLine = new(@"^\s*destroy\s+(?<id>\S+)\s*$", Options, Timeout);

        private static readonly Regex LinkLine = new(@"^\s*links?\s+(?<id>[^:\s]+)\s*:", Options, Timeout);

        /// <summary>
        /// Parses <paramref name="block"/> of <paramref name="lines"/> (the document split with
        /// <see cref="MarkdownFenceScanner.SplitLines(string?)"/>). Null when the block is not a
        /// sequence diagram or has no header line.
        /// </summary>
        public static SequenceModel? Parse(string[] lines, DiagramBlock block)
        {
            if (lines == null) throw new ArgumentNullException(nameof(lines));
            if (block == null) throw new ArgumentNullException(nameof(block));
            if (block.Type != "sequence" || block.HeaderLine <= 0 || block.HeaderLine > lines.Length) return null;

            var records = new List<SequenceLine>();
            var declarations = new List<SequenceDeclaration>();
            var messages = new List<SequenceMessage>();
            var notes = new List<SequenceNote>();
            var spans = new List<SequenceBlockSpan>();
            var open = new Stack<(string Keyword, int Line)>();
            var ids = new List<string>();
            var seen = new HashSet<string>(StringComparer.Ordinal);
            void See(string id)
            {
                if (seen.Add(id)) ids.Add(id);
            }

            var lastLine = System.Math.Min(block.ContentEndLine, lines.Length);
            var inAccDescr = false;
            for (var lineNumber = block.ContentStartLine; lineNumber <= lastLine; lineNumber++)
            {
                var line = lines[lineNumber - 1];
                var trimmed = line.Trim();
                var depth = open.Count;

                if (lineNumber < block.HeaderLine)
                {
                    records.Add(new SequenceLine(lineNumber, trimmed.Length == 0 ? SequenceLineKind.Blank : SequenceLineKind.Comment, line, 0));
                    continue;
                }
                if (lineNumber == block.HeaderLine)
                {
                    records.Add(new SequenceLine(lineNumber, SequenceLineKind.Header, line, 0));
                    continue;
                }
                if (inAccDescr)
                {
                    records.Add(new SequenceLine(lineNumber, SequenceLineKind.Directive, line, depth));
                    if (trimmed.Contains('}')) inAccDescr = false;
                    continue;
                }
                if (trimmed.Length == 0) { records.Add(new SequenceLine(lineNumber, SequenceLineKind.Blank, line, depth)); continue; }
                if (trimmed.StartsWith("%%", StringComparison.Ordinal)) { records.Add(new SequenceLine(lineNumber, SequenceLineKind.Comment, line, depth)); continue; }

                var declaration = DeclarationLine.Match(line);
                if (declaration.Success)
                {
                    var id = declaration.Groups["id"].Value;
                    var alias = declaration.Groups["alias"].Success ? declaration.Groups["alias"].Value : null;
                    var kind = declaration.Groups["kw"].Value == "actor" ? SequenceParticipantKind.Actor : SequenceParticipantKind.Participant;
                    declarations.Add(new SequenceDeclaration(id, alias, kind, lineNumber, depth, declaration.Groups["create"].Success));
                    See(id);
                    records.Add(new SequenceLine(lineNumber, SequenceLineKind.Declaration, line, depth, id));
                    continue;
                }

                var note = NoteLine.Match(line);
                if (note.Success)
                {
                    var participants = note.Groups["ps"].Value.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
                    var placement = Regex.Replace(note.Groups["place"].Value.ToLowerInvariant(), @"\s+", " ");
                    notes.Add(new SequenceNote(lineNumber, placement, participants, note.Groups["text"].Value.Trim(), depth));
                    records.Add(new SequenceLine(lineNumber, SequenceLineKind.Note, line, depth));
                    continue;
                }

                var start = BlockStartLine.Match(line);
                if (start.Success)
                {
                    open.Push((start.Groups["kw"].Value, lineNumber));
                    records.Add(new SequenceLine(lineNumber, SequenceLineKind.BlockStart, line, depth));
                    continue;
                }
                if (ContinuationLine.IsMatch(line))
                {
                    records.Add(new SequenceLine(lineNumber, SequenceLineKind.BlockContinuation, line, System.Math.Max(0, depth - 1)));
                    continue;
                }
                if (EndLine.IsMatch(line))
                {
                    if (open.Count > 0)
                    {
                        var (keyword, startLine) = open.Pop();
                        spans.Add(new SequenceBlockSpan(keyword, startLine, lineNumber, open.Count));
                    }
                    records.Add(new SequenceLine(lineNumber, SequenceLineKind.BlockEnd, line, open.Count));
                    continue;
                }
                if (DirectiveLine.IsMatch(line))
                {
                    records.Add(new SequenceLine(lineNumber, SequenceLineKind.Directive, line, depth));
                    if (AccDescrBlock.IsMatch(line) && !trimmed.Contains('}')) inAccDescr = true;
                    continue;
                }

                var activation = ActivationLine.Match(line);
                if (activation.Success)
                {
                    records.Add(new SequenceLine(lineNumber, SequenceLineKind.Activation, line, depth, activation.Groups["id"].Value));
                    continue;
                }
                var destroy = DestroyLine.Match(line);
                if (destroy.Success)
                {
                    records.Add(new SequenceLine(lineNumber, SequenceLineKind.Destroy, line, depth, destroy.Groups["id"].Value));
                    continue;
                }
                var link = LinkLine.Match(line);
                if (link.Success)
                {
                    records.Add(new SequenceLine(lineNumber, SequenceLineKind.Link, line, depth, link.Groups["id"].Value));
                    continue;
                }

                var message = MessageLine.Match(line);
                if (message.Success)
                {
                    var from = message.Groups["from"].Value;
                    var to = message.Groups["to"].Value;
                    var act = message.Groups["act"].Success ? message.Groups["act"].Value : null;
                    var colon = message.Groups["label"].Index - 1;
                    messages.Add(new SequenceMessage(messages.Count, from, to, message.Groups["arrow"].Value, act,
                        message.Groups["label"].Value.Trim(), lineNumber, colon, depth));
                    See(from);
                    See(to);
                    records.Add(new SequenceLine(lineNumber, SequenceLineKind.Message, line, depth));
                    continue;
                }

                records.Add(new SequenceLine(lineNumber, SequenceLineKind.Other, line, depth));
            }

            foreach (var (keyword, startLine) in open) spans.Add(new SequenceBlockSpan(keyword, startLine, 0, 0));
            spans.Sort((a, b) => a.StartLine.CompareTo(b.StartLine));

            return new SequenceModel(block, records, declarations, messages, notes, spans, ids) { OpenDepth = open.Count };
        }
    }
}
