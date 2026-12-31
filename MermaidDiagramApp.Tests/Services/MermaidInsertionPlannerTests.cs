using MermaidDiagramApp.Models;
using MermaidDiagramApp.Services;
using Xunit;

namespace MermaidDiagramApp.Tests.Services;

public class MermaidInsertionPlannerTests
{
    private const string Diagram = "flowchart TD\n    A --> B";

    private static string Apply(string doc, MermaidInsertionPlan plan)
    {
        Assert.True(plan.Success, plan.Error);
        Assert.NotNull(plan.Edit);
        Assert.True(MermaidSourceEditService.MatchesExpected(doc, plan.Edit!));
        return MermaidSourceEditService.Apply(doc, plan.Edit!);
    }

    private static MermaidInsertionPlan Full(string? doc, int caret, string code = Diagram, bool md = true, (int, int)? selection = null) =>
        MermaidInsertionPlanner.PlanInsert(doc, md, caret, 1, code, isFullDiagram: true, selectionLines: selection);

    private static MermaidInsertionPlan Snippet(string? doc, int caret, string code, StudioDiagramKind? kind, bool md = true) =>
        MermaidInsertionPlanner.PlanInsert(doc, md, caret, 1, code, isFullDiagram: false, requiredKind: kind);

    // ---- Full diagram, Markdown ----

    [Fact]
    public void Full_AfterCaretLine_AddsBlankLinesAround()
    {
        var doc = "# Title\nIntro text\nMore text\n";
        var plan = Full(doc, 2);
        Assert.Equal(InsertionMode.NewFenceAtCursor, plan.Mode);
        Assert.Equal("# Title\nIntro text\n\n```mermaid\nflowchart TD\n    A --> B\n```\n\nMore text\n", Apply(doc, plan));
        Assert.Equal(7, plan.CaretLineAfter);
        Assert.Equal("Inserts at line 4 inside a new ```mermaid fence", plan.Description);
        Assert.Null(plan.Error);
    }

    [Fact]
    public void Full_ExistingBlankLinesAreNotDuplicated()
    {
        var doc = "Para one\n\nPara two\n";
        var plan = Full(doc, 2);
        Assert.Equal("Para one\n\n```mermaid\nflowchart TD\n    A --> B\n```\n\nPara two\n", Apply(doc, plan));
        Assert.Equal("Inserts at line 3 inside a new ```mermaid fence", plan.Description);
    }

    [Fact]
    public void Full_BlankLineAfterAlreadyPresent()
    {
        var doc = "Para one\n\nPara two\n";
        Assert.Equal("Para one\n\n```mermaid\nflowchart TD\n    A --> B\n```\n\nPara two\n", Apply(doc, Full(doc, 1)));
    }

    [Fact]
    public void Full_CaretAtLine1()
    {
        var doc = "# Title\nText";
        var plan = Full(doc, 1);
        Assert.Equal("# Title\n\n```mermaid\nflowchart TD\n    A --> B\n```\n\nText", Apply(doc, plan));
        Assert.Equal(6, plan.CaretLineAfter);
    }

    [Fact]
    public void Full_EofWithoutTrailingNewline()
    {
        var doc = "# Title\nLast line";
        var plan = Full(doc, 2);
        Assert.Equal("# Title\nLast line\n\n```mermaid\nflowchart TD\n    A --> B\n```", Apply(doc, plan));
        Assert.Equal(7, plan.CaretLineAfter);
    }

    [Fact]
    public void Full_EofWithTrailingNewline()
    {
        var doc = "# Title\nLast line\n";
        Assert.Equal("# Title\nLast line\n\n```mermaid\nflowchart TD\n    A --> B\n```\n", Apply(doc, Full(doc, 2)));
    }

    [Fact]
    public void Full_CaretBeyondEndIsClamped()
    {
        var doc = "One\nTwo";
        Assert.Equal("One\nTwo\n\n```mermaid\nflowchart TD\n    A --> B\n```", Apply(doc, Full(doc, 99)));
        Assert.Equal("One\n\n```mermaid\nflowchart TD\n    A --> B\n```\n\nTwo", Apply(doc, Full(doc, 0)));
    }

    [Fact]
    public void Full_Crlf_KeepsCrlf()
    {
        var doc = "# Title\r\nIntro\r\nMore\r\n";
        var result = Apply(doc, Full(doc, 2));
        Assert.Equal("# Title\r\nIntro\r\n\r\n```mermaid\r\nflowchart TD\r\n    A --> B\r\n```\r\n\r\nMore\r\n", result);
        Assert.DoesNotContain("\r\r", result);
        Assert.Equal(result.Split("\r\n").Length - 1, result.Count(c => c == '\n'));
    }

    [Fact]
    public void Full_CrlfCodeIsNormalized()
    {
        var doc = "Text\n";
        Assert.Equal("Text\n\n```mermaid\nflowchart TD\n    A --> B\n```\n", Apply(doc, Full(doc, 1, "flowchart TD\r\n    A --> B\r\n")));
    }

    [Fact]
    public void Full_EmptyDocument()
    {
        var plan = Full("", 1);
        Assert.Equal("```mermaid\nflowchart TD\n    A --> B\n```\n", Apply("", plan));
        Assert.Equal(4, plan.CaretLineAfter);
        Assert.Equal("Inserts at line 1 inside a new ```mermaid fence", plan.Description);
    }

    [Fact]
    public void Full_NullAndWhitespaceDocument()
    {
        var plan = Full(null, 1);
        Assert.True(plan.Success);
        Assert.Equal("```mermaid\nflowchart TD\n    A --> B\n```\n", MermaidSourceEditService.Apply(null, plan.Edit!));
        Assert.Equal("```mermaid\nflowchart TD\n    A --> B\n```\n", Apply("  \n\n", Full("  \n\n", 2)));
    }

    [Fact]
    public void Full_FenceExceedsBacktickRunsInCode()
    {
        var code = "flowchart TD\n    A[\"use ```code```\"] --> B";
        var doc = "Text";
        var result = Apply(doc, Full(doc, 1, code));
        Assert.Equal("Text\n\n````mermaid\n" + code + "\n````", result);
        var block = Assert.Single(MermaidElementLocator.EnumerateBlocks(result, isMarkdown: true));
        Assert.Equal("flowchart", block.Type);
    }

    [Fact]
    public void Full_FencedCodeInputIsUnwrapped()
    {
        var doc = "Text";
        Assert.Equal("Text\n\n```mermaid\nflowchart TD\n    A --> B\n```", Apply(doc, Full(doc, 1, "```mermaid\nflowchart TD\n    A --> B\n```\n")));
    }

    [Fact]
    public void Full_CaretInsideMermaidFence_Refused()
    {
        var doc = "Intro\n```mermaid\nflowchart TD\n  X --> Y\n```\nOutro";
        foreach (var caret in new[] { 2, 3, 4, 5 })
        {
            var plan = Full(doc, caret);
            Assert.False(plan.Success);
            Assert.Null(plan.Edit);
            Assert.Equal("The cursor is inside a diagram. Move it outside, or use Open in New Tab", plan.Error);
        }
        Assert.True(Full(doc, 6).Success);
    }

    [Fact]
    public void Full_CaretInsideNonMermaidFence_InsertsAfterItsClose()
    {
        var doc = "Intro\n```csharp\nvar x = 1;\n```\nOutro";
        var plan = Full(doc, 3);
        Assert.Equal("Intro\n```csharp\nvar x = 1;\n```\n\n```mermaid\nflowchart TD\n    A --> B\n```\n\nOutro", Apply(doc, plan));
        Assert.Equal("Inserts at line 6 inside a new ```mermaid fence", plan.Description);
    }

    [Fact]
    public void Full_TildeFences()
    {
        var doc = "Intro\n~~~mermaid\nflowchart TD\n~~~\n~~~text\nplain\n~~~\nEnd";
        Assert.False(Full(doc, 3).Success);
        Assert.Equal("Intro\n~~~mermaid\nflowchart TD\n~~~\n~~~text\nplain\n~~~\n\n```mermaid\nflowchart TD\n    A --> B\n```\n\nEnd", Apply(doc, Full(doc, 6)));
    }

    [Fact]
    public void Full_FourBacktickFenceWithInnerTripleBackticks()
    {
        var doc = "Intro\n````markdown\n```js\nx\n```\n````\nEnd";
        var plan = Full(doc, 4);
        Assert.Equal("Intro\n````markdown\n```js\nx\n```\n````\n\n```mermaid\nflowchart TD\n    A --> B\n```\n\nEnd", Apply(doc, plan));
    }

    [Fact]
    public void Full_NestedMermaidInsideMarkdownFence_IsNonMermaid()
    {
        // The inner ```mermaid is content of the outer ````markdown fence, not a diagram
        var doc = "````markdown\n```mermaid\nflowchart TD\n```\n````\n";
        var plan = Full(doc, 3);
        Assert.Equal("````markdown\n```mermaid\nflowchart TD\n```\n````\n\n```mermaid\nflowchart TD\n    A --> B\n```\n", Apply(doc, plan));
    }

    [Fact]
    public void Full_UnclosedNonMermaidFence_InsertsAtEnd()
    {
        var doc = "Intro\n```text\nnever closed";
        Assert.Equal("Intro\n```text\nnever closed\n\n```mermaid\nflowchart TD\n    A --> B\n```", Apply(doc, Full(doc, 2)));
    }

    [Fact]
    public void Full_EmptyCode_Refused()
    {
        var plan = Full("Text", 1, "  \n\n");
        Assert.False(plan.Success);
        Assert.Equal("Nothing to insert", plan.Error);
    }

    // ---- Selection ----

    [Fact]
    public void Selection_OutsideFence_ReplacesWithFence()
    {
        var doc = "Keep\nreplace me\nand me\nKeep too";
        var plan = Full(doc, 2, selection: (2, 3));
        Assert.Equal(InsertionMode.ReplaceSelection, plan.Mode);
        Assert.Equal("Keep\n```mermaid\nflowchart TD\n    A --> B\n```\nKeep too", Apply(doc, plan));
        Assert.Equal(5, plan.CaretLineAfter);
        Assert.Equal("Replaces lines 2-3 with a new ```mermaid fence", plan.Description);
    }

    [Fact]
    public void Selection_ReversedRangeIsNormalized()
    {
        var doc = "a\nb\nc";
        var plan = Full(doc, 3, selection: (3, 2));
        Assert.Equal("a\n```mermaid\nflowchart TD\n    A --> B\n```", Apply(doc, plan));
    }

    [Theory]
    [InlineData(2, 3)]
    [InlineData(1, 2)]
    [InlineData(4, 6)]
    public void Selection_TouchingAFence_Refused(int start, int end)
    {
        var doc = "Intro\n```js\nx\n```\nAfter\nMore";
        var plan = Full(doc, start, selection: (start, end));
        Assert.False(plan.Success);
        Assert.Equal(InsertionMode.ReplaceSelection, plan.Mode);
        Assert.Equal(MermaidInsertionPlanner.SelectionInsideFenceMessage, plan.Error);
    }

    // ---- .mmd ----

    [Fact]
    public void Mmd_BlankDocumentIsReplaced()
    {
        var plan = Full("\n  \n", 1, md: false);
        Assert.Equal(InsertionMode.RawAtCursor, plan.Mode);
        Assert.Equal("flowchart TD\n    A --> B\n", Apply("\n  \n", plan));
        Assert.Equal(2, plan.CaretLineAfter);
        Assert.Equal("flowchart TD\n    A --> B\n", Apply("", Full("", 1, md: false)));
    }

    [Fact]
    public void Mmd_NonBlank_Refused()
    {
        var plan = Full("graph LR\nA-->B\n", 2, md: false);
        Assert.False(plan.Success);
        Assert.Equal("This .mmd file already has a diagram; use Open in New Tab", plan.Error);
        Assert.Equal(plan.Error, plan.Description);
    }

    [Fact]
    public void Mmd_SnippetIntoMatchingKind()
    {
        var doc = "kanban\n  todo[To Do]\n    t1[First]\n";
        var plan = Snippet(doc, 3, "  t2[Second]", StudioDiagramKind.Kanban, md: false);
        Assert.Equal("kanban\n  todo[To Do]\n    t1[First]\n    t2[Second]\n", Apply(doc, plan));
        Assert.Equal(4, plan.CaretLineAfter);
    }

    [Fact]
    public void Mmd_SnippetIntoWrongKind_Refused()
    {
        var plan = Snippet("graph TD\nA-->B", 2, "0-7: \"A\"", StudioDiagramKind.Packet, md: false);
        Assert.False(plan.Success);
        Assert.Equal("Needs a packet diagram", plan.Error);
        Assert.False(Snippet("", 1, "0-7: \"A\"", StudioDiagramKind.Packet, md: false).Success);
    }

    [Fact]
    public void Mmd_SnippetCaretOnTrailingBlankLineGoesAfterLastContentLine()
    {
        var doc = "packet-beta\n0-7: \"A\"\n\n\n";
        var plan = Snippet(doc, 4, "8-15: \"B\"", StudioDiagramKind.Packet, md: false);
        Assert.Equal("packet-beta\n0-7: \"A\"\n8-15: \"B\"\n\n\n", Apply(doc, plan));
    }

    // ---- Snippets in Markdown ----

    [Fact]
    public void Snippet_IntoMatchingFence_UsesCaretLineIndent()
    {
        var doc = "# Doc\n```mermaid\narchitecture-beta\n    service a(server)[A]\n```\n";
        var plan = Snippet(doc, 4, "service b(disk)[B]", StudioDiagramKind.Architecture);
        Assert.Equal(InsertionMode.IntoExistingDiagram, plan.Mode);
        Assert.Equal("# Doc\n```mermaid\narchitecture-beta\n    service a(server)[A]\n    service b(disk)[B]\n```\n", Apply(doc, plan));
        Assert.Equal(5, plan.CaretLineAfter);
        Assert.Equal("Inserts into the architecture diagram at line 5", plan.Description);
    }

    [Fact]
    public void Snippet_CaretOnHeader_UsesFirstBodyLineIndent()
    {
        var doc = "```mermaid\ntimeline\n        Q1 : A\n```";
        var plan = Snippet(doc, 2, "section 2027", StudioDiagramKind.Timeline);
        Assert.Equal("```mermaid\ntimeline\n        section 2027\n        Q1 : A\n```", Apply(doc, plan));
    }

    [Fact]
    public void Snippet_CaretOnBlankLine_UsesPreviousBodyLineIndent()
    {
        var doc = "```mermaid\ntimeline\n  title T\n\n```";
        var plan = Snippet(doc, 4, "2027 : Launch", StudioDiagramKind.Timeline);
        Assert.Equal("```mermaid\ntimeline\n  title T\n\n  2027 : Launch\n```", Apply(doc, plan));
    }

    [Fact]
    public void Snippet_EmptyBodyUsesKindDefault()
    {
        var doc = "```mermaid\nblock-beta\n```";
        Assert.Equal("```mermaid\nblock-beta\n    a[\"A\"]\n```", Apply(doc, Snippet(doc, 2, "a[\"A\"]", StudioDiagramKind.Block)));
        var packet = "```mermaid\npacket-beta\n```";
        Assert.Equal("```mermaid\npacket-beta\n0-7: \"A\"\n```", Apply(packet, Snippet(packet, 2, "0-7: \"A\"", StudioDiagramKind.Packet)));
    }

    [Fact]
    public void Snippet_CaretOnClosingFence_GoesBeforeIt()
    {
        var doc = "```mermaid\nsankey-beta\nA,B,1\n```\nAfter";
        var plan = Snippet(doc, 4, "B,C,2", StudioDiagramKind.Sankey);
        Assert.Equal("```mermaid\nsankey-beta\nA,B,1\nB,C,2\n```\nAfter", Apply(doc, plan));
    }

    [Fact]
    public void Snippet_KanbanCardUsesColumnIndent()
    {
        var doc = "```mermaid\nkanban\n  todo[To Do]\n    t1[First]\n  done[Done]\n```";
        var card = Snippet(doc, 3, "  t2[Second]@{ priority: 'High' }", StudioDiagramKind.Kanban);
        Assert.Equal("```mermaid\nkanban\n  todo[To Do]\n    t2[Second]@{ priority: 'High' }\n    t1[First]\n  done[Done]\n```", Apply(doc, card));
        var column = Snippet(doc, 4, "review[Review]", StudioDiagramKind.Kanban);
        Assert.Equal("```mermaid\nkanban\n  todo[To Do]\n    t1[First]\n  review[Review]\n  done[Done]\n```", Apply(doc, column));
    }

    [Fact]
    public void Snippet_MultiLineKeepsRelativeIndent()
    {
        var doc = "```mermaid\nblock-beta\n  columns 2\n```";
        var plan = Snippet(doc, 3, "block:g:2\n  a b\nend", StudioDiagramKind.Block);
        Assert.Equal("```mermaid\nblock-beta\n  columns 2\n  block:g:2\n    a b\n  end\n```", Apply(doc, plan));
        Assert.Equal(6, plan.CaretLineAfter);
    }

    [Fact]
    public void Snippet_Crlf()
    {
        var doc = "```mermaid\r\npacket-beta\r\n0-7: \"A\"\r\n```\r\n";
        var code = ModernDiagramStudioService.BuildSnippet("packet-add-range",
            new Dictionary<string, string?> { ["bits"] = "8", ["label"] = "B" }, "packet-beta\n0-7: \"A\"").Code;
        Assert.Equal("```mermaid\r\npacket-beta\r\n0-7: \"A\"\r\n8-15: \"B\"\r\n```\r\n", Apply(doc, Snippet(doc, 3, code, StudioDiagramKind.Packet)));
    }

    [Fact]
    public void Snippet_MismatchingKind_Refused()
    {
        var doc = "```mermaid\nflowchart TD\nA-->B\n```";
        var plan = Snippet(doc, 3, "A,B,1", StudioDiagramKind.Sankey);
        Assert.False(plan.Success);
        Assert.Equal(InsertionMode.IntoExistingDiagram, plan.Mode);
        Assert.Equal("Needs a sankey diagram", plan.Error);
        Assert.Equal("Needs an architecture diagram", Snippet(doc, 3, "junction j", StudioDiagramKind.Architecture).Error);
    }

    [Fact]
    public void Snippet_CaretOutsideAnyDiagram_Refused()
    {
        var doc = "Text\n```mermaid\ntimeline\n```\n```text\ntimeline\n```";
        Assert.Equal("Needs a timeline diagram", Snippet(doc, 1, "section A", StudioDiagramKind.Timeline).Error);
        Assert.Equal("Needs a timeline diagram", Snippet(doc, 6, "section A", StudioDiagramKind.Timeline).Error);
        Assert.True(Snippet(doc, 3, "section A", StudioDiagramKind.Timeline).Success);
    }

    [Fact]
    public void Snippet_PicksTheFenceHoldingTheCaret()
    {
        var doc = "```mermaid\nkanban\n  a[A]\n```\n\n```mermaid\npacket-beta\n0-3: \"X\"\n```";
        var plan = Snippet(doc, 8, "4-7: \"Y\"", StudioDiagramKind.Packet);
        Assert.Equal("```mermaid\nkanban\n  a[A]\n```\n\n```mermaid\npacket-beta\n0-3: \"X\"\n4-7: \"Y\"\n```", Apply(doc, plan));
        Assert.False(Snippet(doc, 3, "4-7: \"Y\"", StudioDiagramKind.Packet).Success);
    }

    [Fact]
    public void Snippet_HeaderAfterFrontMatterAndComment()
    {
        var doc = "```mermaid\n%% note\narchitecture-beta\n```";
        var plan = Snippet(doc, 2, "junction j1", StudioDiagramKind.Architecture);
        Assert.Equal("```mermaid\n%% note\narchitecture-beta\n    junction j1\n```", Apply(doc, plan));
    }

    [Fact]
    public void Snippet_StaleDocumentIsRejectedByMatchesExpected()
    {
        var doc = "```mermaid\npacket-beta\n0-7: \"A\"\n```";
        var plan = Snippet(doc, 3, "8-15: \"B\"", StudioDiagramKind.Packet);
        Assert.False(MermaidSourceEditService.MatchesExpected("```mermaid\npacket-beta\n0-7: \"Z\"\n```", plan.Edit!));
    }

    [Fact]
    public void Snippet_WrapAsDiagramFallbackRoundTrips()
    {
        var doc = "Notes\n";
        var refused = Snippet(doc, 1, "A,B,1", StudioDiagramKind.Sankey);
        Assert.False(refused.Success);
        var plan = Full(doc, 1, ModernDiagramStudioService.WrapAsDiagram(StudioDiagramKind.Sankey, "A,B,1"));
        var result = Apply(doc, plan);
        Assert.Equal("Notes\n\n```mermaid\nsankey-beta\nA,B,1\n```\n", result);
        Assert.Equal("sankey", Assert.Single(MermaidElementLocator.EnumerateBlocks(result, true)).Type);
    }

    [Fact]
    public void EveryTemplate_InsertsIntoMarkdownAsADetectableDiagram()
    {
        foreach (var template in ModernDiagramStudioService.GetTemplates())
        {
            var doc = "# Doc\nText\n";
            var result = Apply(doc, Full(doc, 2, template.Code));
            var block = Assert.Single(MermaidElementLocator.EnumerateBlocks(result, isMarkdown: true));
            Assert.Equal(ModernDiagramStudioService.GetLocatorType(template.Kind), block.Type);
        }
    }

    [Fact]
    public void GetReplacement_MatchesApply()
    {
        var doc = "# T\nText\nEnd";
        var plan = Full(doc, 2);
        var lines = MarkdownFenceScanner.SplitLines(doc);
        var (start, length, text) = plan.Edit!.GetReplacement(lines);
        var joined = string.Join("\n", lines);
        Assert.Equal(Apply(doc, plan), joined.Substring(0, start) + text + joined.Substring(start + length));
    }
}
