using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;
using MermaidDiagramApp.Models;

namespace MermaidDiagramApp.Services
{
    /// <summary>
    /// Sequence diagram → draw.io (spec §5.4 "Sequence"): lifelines (<c>shape=umlLifeline</c>; actors add
    /// <c>participant=umlActor</c>), messages in order one row apart, self messages as loops, activation bars,
    /// notes, <c>loop/alt/opt/par/critical/break/rect</c> frames with <c>else</c> dividers, autonumber prefixes.
    /// Its own column/row placement (no layout hint).
    /// </summary>
    internal static class DrawioSequenceMapper
    {
        public const string LifelineStyle = "shape=umlLifeline;perimeter=lifelinePerimeter;whiteSpace=wrap;html=1;container=1;dropTarget=0;collapsible=0;recursiveResize=0;outlineConnect=0;portConstraint=eastwest;newEdgeStyle={\"edgeStyle\":\"elbowEdgeStyle\",\"elbow\":\"vertical\",\"curved\":0,\"rounded\":0};size=40;";

        public const string FrameStyle = "shape=umlFrame;whiteSpace=wrap;html=1;pointerEvents=0;width=60;height=20;";

        public const string NoteStyle = "shape=note;size=12;whiteSpace=wrap;html=1;";

        public const string ActivationStyle = "html=1;points=[];perimeter=orthogonalPerimeter;outlineConnect=0;rounded=0;";

        public const string DividerStyle = "line;strokeWidth=1;dashed=1;fillColor=none;align=left;verticalAlign=top;spacingTop=-1;spacingLeft=3;spacingRight=3;rotatable=0;labelPosition=right;points=[];portConstraint=eastwest;html=1;";

        private const double Top = 40;
        private const double HeadHeight = 40;
        private const double RowHeight = 40;
        private const double Gap = 40;

        private static readonly Regex BlockText = new(@"^\s*(?<kw>loop|alt|opt|par|critical|break|rect|box|else|and|option)\b\s*(?<text>.*)$", RegexOptions.Compiled);

        /// <summary>Arrow token → (endArrow, endFill, dashed, bidirectional).</summary>
        internal static (string EndArrow, bool EndFill, bool Dashed, bool Both) ArrowOf(string arrow) => arrow switch
        {
            "->>" => ("block", true, false, false),
            "-->>" => ("block", true, true, false),
            "->" => ("open", false, false, false),
            "-->" => ("open", false, true, false),
            "-x" => ("cross", false, false, false),
            "--x" => ("cross", false, true, false),
            "-)" => ("openAsync", false, false, false),
            "--)" => ("openAsync", false, true, false),
            "<<->>" => ("block", true, false, true),
            "<<-->>" => ("block", true, true, true),
            _ => ("block", true, false, false)
        };

        public static bool Map(string[] lines, DiagramBlock block, DrawioMapContext context)
        {
            var model = SequenceStatementParser.Parse(lines, block);
            if (model == null) return false;

            var autonumber = model.Lines.Any(l => l.Kind == SequenceLineKind.Directive && Regex.IsMatch(l.Text, @"^\s*autonumber\b"));

            // Rows: every message, note, block start/continuation/end takes one row
            var rowOfLine = new Dictionary<int, int>();
            var row = 0;
            foreach (var line in model.Lines)
            {
                if (line.Kind is SequenceLineKind.Message or SequenceLineKind.Note or SequenceLineKind.BlockStart
                    or SequenceLineKind.BlockContinuation or SequenceLineKind.BlockEnd or SequenceLineKind.Activation)
                {
                    rowOfLine[line.Line] = row;
                    if (line.Kind != SequenceLineKind.Activation) row++;
                }
            }
            var rows = System.Math.Max(1, row);
            double RowY(int r) => Top + HeadHeight + RowHeight * r + RowHeight / 2;
            var lifelineHeight = HeadHeight + RowHeight * rows + RowHeight;

            // Participants (columns)
            var columns = new List<(string Id, string CellId, DrawioRect Box)>();
            var x = 40.0;
            foreach (var id in model.ParticipantIds)
            {
                var declaration = model.Declarations.FirstOrDefault(d => d.Id == id);
                var label = DrawioMermaidText.ToDrawioLabel(declaration?.Alias ?? id);
                var width = System.Math.Max(100, DrawioLayoutEngine.SizeForLabel(label.PlainText).Width);
                var box = new DrawioRect(x, Top, width, lifelineHeight);
                var style = DrawioStyle.Parse(LifelineStyle);
                var isActor = declaration?.Kind == SequenceParticipantKind.Actor;
                if (isActor) style.Set("participant", "umlActor");
                MermaidToDrawioConverter.ApplyLabelFlags(context, style, label);
                var cellId = context.AllocateId("p", id);
                context.AddVertex(cellId, null, label.Html, style, box, id, isActor ? "actor" : "participant");
                columns.Add((id, cellId, box));
                x += width + Gap;
            }
            if (model.Declarations.Any(d => d.IsCreate) || model.Lines.Any(l => l.Kind == SequenceLineKind.Destroy))
            {
                context.Warn("W-SEQ-APPROX", "Sequence create/destroy are approximated in draw.io.");
            }

            (string Id, string CellId, DrawioRect Box) Column(string id) => columns.First(c => c.Id == id);

            // Frames (blocks), added before messages so they sit behind them
            var frameCells = new Dictionary<int, DrawioCell>();
            foreach (var span in model.Blocks)
            {
                if (span.Keyword == "box")
                {
                    context.Warn("W-SEQ-APPROX", "Sequence boxes are approximated in draw.io.");
                    continue;
                }
                if (!rowOfLine.TryGetValue(span.StartLine, out var startRow)) continue;
                var endRow = span.EndLine > 0 && rowOfLine.TryGetValue(span.EndLine, out var e) ? e : rows - 1;
                var inside = model.Messages.Where(m => m.Line > span.StartLine && (span.EndLine == 0 || m.Line < span.EndLine)).ToList();
                var involved = inside.SelectMany(m => new[] { m.From, m.To }).Distinct().Select(Column).ToList();
                if (involved.Count == 0) involved = columns;
                var left = involved.Min(c => c.Box.X) - 10;
                var right = involved.Max(c => c.Box.Right) + 10;
                var top = RowY(startRow) - RowHeight / 2;
                var bottom = RowY(endRow) + 4;
                var text = BlockLabel(lines[span.StartLine - 1]);
                var style = DrawioStyle.Parse(FrameStyle);
                style.Set("width", System.Math.Max(60, 8 * span.Keyword.Length + 24));
                var value = DrawioMermaidText.ToDrawioLabel(text.Length == 0 ? span.Keyword : span.Keyword + " " + text);
                var frame = context.AddVertex(context.AllocateId("f", span.StartLine.ToString(CultureInfo.InvariantCulture)), null, value.Html, style,
                    new DrawioRect(left, top, right - left, bottom - top), null, "frame");
                frame.SetAttribute("mdd-frame", span.Keyword);
                frameCells[span.StartLine] = frame;
            }

            // Dividers (else/and/option) inside their frame
            var openFrames = new Stack<int>();
            foreach (var line in model.Lines)
            {
                if (line.Kind == SequenceLineKind.BlockStart) openFrames.Push(line.Line);
                else if (line.Kind == SequenceLineKind.BlockEnd && openFrames.Count > 0) openFrames.Pop();
                else if (line.Kind == SequenceLineKind.BlockContinuation && openFrames.Count > 0 && frameCells.TryGetValue(openFrames.Peek(), out var frame))
                {
                    var match = BlockText.Match(line.Text);
                    var keyword = match.Success ? match.Groups["kw"].Value : "else";
                    var text = match.Success ? match.Groups["text"].Value.Trim() : string.Empty;
                    var geometry = frame.Geometry!;
                    var y = RowY(rowOfLine[line.Line]) - RowHeight / 2 - geometry.Y;
                    var value = DrawioMermaidText.ToDrawioLabel(text.Length == 0 ? keyword : keyword + " " + text);
                    var divider = context.AddVertex(context.AllocateId("d", line.Line.ToString(CultureInfo.InvariantCulture)), frame.Id, value.Html,
                        DrawioStyle.Parse(DividerStyle), new DrawioRect(0, y, geometry.Width, 8), null, "frame-divider");
                    divider.SetAttribute("mdd-frame", keyword);
                }
            }

            // Activation bars
            var active = new Dictionary<string, Stack<int>>(StringComparer.Ordinal);
            var bars = new List<(string Participant, int StartRow, int EndRow)>();
            void Activate(string id, int r)
            {
                if (!active.TryGetValue(id, out var stack)) active[id] = stack = new Stack<int>();
                stack.Push(r);
            }
            void Deactivate(string id, int r)
            {
                if (active.TryGetValue(id, out var stack) && stack.Count > 0) bars.Add((id, stack.Pop(), r));
            }

            // Messages and notes
            var number = 0;
            foreach (var line in model.Lines)
            {
                if (line.Kind == SequenceLineKind.Activation && line.Target != null && model.HasParticipant(line.Target))
                {
                    var r = rowOfLine[line.Line];
                    if (line.Text.TrimStart().StartsWith("activate", StringComparison.Ordinal)) Activate(line.Target, r);
                    else Deactivate(line.Target, System.Math.Max(0, r - 1));
                    continue;
                }
                if (line.Kind == SequenceLineKind.Note)
                {
                    var note = model.Notes.FirstOrDefault(n => n.Line == line.Line);
                    if (note != null) AddNote(context, note, RowY(rowOfLine[line.Line]), columns);
                    continue;
                }
                if (line.Kind != SequenceLineKind.Message) continue;
                var message = model.Messages.First(m => m.Line == line.Line);
                number++;
                var messageRow = rowOfLine[line.Line];
                var y = RowY(messageRow);
                var from = Column(message.From);
                var to = Column(message.To);
                var (endArrow, endFill, dashed, both) = ArrowOf(message.Arrow);
                var style = DrawioStyle.Parse("html=1;verticalAlign=bottom;rounded=0;");
                style.Set("endArrow", endArrow);
                style.Set("endFill", endFill ? "1" : "0");
                if (both)
                {
                    style.Set("startArrow", endArrow);
                    style.Set("startFill", endFill ? "1" : "0");
                }
                if (dashed) style.Set("dashed", "1");
                var fraction = (y - Top) / lifelineHeight;
                var label = DrawioMermaidText.ToDrawioLabel((autonumber ? number.ToString(CultureInfo.InvariantCulture) + ". " : string.Empty) + message.Label);
                var cell = context.AddEdge(context.AllocateId("m", message.Index.ToString(CultureInfo.InvariantCulture)), null, from.CellId, to.CellId,
                    label.Html, style, null, "message");
                cell.SetAttribute("mdd-order", message.Index.ToString(CultureInfo.InvariantCulture));
                if (autonumber) cell.SetAttribute(DrawioRoundTripMetadata.AutonumberAttribute, number.ToString(CultureInfo.InvariantCulture));
                if (message.Activation != null) cell.SetAttribute("mdd-activation", message.Activation);

                if (message.From == message.To)
                {
                    var cx = from.Box.CenterX;
                    style.Set("edgeStyle", "none");
                    style.Set("align", "left");
                    style.Set("exitX", "0.5");
                    style.Set("exitY", DrawioStyle.FormatNumber(fraction));
                    style.Set("entryX", "0.5");
                    style.Set("entryY", DrawioStyle.FormatNumber((y + 20 - Top) / lifelineHeight));
                    cell.Geometry!.Points.Add(new DrawioPoint(cx + 40, y));
                    cell.Geometry.Points.Add(new DrawioPoint(cx + 40, y + 20));
                }
                else
                {
                    style.Set("edgeStyle", "elbowEdgeStyle");
                    style.Set("elbow", "vertical");
                    style.Set("curved", "0");
                    style.Set("exitX", "0.5");
                    style.Set("exitY", DrawioStyle.FormatNumber(fraction));
                    style.Set("entryX", "0.5");
                    style.Set("entryY", DrawioStyle.FormatNumber(fraction));
                    cell.Geometry!.SourcePoint = new DrawioPoint(from.Box.CenterX, y);
                    cell.Geometry.TargetPoint = new DrawioPoint(to.Box.CenterX, y);
                }

                if (message.Activation == "+") Activate(message.To, messageRow);
                else if (message.Activation == "-") Deactivate(message.From, messageRow);
            }
            foreach (var pair in active)
            {
                while (pair.Value.Count > 0) bars.Add((pair.Key, pair.Value.Pop(), rows - 1));
            }

            var barIndex = 0;
            foreach (var (participant, startRow, endRow) in bars.OrderBy(b => b.StartRow))
            {
                var column = Column(participant);
                var top = RowY(startRow) - Top;
                var height = System.Math.Max(20, RowY(System.Math.Max(startRow, endRow)) - RowY(startRow) + 10);
                context.AddVertex(context.AllocateId("a", participant + "-" + barIndex++.ToString(CultureInfo.InvariantCulture)), column.CellId, string.Empty,
                    DrawioStyle.Parse(ActivationStyle), new DrawioRect(column.Box.Width / 2 - 5, top, 10, height), participant, "activation");
            }
            return true;
        }

        private static void AddNote(DrawioMapContext context, SequenceNote note, double y, List<(string Id, string CellId, DrawioRect Box)> columns)
        {
            var targets = note.Participants.Select(p => columns.FirstOrDefault(c => c.Id == p)).Where(c => c.Id != null).ToList();
            if (targets.Count == 0) return;
            var label = DrawioMermaidText.ToDrawioLabel(note.Text);
            var size = DrawioLayoutEngine.SizeForLabel(label.PlainText);
            var width = System.Math.Max(100, size.Width);
            var height = System.Math.Max(30, size.Height - 10);
            double left;
            switch (note.Placement)
            {
                case "left of":
                    left = targets[0].Box.CenterX - 20 - width;
                    break;
                case "right of":
                    left = targets[0].Box.CenterX + 20;
                    break;
                default:
                    var minX = targets.Min(t => t.Box.CenterX);
                    var maxX = targets.Max(t => t.Box.CenterX);
                    width = System.Math.Max(width, maxX - minX + 40);
                    left = (minX + maxX) / 2 - width / 2;
                    break;
            }
            var cell = context.AddVertex(context.AllocateId("note", note.Line.ToString(CultureInfo.InvariantCulture)), null, label.Html,
                DrawioStyle.Parse(NoteStyle), new DrawioRect(left, y - height / 2, width, height), null, "note");
            cell.SetAttribute("mdd-placement", note.Placement + " " + string.Join(",", note.Participants));
        }

        /// <summary>The text after the block keyword (<c>loop Every minute</c> → <c>Every minute</c>).</summary>
        internal static string BlockLabel(string line)
        {
            var match = BlockText.Match(line);
            return match.Success ? match.Groups["text"].Value.Trim() : string.Empty;
        }
    }
}
