using FsCheck;
using FsCheck.Xunit;
using MermaidDiagramApp.Services;

namespace MermaidDiagramApp.Tests.Services;

/// <summary>
/// v2.0 <see cref="MermaidSourcePatcher"/>: many patches → ONE <see cref="SourceEdit"/> spanning the touched
/// lines, untouched lines copied, conflicts refused, the span kept inside the diagram block, CRLF kept, plus
/// FsCheck properties (empty list no-op, lines outside the span identical, round-trip vs a reference apply).
/// </summary>
public class MermaidSourcePatcherTests
{
    private const string Mmd = "graph TD\n    A[Start] --> B\n    B --> C %% note\n    C\n    D";

    private static (string[] Lines, DiagramBlock Block) Prepare(string text, bool markdown = false, int index = 0)
    {
        var lines = MarkdownFenceScanner.SplitLines(text);
        var block = MermaidElementLocator.EnumerateBlocks(text, markdown)[index];
        return (lines, block);
    }

    private static string Apply(string text, IReadOnlyList<SourcePatch> patches, bool markdown = false, int index = 0)
    {
        var (lines, block) = Prepare(text, markdown, index);
        Assert.True(MermaidSourcePatcher.TryCompose(lines, block, patches, out var edit, out var error), error);
        Assert.NotNull(edit);
        Assert.True(MermaidSourceEditService.TryApply(text, edit!, out var result));
        return result;
    }

    [Fact]
    public void EmptyList_IsNoOp()
    {
        var (lines, block) = Prepare(Mmd);
        Assert.True(MermaidSourcePatcher.TryCompose(lines, block, Array.Empty<SourcePatch>(), out var edit, out var error));
        Assert.Null(edit);
        Assert.Null(error);
    }

    [Fact]
    public void ReplaceLine_ReplacesOnlyThatLine()
    {
        var result = Apply(Mmd, new[] { SourcePatch.Replace(3, "    B --> X") });
        Assert.Equal("graph TD\n    A[Start] --> B\n    B --> X\n    C\n    D", result);
    }

    [Fact]
    public void DeleteLine_RemovesLine()
    {
        Assert.Equal("graph TD\n    A[Start] --> B\n    B --> C %% note\n    D", Apply(Mmd, new[] { SourcePatch.Delete(4) }));
    }

    [Fact]
    public void InsertAfter_And_InsertBefore()
    {
        var result = Apply(Mmd, new[] { SourcePatch.After(2, "    X"), SourcePatch.Before(2, "    W") });
        Assert.Equal("graph TD\n    W\n    A[Start] --> B\n    X\n    B --> C %% note\n    C\n    D", result);
    }

    [Fact]
    public void MultipleInsertsAtOneAnchor_KeepListOrder()
    {
        var result = Apply(Mmd, new[] { SourcePatch.After(5, "    X1"), SourcePatch.After(5, "    X2"), SourcePatch.After(5, "    X3") });
        Assert.EndsWith("    D\n    X1\n    X2\n    X3", result);
    }

    [Fact]
    public void ReplaceSpan_EditsOnlyColumns_KeepsComment()
    {
        // "    B --> C %% note": replace "C" (column 10)
        var result = Apply(Mmd, new[] { SourcePatch.Span(3, 10, 1, "C2") });
        Assert.Contains("    B --> C2 %% note", result);
    }

    [Fact]
    public void TwoSpansOnOneLine_AnyOrder()
    {
        var a = Apply(Mmd, new[] { SourcePatch.Span(2, 4, 1, "AA"), SourcePatch.Span(2, 6, 5, "Go") });
        var b = Apply(Mmd, new[] { SourcePatch.Span(2, 6, 5, "Go"), SourcePatch.Span(2, 4, 1, "AA") });
        Assert.Equal(a, b);
        Assert.Contains("    AA[Go] --> B", a);
    }

    [Fact]
    public void ZeroLengthSpan_Inserts()
    {
        Assert.Contains("    C[Label]", Apply(Mmd, new[] { SourcePatch.Span(4, 5, 0, "[Label]") }));
    }

    [Fact]
    public void Edit_SpansMinToMax_CopiesUntouchedLines()
    {
        var (lines, block) = Prepare(Mmd);
        Assert.True(MermaidSourcePatcher.TryCompose(lines, block, new[] { SourcePatch.Delete(5), SourcePatch.Replace(2, "    A --> B") }, out var edit, out _));
        Assert.Equal(2, edit!.StartLine);
        Assert.Equal(4, edit.RemoveLineCount);
        Assert.Equal(new[] { lines[1], lines[2], lines[3], lines[4] }, edit.ExpectedOldLines);
        Assert.Equal(new[] { "    A --> B", lines[2], lines[3] }, edit.NewLines);
    }

    [Theory]
    [InlineData(0, 0)]   // ReplaceLine + ReplaceLine
    [InlineData(0, 3)]   // ReplaceLine + DeleteLine
    [InlineData(3, 3)]   // DeleteLine + DeleteLine
    [InlineData(3, 4)]   // DeleteLine + ReplaceSpan
    [InlineData(4, 0)]   // ReplaceSpan + ReplaceLine
    public void LineConflicts_AreRefused(int firstKind, int secondKind)
    {
        var first = (SourcePatchKind)firstKind;
        var second = (SourcePatchKind)secondKind;
        var (lines, block) = Prepare(Mmd);
        SourcePatch Make(SourcePatchKind kind) => new(kind, 3, kind == SourcePatchKind.DeleteLine ? null : "x", 0, kind == SourcePatchKind.ReplaceSpan ? 1 : 0);
        Assert.False(MermaidSourcePatcher.TryCompose(lines, block, new[] { Make(first), Make(second) }, out var edit, out var error));
        Assert.Null(edit);
        Assert.Equal(MermaidSourcePatcher.ConflictMessage, error);
    }

    [Theory]
    [InlineData(4, 3, 5, 3)]   // overlap
    [InlineData(4, 3, 4, 1)]   // same start
    [InlineData(4, 0, 4, 0)]   // two inserts at one column
    [InlineData(4, 5, 6, 0)]   // insert inside a span
    public void OverlappingSpans_AreRefused(int c1, int l1, int c2, int l2)
    {
        var (lines, block) = Prepare(Mmd);
        var patches = new[] { SourcePatch.Span(2, c1, l1, "x"), SourcePatch.Span(2, c2, l2, "y") };
        Assert.False(MermaidSourcePatcher.TryCompose(lines, block, patches, out _, out var error));
        Assert.Equal(MermaidSourcePatcher.ConflictMessage, error);
    }

    [Fact]
    public void AdjacentSpans_AreAllowed()
    {
        var result = Apply(Mmd, new[] { SourcePatch.Span(2, 4, 1, "Q"), SourcePatch.Span(2, 5, 7, "") });
        Assert.Contains("    Q --> B", result);
    }

    [Fact]
    public void InsertsWithDelete_AreAllowed()
    {
        var result = Apply(Mmd, new[] { SourcePatch.Delete(3), SourcePatch.After(3, "    N"), SourcePatch.Before(3, "    M") });
        Assert.Equal("graph TD\n    A[Start] --> B\n    M\n    N\n    C\n    D", result);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(7)]
    [InlineData(-3)]
    public void LineOutsideDocumentBlock_IsRefused(int line)
    {
        var (lines, block) = Prepare(Mmd);
        Assert.False(MermaidSourcePatcher.TryCompose(lines, block, new[] { SourcePatch.Replace(line, "x") }, out _, out var error));
        Assert.Equal(MermaidSourcePatcher.OutsideBlockMessage, error);
    }

    [Theory]
    [InlineData(1)]   // heading
    [InlineData(3)]   // opening fence
    [InlineData(6)]   // closing fence
    [InlineData(8)]   // text after the block
    public void MarkdownLinesOutsideTheFence_AreRefused(int line)
    {
        const string md = "# Doc\n\n```mermaid\ngraph TD\n  A --> B\n```\n\nafter";
        var (lines, block) = Prepare(md, markdown: true);
        Assert.False(MermaidSourcePatcher.TryCompose(lines, block, new[] { SourcePatch.Replace(line, "x") }, out _, out var error));
        Assert.Equal(MermaidSourcePatcher.OutsideBlockMessage, error);
    }

    [Fact]
    public void MarkdownSecondBlock_InsideSpanWorks()
    {
        const string md = "```mermaid\ngraph LR\n  X --> Y\n```\n\n```mermaid\ngraph TD\n  A --> B\n```\n";
        var result = Apply(md, new[] { SourcePatch.After(8, "  B --> C") }, markdown: true, index: 1);
        Assert.Equal("```mermaid\ngraph LR\n  X --> Y\n```\n\n```mermaid\ngraph TD\n  A --> B\n  B --> C\n```\n", result);
    }

    [Theory]
    [InlineData(-1, 1)]
    [InlineData(0, 99)]
    [InlineData(50, 0)]
    [InlineData(2, -1)]
    public void SpanOutsideLine_IsInvalid(int column, int length)
    {
        var (lines, block) = Prepare(Mmd);
        Assert.False(MermaidSourcePatcher.TryCompose(lines, block, new[] { SourcePatch.Span(2, column, length, "x") }, out _, out var error));
        Assert.Equal(MermaidSourcePatcher.InvalidPatchMessage, error);
    }

    [Theory]
    [InlineData("a\nb")]
    [InlineData("a\rb")]
    [InlineData(null)]
    public void BadText_IsInvalid(string? text)
    {
        var (lines, block) = Prepare(Mmd);
        Assert.False(MermaidSourcePatcher.TryCompose(lines, block, new[] { new SourcePatch(SourcePatchKind.InsertAfter, 2, text) }, out _, out var error));
        Assert.Equal(MermaidSourcePatcher.InvalidPatchMessage, error);
    }

    [Fact]
    public void NullPatchOrArguments_AreInvalid_NotThrown()
    {
        var (lines, block) = Prepare(Mmd);
        Assert.False(MermaidSourcePatcher.TryCompose(lines, block, new SourcePatch[] { null! }, out _, out _));
        Assert.False(MermaidSourcePatcher.TryCompose(null!, block, new[] { SourcePatch.Delete(2) }, out _, out _));
        Assert.False(MermaidSourcePatcher.TryCompose(lines, null!, new[] { SourcePatch.Delete(2) }, out _, out _));
        Assert.True(MermaidSourcePatcher.TryCompose(lines, block, null!, out var edit, out _));
        Assert.Null(edit);
    }

    [Fact]
    public void Crlf_IsKept()
    {
        var text = Mmd.Replace("\n", "\r\n");
        var result = Apply(text, new[] { SourcePatch.Replace(3, "    B --> X"), SourcePatch.After(5, "    E") });
        Assert.Equal("graph TD\r\n    A[Start] --> B\r\n    B --> X\r\n    C\r\n    D\r\n    E", result);
        Assert.DoesNotContain("\n", result.Replace("\r\n", string.Empty));
    }

    [Fact]
    public void GetReplacement_MatchesTryApply()
    {
        var (lines, block) = Prepare(Mmd);
        Assert.True(MermaidSourcePatcher.TryCompose(lines, block, new[] { SourcePatch.Delete(3), SourcePatch.After(4, "    Z") }, out var edit, out _));
        var (start, length, text) = edit!.GetReplacement(lines);
        var joined = string.Join("\n", lines);
        var viaReplacement = joined.Substring(0, start) + text + joined.Substring(start + length);
        Assert.True(MermaidSourceEditService.TryApply(Mmd, edit, out var applied));
        Assert.Equal(applied, viaReplacement);
    }

    [Theory]
    [InlineData(1, false, "")]
    [InlineData(2, false, "    ")]
    [InlineData(1, true, "    ")]
    public void IndentFor_SiblingAndBody(int anchor, bool body, string expected)
    {
        Assert.Equal(expected, MermaidSourcePatcher.IndentFor(MarkdownFenceScanner.SplitLines(Mmd), anchor, body));
    }

    [Fact]
    public void IndentFor_EmptySubgraph_AddsOneUnit()
    {
        var lines = MarkdownFenceScanner.SplitLines("graph TD\n  subgraph S\n  end");
        Assert.Equal("      ", MermaidSourcePatcher.IndentFor(lines, 2, true));
    }

    [Fact]
    public void IndentFor_Tabs_UsesTabUnit()
    {
        var lines = MarkdownFenceScanner.SplitLines("graph TD\n\tsubgraph S\n\tend");
        Assert.Equal("\t\t", MermaidSourcePatcher.IndentFor(lines, 2, true));
    }

    [Fact]
    public void IndentFor_HeaderWithUnindentedBody_MirrorsBodyIndent()
    {
        var text = "graph TD\nA --> B";
        var (lines, block) = Prepare(text);
        Assert.Equal(MermaidSourceEditService.BodyIndent(lines, block), MermaidSourcePatcher.IndentFor(lines, 1, true));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(99)]
    public void IndentFor_OutOfRange_IsEmpty(int anchor)
    {
        Assert.Equal(string.Empty, MermaidSourcePatcher.IndentFor(MarkdownFenceScanner.SplitLines(Mmd), anchor, true));
    }

    // ---- properties ----

    /// <summary>Random non-conflicting patches over lines 2..N of a random diagram.</summary>
    private static (string Text, List<SourcePatch> Patches) RandomCase(int seed)
    {
        var random = new Random(seed);
        var count = random.Next(2, 12);
        var body = Enumerable.Range(0, count).Select(i => new string(' ', random.Next(0, 3) * 2) + "N" + i + " --> N" + (i + 1) + (random.Next(3) == 0 ? " %% c" : string.Empty)).ToList();
        var text = "graph TD\n" + string.Join("\n", body);
        var patches = new List<SourcePatch>();
        var used = new HashSet<int>();
        for (var k = random.Next(0, 6); k > 0; k--)
        {
            var line = random.Next(2, count + 2);
            var lineText = body[line - 2];
            switch (random.Next(5))
            {
                case 0: patches.Add(SourcePatch.After(line, "  I" + k)); break;
                case 1: patches.Add(SourcePatch.Before(line, "  J" + k)); break;
                case 2: if (used.Add(line)) patches.Add(SourcePatch.Replace(line, "  R" + k)); break;
                case 3: if (used.Add(line)) patches.Add(SourcePatch.Delete(line)); break;
                default:
                    if (used.Add(line))
                    {
                        var column = random.Next(0, lineText.Length);
                        patches.Add(SourcePatch.Span(line, column, random.Next(0, lineText.Length - column + 1), "S" + k));
                    }
                    break;
            }
        }
        return (text, patches);
    }

    /// <summary>Reference semantics: apply each line's patches independently on the original lines.</summary>
    private static List<string> ReferenceApply(string[] lines, List<SourcePatch> patches)
    {
        var result = new List<string>();
        for (var i = 0; i < lines.Length; i++)
        {
            var line = i + 1;
            var here = patches.Where(p => p.Line == line).ToList();
            result.AddRange(here.Where(p => p.Kind == SourcePatchKind.InsertBefore).Select(p => p.Text!));
            var whole = here.FirstOrDefault(p => p.Kind is SourcePatchKind.ReplaceLine or SourcePatchKind.DeleteLine);
            if (whole?.Kind == SourcePatchKind.ReplaceLine) result.Add(whole.Text!);
            else if (whole == null)
            {
                var text = lines[i];
                foreach (var span in here.Where(p => p.Kind == SourcePatchKind.ReplaceSpan).OrderByDescending(p => p.Column))
                {
                    text = text.Substring(0, span.Column) + span.Text + text.Substring(span.Column + span.Length);
                }
                result.Add(text);
            }
            result.AddRange(here.Where(p => p.Kind == SourcePatchKind.InsertAfter).Select(p => p.Text!));
        }
        return result;
    }

    [Property(MaxTest = 200)]
    public bool Property_RoundTrip_MatchesReferenceApply(int seed)
    {
        var (text, patches) = RandomCase(seed);
        var (lines, block) = Prepare(text);
        if (!MermaidSourcePatcher.TryCompose(lines, block, patches, out var edit, out _)) return false;
        if (patches.Count == 0) return edit == null;
        if (!MermaidSourceEditService.TryApply(text, edit!, out var applied)) return false;
        return applied == string.Join("\n", ReferenceApply(lines, patches));
    }

    [Property(MaxTest = 200)]
    public bool Property_LinesOutsideSpan_AreIdentical(int seed)
    {
        var (text, patches) = RandomCase(seed);
        if (patches.Count == 0) return true;
        var (lines, block) = Prepare(text);
        MermaidSourcePatcher.TryCompose(lines, block, patches, out var edit, out _);
        var before = lines.Take(edit!.StartLine - 1).ToList();
        var after = lines.Skip(edit.StartLine - 1 + edit.RemoveLineCount).ToList();
        MermaidSourceEditService.TryApply(text, edit, out var applied);
        var newLines = MarkdownFenceScanner.SplitLines(applied);
        return newLines.Take(before.Count).SequenceEqual(before)
            && newLines.Skip(newLines.Length - after.Count).SequenceEqual(after)
            && edit.StartLine == patches.Min(p => p.Line)
            && edit.StartLine + edit.RemoveLineCount - 1 == patches.Max(p => p.Line);
    }

    [Property(MaxTest = 100)]
    public bool Property_EmptyPatchList_IsNoOp(NonNull<string> text)
    {
        var blocks = MermaidElementLocator.EnumerateBlocks(text.Get, false);
        if (blocks.Count == 0) return true;
        var ok = MermaidSourcePatcher.TryCompose(MarkdownFenceScanner.SplitLines(text.Get), blocks[0], Array.Empty<SourcePatch>(), out var edit, out var error);
        return ok && edit == null && error == null;
    }

    [Property(MaxTest = 200)]
    public void Property_RandomPatches_NeverThrow(int line, int column, int length, string? value, byte kind)
    {
        var (lines, block) = Prepare(Mmd);
        var patch = new SourcePatch((SourcePatchKind)(kind % 6), line, value, column, length);
        MermaidSourcePatcher.TryCompose(lines, block, new[] { patch, patch }, out _, out _);
        MermaidSourcePatcher.IndentFor(lines, line, kind % 2 == 0);
    }
}
