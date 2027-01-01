using System.Collections.Generic;
using System.Linq;
using MermaidDiagramApp.Models;
using MermaidDiagramApp.Services;
using Xunit;

namespace MermaidDiagramApp.Tests.Services;

/// <summary>
/// Visual Style Inspector source model (spec §3.2.4): effective style precedence + provenance,
/// node override merge, class definition/assignment, multi-ordinal linkStyle split, reset
/// variants, placement rules (subgraph-only blocks, Markdown fences), one contiguous
/// <see cref="SourceEdit"/> whose <c>MatchesExpected</c> holds, idempotent re-apply = no edit.
/// </summary>
public class MermaidStyleInspectorServiceTests
{
    private static readonly StyleTarget NodeA = new(StyleTargetKind.Node, "A");

    private static string Md(string diagram) => "# Doc\n\n```mermaid\n" + diagram + "\n```\n\nTail text.\n";

    /// <summary>Checks the single edit against the source and returns the updated text.</summary>
    private static string Edited(string source, CanvasEditResult result)
    {
        Assert.True(result.Success, result.ErrorMessage);
        var edit = Assert.IsType<SourceEdit>(result.Edit);
        Assert.True(edit.RemoveLineCount >= 1);
        Assert.Equal(edit.RemoveLineCount, edit.ExpectedOldLines.Count);
        Assert.True(MermaidSourceEditService.MatchesExpected(source, edit));
        Assert.Equal(edit.StartLine, result.ModifiedLine);

        var lines = MarkdownFenceScanner.SplitLines(source);
        var (start, length, text) = edit.GetReplacement(lines);
        var joined = string.Join("\n", lines);
        Assert.Equal(result.UpdatedSource.Replace("\r\n", "\n"), joined.Substring(0, start) + text + joined.Substring(start + length));
        return result.UpdatedSource;
    }

    private static void AssertNoEdit(string source, CanvasEditResult result)
    {
        Assert.True(result.Success, result.ErrorMessage);
        Assert.Null(result.Edit);
        Assert.Equal(0, result.ModifiedLine);
        Assert.Equal(source, result.UpdatedSource);
    }

    private static CanvasEditResult Apply(string text, StyleTarget target, MermaidStyle style, StyleApplyMode mode = StyleApplyMode.NodeOverride, string? cls = null, bool md = false, int index = 0) =>
        MermaidStyleInspectorService.ApplyStyle(text, md, index, target, style, mode, cls);

    #region Node override

    [Fact]
    public void NodeOverride_AppendsStyleLine()
    {
        var src = "graph TD\n    A-->B";
        var result = Apply(src, NodeA, new MermaidStyle(FillColor: "#f00"));
        Assert.Equal("graph TD\n    A-->B\n    style A fill:#f00", Edited(src, result));
        Assert.Equal("Styled node A", result.Summary);
    }

    [Fact]
    public void NodeOverride_MergesIntoExistingLine_KeepingExtra()
    {
        var src = "graph TD\n  A-->B\n  style A fill:#fff,stroke:#000,font-size:12px";
        var result = Apply(src, NodeA, new MermaidStyle(FillColor: "#f00", StrokeWidth: 2));
        Assert.Equal("graph TD\n  A-->B\n  style A fill:#f00,stroke:#000,stroke-width:2px,font-size:12px", Edited(src, result));
        Assert.Equal(3, result.Edit!.StartLine);
        Assert.Equal(1, result.Edit.RemoveLineCount);
    }

    [Fact]
    public void NodeOverride_EmptyStringRemovesPair()
    {
        var src = "graph TD\n  A-->B\n  style A fill:#fff,stroke:#000";
        Assert.Equal("graph TD\n  A-->B\n  style A fill:#fff", Edited(src, Apply(src, NodeA, new MermaidStyle(StrokeColor: ""))));
    }

    [Fact]
    public void NodeOverride_NaNRemovesNumber()
    {
        var src = "graph TD\n  A-->B\n  style A fill:#fff,stroke-width:3px";
        Assert.Equal("graph TD\n  A-->B\n  style A fill:#fff", Edited(src, Apply(src, NodeA, new MermaidStyle(StrokeWidth: double.NaN))));
    }

    [Fact]
    public void NodeOverride_RemovingEverything_DeletesLine()
    {
        var src = "graph TD\n  A-->B\n  style A fill:#fff";
        Assert.Equal("graph TD\n  A-->B", Edited(src, Apply(src, NodeA, new MermaidStyle(FillColor: ""))));
    }

    [Fact]
    public void NodeOverride_KeepsTrailingComment()
    {
        var src = "graph TD\n  A-->B\n  style A fill:#fff %% brand colour";
        Assert.Equal("graph TD\n  A-->B\n  style A fill:#f00 %% brand colour", Edited(src, Apply(src, NodeA, new MermaidStyle(FillColor: "#f00"))));
    }

    [Fact]
    public void NodeOverride_ReApply_IsNoEdit()
    {
        var src = "graph TD\n  A-->B\n  style A fill:#f00,stroke:#000";
        var result = Apply(src, NodeA, new MermaidStyle(FillColor: "#f00", StrokeColor: "#000"));
        AssertNoEdit(src, result);
        Assert.Equal(MermaidStyleInspectorService.NoChangesSummary, result.Summary);
    }

    [Fact]
    public void NodeOverride_ReApply_HandWrittenSpacing_IsNoEdit()
    {
        var src = "graph TD\n  A-->B\n  style A fill: #f00 , stroke-width: 2px;";
        AssertNoEdit(src, Apply(src, NodeA, new MermaidStyle(FillColor: "#f00", StrokeWidth: 2)));
    }

    [Fact]
    public void NodeOverride_EmptyStyle_IsNoEdit()
    {
        var src = "graph TD\n  A-->B";
        AssertNoEdit(src, Apply(src, NodeA, new MermaidStyle()));
    }

    [Fact]
    public void NodeOverride_TwoStyleLines_UpdatesTheLastOne()
    {
        var src = "graph TD\n  A-->B\n  style A fill:#111\n  style A stroke:#222";
        Assert.Equal("graph TD\n  A-->B\n  style A fill:#111\n  style A stroke:#333", Edited(src, Apply(src, NodeA, new MermaidStyle(StrokeColor: "#333"))));
    }

    [Fact]
    public void NodeOverride_SerializesCanonicalOrder()
    {
        var src = "graph TD\n  A-->B";
        var style = new MermaidStyle("#fff", "#000", 2.5, "6 4", "#111", "bold", 8);
        Assert.EndsWith("style A fill:#fff,stroke:#000,stroke-width:2.5px,stroke-dasharray:6 4,color:#111,font-weight:bold,rx:8,ry:8",
            Edited(src, Apply(src, NodeA, style)));
    }

    #endregion

    #region Placement

    [Fact]
    public void Placement_AfterLastStyleFamilyDirective()
    {
        var src = "graph TD\n  A-->B\n  classDef x fill:#000\n  B-->C";
        Assert.Equal("graph TD\n  A-->B\n  classDef x fill:#000\n  style A fill:#f00\n  B-->C", Edited(src, Apply(src, NodeA, new MermaidStyle(FillColor: "#f00"))));
    }

    [Fact]
    public void Placement_ClickLinesDontCountAsStyleFamily()
    {
        var src = "graph TD\n  A-->B\n  click A \"https://x.test\"";
        Assert.Equal("graph TD\n  A-->B\n  click A \"https://x.test\"\n  style A fill:#f00", Edited(src, Apply(src, NodeA, new MermaidStyle(FillColor: "#f00"))));
    }

    [Fact]
    public void Placement_Markdown_BeforeClosingFence()
    {
        var src = Md("flowchart LR\n  A-->B");
        var expected = Md("flowchart LR\n  A-->B\n  style A fill:#f00");
        Assert.Equal(expected, Edited(src, Apply(src, NodeA, new MermaidStyle(FillColor: "#f00"), md: true)));
    }

    [Fact]
    public void Placement_SubgraphOnlyBlock_AfterEnd()
    {
        var src = "graph TD\n  subgraph S\n    A-->B\n  end";
        Assert.Equal("graph TD\n  subgraph S\n    A-->B\n  end\n  style A fill:#f00", Edited(src, Apply(src, NodeA, new MermaidStyle(FillColor: "#f00"))));
    }

    [Fact]
    public void Placement_DirectiveInsideNestedSubgraph_MovesPastOutermostEnd()
    {
        var src = "graph TD\n  subgraph S\n    subgraph T\n      A-->B\n      style B fill:#fff\n    end\n  end\n  C";
        var result = Apply(src, NodeA, new MermaidStyle(FillColor: "#f00"));
        Assert.Equal("graph TD\n  subgraph S\n    subgraph T\n      A-->B\n      style B fill:#fff\n    end\n  end\n  style A fill:#f00\n  C", Edited(src, result));
    }

    [Fact]
    public void Placement_CopiesTabIndentation()
    {
        var src = "graph TD\n\tA-->B";
        Assert.Equal("graph TD\n\tA-->B\n\tstyle A fill:#f00", Edited(src, Apply(src, NodeA, new MermaidStyle(FillColor: "#f00"))));
    }

    [Fact]
    public void Placement_SingleLineHeader_UsesBodyIndent()
    {
        var src = "graph TD; A-->B";
        Assert.Equal("graph TD; A-->B\n    style A fill:#f00", Edited(src, Apply(src, NodeA, new MermaidStyle(FillColor: "#f00"))));
    }

    [Fact]
    public void Crlf_IsKept()
    {
        var src = "graph TD\r\n  A-->B\r\n  style A fill:#fff\r\n";
        var updated = Edited(src, Apply(src, NodeA, new MermaidStyle(StrokeColor: "#000")));
        Assert.Equal("graph TD\r\n  A-->B\r\n  style A fill:#fff,stroke:#000\r\n", updated);
    }

    [Fact]
    public void Markdown_SecondDiagram()
    {
        var src = "```mermaid\ngraph TD\n  A-->B\n```\n\n```mermaid\ngraph LR\n  A-->C\n```\n";
        var updated = Edited(src, Apply(src, NodeA, new MermaidStyle(FillColor: "red"), md: true, index: 1));
        Assert.Equal("```mermaid\ngraph TD\n  A-->B\n```\n\n```mermaid\ngraph LR\n  A-->C\n  style A fill:red\n```\n", updated);
    }

    #endregion

    #region Class definition

    [Fact]
    public void ClassDefinition_CreatesClassDefAndAssignment()
    {
        var src = "graph TD\n  A-->B";
        var result = Apply(src, NodeA, new MermaidStyle(FillColor: "red"), StyleApplyMode.ClassDefinition, "hot");
        Assert.Equal("graph TD\n  A-->B\n  classDef hot fill:red\n  class A hot", Edited(src, result));
        Assert.Equal("Styled node A with class hot", result.Summary);
    }

    [Fact]
    public void ClassDefinition_AppendsIdToExistingClassLine()
    {
        var src = "graph TD\n  A-->B\n  classDef hot fill:red\n  class B hot %% hot nodes";
        var result = Apply(src, NodeA, new MermaidStyle(FillColor: "red"), StyleApplyMode.ClassDefinition, "hot");
        Assert.Equal("graph TD\n  A-->B\n  classDef hot fill:red\n  class B,A hot %% hot nodes", Edited(src, result));
        Assert.Equal(4, result.Edit!.StartLine);
    }

    [Fact]
    public void ClassDefinition_UpdatesDefinition_AndIsOneEdit()
    {
        var src = "graph TD\n  A-->B\n  classDef hot fill:red\n  B-->C";
        var result = Apply(src, NodeA, new MermaidStyle(StrokeColor: "blue"), StyleApplyMode.ClassDefinition, "hot");
        Assert.Equal("graph TD\n  A-->B\n  classDef hot fill:red,stroke:blue\n  class A hot\n  B-->C", Edited(src, result));
    }

    [Fact]
    public void ClassDefinition_AlreadyAssignedAndSame_IsNoEdit()
    {
        var src = "graph TD\n  A:::hot --> B\n  classDef hot fill:red";
        AssertNoEdit(src, Apply(src, NodeA, new MermaidStyle(FillColor: "red"), StyleApplyMode.ClassDefinition, "hot"));
    }

    [Fact]
    public void ClassDefinition_SplitsMultiNameDefinition()
    {
        var src = "graph TD\n  A-->B\n  classDef hot,cold fill:red";
        var result = Apply(src, NodeA, new MermaidStyle(StrokeColor: "blue"), StyleApplyMode.ClassDefinition, "hot");
        Assert.Equal("graph TD\n  A-->B\n  classDef cold fill:red\n  classDef hot fill:red,stroke:blue\n  class A hot", Edited(src, result));
    }

    [Theory]
    [InlineData("default")]
    [InlineData("a b")]
    [InlineData(null)]
    public void ClassDefinition_BadClassName_Fails(string? name)
    {
        var src = "graph TD\n  A-->B";
        var result = Apply(src, NodeA, new MermaidStyle(FillColor: "red"), StyleApplyMode.ClassDefinition, name);
        Assert.False(result.Success);
        Assert.Null(result.Edit);
        Assert.Equal(src, result.UpdatedSource);
    }

    [Fact]
    public void DefineClass_Default()
    {
        var src = "graph TD\n  A-->B";
        var result = MermaidStyleInspectorService.DefineClass(src, false, 0, "default", new MermaidStyle(FillColor: "#eee"));
        Assert.Equal("graph TD\n  A-->B\n  classDef default fill:#eee", Edited(src, result));
    }

    [Fact]
    public void DefineClass_UpdatesExisting_NoAssignment()
    {
        var src = "graph TD\n  A-->B\n  classDef k fill:#000";
        Assert.Equal("graph TD\n  A-->B\n  classDef k fill:#000,color:#fff",
            Edited(src, MermaidStyleInspectorService.DefineClass(src, false, 0, "k", new MermaidStyle(TextColor: "#fff"))));
    }

    [Fact]
    public void DefineClass_EmptyStyle_Fails()
    {
        var result = MermaidStyleInspectorService.DefineClass("graph TD\n  A-->B", false, 0, "k", new MermaidStyle());
        Assert.False(result.Success);
    }

    #endregion

    #region Edges

    [Fact]
    public void Edge_AppendsLinkStyle()
    {
        var src = "graph TD\n  A-->B-->C";
        var result = Apply(src, new StyleTarget(StyleTargetKind.Edge, "B-->C", 1), new MermaidStyle(StrokeColor: "red"));
        Assert.Equal("graph TD\n  A-->B-->C\n  linkStyle 1 stroke:red", Edited(src, result));
        Assert.Equal("Styled edge #1 B → C", result.Summary);
    }

    [Fact]
    public void Edge_MultiOrdinalLine_IsSplit()
    {
        var src = "graph TD\n  A-->B-->C-->D\n  linkStyle 0,1,2 stroke:#999";
        var result = Apply(src, new StyleTarget(StyleTargetKind.Edge, "B-->C", 1), new MermaidStyle(StrokeWidth: 3));
        Assert.Equal("graph TD\n  A-->B-->C-->D\n  linkStyle 0,2 stroke:#999\n  linkStyle 1 stroke:#999,stroke-width:3px", Edited(src, result));
    }

    [Fact]
    public void Edge_MultiOrdinalLine_ReApply_DoesNotSplit()
    {
        var src = "graph TD\n  A-->B-->C\n  linkStyle 0,1 stroke:#999";
        AssertNoEdit(src, Apply(src, new StyleTarget(StyleTargetKind.Edge, "A-->B", 0), new MermaidStyle(StrokeColor: "#999")));
    }

    [Fact]
    public void Edge_SingleOrdinalLine_Merged()
    {
        var src = "graph TD\n  A-->B\n  linkStyle 0 stroke:#999 %% grey";
        Assert.Equal("graph TD\n  A-->B\n  linkStyle 0 stroke:#999,stroke-dasharray:6 4 %% grey",
            Edited(src, Apply(src, new StyleTarget(StyleTargetKind.Edge, "A-->B", 0), new MermaidStyle(StrokeDashArray: "6 4"))));
    }

    [Theory]
    [InlineData(5)]
    [InlineData(-1)]
    public void Edge_OrdinalOutOfRange_Fails(int ordinal)
    {
        var result = Apply("graph TD\n  A-->B", new StyleTarget(StyleTargetKind.Edge, "x", ordinal), new MermaidStyle(StrokeColor: "red"));
        Assert.False(result.Success);
        Assert.Equal(MermaidStyleInspectorService.StaleDiagramMessage, result.ErrorMessage);
    }

    [Fact]
    public void Edge_OrdinalFromIdWhenNotGiven()
    {
        var src = "graph TD\n  A-->B";
        Assert.EndsWith("linkStyle 0 stroke:red", Edited(src, Apply(src, new StyleTarget(StyleTargetKind.Edge, "#0"), new MermaidStyle(StrokeColor: "red"))));
    }

    #endregion

    #region Subgraphs, icons, failures

    [Fact]
    public void Subgraph_StyledById()
    {
        var src = "graph TD\n  subgraph S1 [Payments]\n    A\n  end";
        var result = Apply(src, new StyleTarget(StyleTargetKind.Subgraph, "S1"), new MermaidStyle(FillColor: "#eef"));
        Assert.Equal("graph TD\n  subgraph S1 [Payments]\n    A\n  end\n  style S1 fill:#eef", Edited(src, result));
        Assert.Equal("Styled subgraph S1", result.Summary);
    }

    [Fact]
    public void Subgraph_TitleWithSpaces_Fails()
    {
        var result = Apply("graph TD\n  subgraph My Lane\n    A\n  end", new StyleTarget(StyleTargetKind.Subgraph, "My Lane"), new MermaidStyle(FillColor: "#eef"));
        Assert.False(result.Success);
    }

    [Fact]
    public void Subgraph_ClassMode_Fails()
    {
        var result = Apply("graph TD\n  subgraph S\n    A\n  end", new StyleTarget(StyleTargetKind.Subgraph, "S"), new MermaidStyle(FillColor: "#eef"), StyleApplyMode.ClassDefinition, "k");
        Assert.False(result.Success);
    }

    [Fact]
    public void Icon_WrittenInSameEdit()
    {
        var src = "graph TD\n  A-->B";
        var result = Apply(src, NodeA, new MermaidStyle(FillColor: "#f00", IconId: "aws:lambda"));
        Assert.Equal("graph TD\n  A-->B\n  style A fill:#f00\n  %% @icon A aws:lambda", Edited(src, result));
    }

    [Fact]
    public void Icon_ReplacedAndRemoved()
    {
        var src = "graph TD\n  A-->B\n  %% @icon A aws:lambda";
        Assert.Equal("graph TD\n  A-->B\n  %% @icon A aws:s3", Edited(src, Apply(src, NodeA, new MermaidStyle(IconId: "aws:s3"))));
        Assert.Equal("graph TD\n  A-->B", Edited(src, Apply(src, NodeA, new MermaidStyle(IconId: ""))));
        AssertNoEdit(src, Apply(src, NodeA, new MermaidStyle(IconId: "aws:lambda")));
    }

    [Fact]
    public void InvalidValue_FailsWithoutEdit()
    {
        var src = "graph TD\n  A-->B";
        var result = Apply(src, NodeA, new MermaidStyle(FillColor: "red;stroke:#000"));
        Assert.False(result.Success);
        Assert.Null(result.Edit);
        Assert.Contains("Fill", result.ErrorMessage);
    }

    [Fact]
    public void NonFlowchart_Fails()
    {
        var result = Apply("sequenceDiagram\n  A->>B: hi", NodeA, new MermaidStyle(FillColor: "red"));
        Assert.False(result.Success);
        Assert.Equal(MermaidStyleInspectorService.NotFlowchartMessage, result.ErrorMessage);
    }

    [Fact]
    public void UnknownNode_Fails()
    {
        var result = Apply("graph TD\n  A-->B", new StyleTarget(StyleTargetKind.Node, "Zed"), new MermaidStyle(FillColor: "red"));
        Assert.False(result.Success);
        Assert.Contains("Zed", result.ErrorMessage);
    }

    [Fact]
    public void MissingDiagram_Fails()
    {
        Assert.False(Apply("graph TD\n  A-->B", NodeA, new MermaidStyle(FillColor: "red"), index: 2).Success);
        Assert.False(Apply(null!, NodeA, new MermaidStyle(FillColor: "red")).Success);
    }

    #endregion

    #region Reset

    [Fact]
    public void Reset_RemovesStyleLines_KeepsClasses()
    {
        var src = "graph TD\n  A-->B\n  style A fill:#fff\n  class A hot";
        var result = MermaidStyleInspectorService.ResetStyle(src, false, 0, NodeA, alsoRemoveClasses: false);
        Assert.Equal("graph TD\n  A-->B\n  class A hot", Edited(src, result));
        Assert.Equal("Reset the style of node A", result.Summary);
    }

    [Fact]
    public void Reset_AlsoRemoveClasses_SpansOneContiguousEdit()
    {
        var src = "graph TD\n  A-->B\n  style A fill:#fff\n  B-->C\n  class A,B hot\n  class A cold";
        var result = MermaidStyleInspectorService.ResetStyle(src, false, 0, NodeA, alsoRemoveClasses: true);
        Assert.Equal("graph TD\n  A-->B\n  B-->C\n  class B hot", Edited(src, result));
        Assert.Equal(3, result.Edit!.StartLine);
        Assert.Equal(4, result.Edit.RemoveLineCount);
        Assert.Equal(new[] { "  B-->C", "  class B hot" }, result.Edit.NewLines);
    }

    [Fact]
    public void Reset_InlineClassKept_WithWarning()
    {
        var src = "graph TD\n  A:::hot --> B\n  style A fill:#fff";
        var result = MermaidStyleInspectorService.ResetStyle(src, false, 0, NodeA, alsoRemoveClasses: true);
        Assert.Equal("graph TD\n  A:::hot --> B", Edited(src, result));
        Assert.Single(result.Warnings);
    }

    [Fact]
    public void Reset_Edge_RemovesOrdinalFromList()
    {
        var src = "graph TD\n  A-->B-->C\n  linkStyle 0,1 stroke:red\n  linkStyle 1 stroke-width:2px";
        var result = MermaidStyleInspectorService.ResetStyle(src, false, 0, new StyleTarget(StyleTargetKind.Edge, "B-->C", 1), false);
        Assert.Equal("graph TD\n  A-->B-->C\n  linkStyle 0 stroke:red", Edited(src, result));
    }

    [Fact]
    public void Reset_NothingToRemove_IsNoEdit()
    {
        var src = "graph TD\n  A-->B";
        var result = MermaidStyleInspectorService.ResetStyle(src, false, 0, NodeA, true);
        AssertNoEdit(src, result);
        Assert.Equal(MermaidStyleInspectorService.NothingToResetSummary, result.Summary);
    }

    [Fact]
    public void Reset_ClassDef_IsRefused()
    {
        var src = "graph TD\n  A-->B\n  classDef k fill:#000";
        Assert.False(MermaidStyleInspectorService.ResetStyle(src, false, 0, new StyleTarget(StyleTargetKind.ClassDef, "k"), true).Success);
    }

    #endregion

    #region Assign / remove class

    [Fact]
    public void AssignClass_NewLine_WithWarningWhenUndefined()
    {
        var src = "graph TD\n  A-->B";
        var result = MermaidStyleInspectorService.AssignClass(src, false, 0, "hot", new[] { "A", "B" });
        Assert.Equal("graph TD\n  A-->B\n  class A,B hot", Edited(src, result));
        Assert.Single(result.Warnings);
    }

    [Fact]
    public void AssignClass_AppendsMissingIdsOnly()
    {
        var src = "graph TD\n  A-->B-->C\n  classDef hot fill:red\n  class A hot";
        var result = MermaidStyleInspectorService.AssignClass(src, false, 0, "hot", new[] { "A", "C" });
        Assert.Equal("graph TD\n  A-->B-->C\n  classDef hot fill:red\n  class A,C hot", Edited(src, result));
        Assert.Empty(result.Warnings);
    }

    [Fact]
    public void AssignClass_AlreadyAssigned_IsNoEdit()
    {
        var src = "graph TD\n  A-->B\n  class A,B hot";
        AssertNoEdit(src, MermaidStyleInspectorService.AssignClass(src, false, 0, "hot", new[] { "B" }));
    }

    [Theory]
    [InlineData("default", "A")]
    [InlineData("hot", "Missing")]
    [InlineData("x;y", "A")]
    public void AssignClass_Invalid_Fails(string cls, string id)
    {
        Assert.False(MermaidStyleInspectorService.AssignClass("graph TD\n  A-->B", false, 0, cls, new[] { id }).Success);
    }

    [Fact]
    public void RemoveClassDef_Unused_Deleted()
    {
        var src = "graph TD\n  A-->B\n  classDef k fill:#000";
        Assert.Equal("graph TD\n  A-->B", Edited(src, MermaidStyleInspectorService.RemoveClassDef(src, false, 0, "k")));
    }

    [Fact]
    public void RemoveClassDef_MultiName_RemovesJustTheName()
    {
        var src = "graph TD\n  A-->B\n  classDef k,j fill:#000";
        Assert.Equal("graph TD\n  A-->B\n  classDef j fill:#000", Edited(src, MermaidStyleInspectorService.RemoveClassDef(src, false, 0, "k")));
    }

    [Theory]
    [InlineData("graph TD\n  A-->B\n  classDef k fill:#000\n  class A k")]
    [InlineData("graph TD\n  A:::k --> B\n  classDef k fill:#000")]
    [InlineData("graph TD\n  A-->B")]
    public void RemoveClassDef_UsedOrUndefined_Fails(string src)
    {
        var result = MermaidStyleInspectorService.RemoveClassDef(src, false, 0, "k");
        Assert.False(result.Success);
        Assert.Equal(src, result.UpdatedSource);
    }

    #endregion

    #region Effective style

    [Fact]
    public void Effective_Node_Precedence_AndProvenance()
    {
        var src = "graph TD\n  A-->B\n  classDef default fill:#eee,stroke:#111,color:#222\n  classDef hot stroke:#f00,stroke-width:2px\n  class A hot\n  style A stroke-width:4px";
        var doc = MermaidStyleInspectorService.Parse(src, false, 0)!;
        var effective = MermaidStyleInspectorService.GetEffectiveStyle(doc, NodeA);
        Assert.Equal("#eee", effective.Style.FillColor);
        Assert.Equal("#f00", effective.Style.StrokeColor);
        Assert.Equal(4, effective.Style.StrokeWidth);
        Assert.Equal((StyleValueSource.ClassDefDefault, 3, (string?)"default"), effective.Provenance["fill"]);
        Assert.Equal((StyleValueSource.ClassDef, 4, (string?)"hot"), effective.Provenance["stroke"]);
        Assert.Equal((StyleValueSource.NodeStyle, 6, (string?)null), effective.Provenance["stroke-width"]);
        Assert.False(effective.Provenance.ContainsKey("font-weight"));
    }

    [Fact]
    public void Effective_LaterClassLineWins_InlineIncluded()
    {
        var src = "graph TD\n  A:::one --> B\n  classDef one fill:#111\n  classDef two fill:#222\n  classDef three fill:#333\n  class A three\n  class A two";
        var doc = MermaidStyleInspectorService.Parse(src, false, 0)!;
        var effective = MermaidStyleInspectorService.GetEffectiveStyle(doc, NodeA);
        Assert.Equal("#222", effective.Style.FillColor);
        Assert.Equal("two", effective.Provenance["fill"].ClassName);
    }

    [Fact]
    public void Effective_Edge_DefaultThenOrdinal()
    {
        var src = "graph TD\n  A-->B-->C\n  linkStyle default stroke:#999,stroke-width:1px\n  linkStyle 1 stroke:#f00";
        var doc = MermaidStyleInspectorService.Parse(src, false, 0)!;
        var e0 = MermaidStyleInspectorService.GetEffectiveStyle(doc, new StyleTarget(StyleTargetKind.Edge, "A-->B", 0));
        var e1 = MermaidStyleInspectorService.GetEffectiveStyle(doc, new StyleTarget(StyleTargetKind.Edge, "B-->C", 1));
        Assert.Equal("#999", e0.Style.StrokeColor);
        Assert.Equal(StyleValueSource.LinkStyleDefault, e0.Provenance["stroke"].Source);
        Assert.Equal("#f00", e1.Style.StrokeColor);
        Assert.Equal((StyleValueSource.LinkStyle, 4, (string?)null), e1.Provenance["stroke"]);
        Assert.Equal(1, e1.Style.StrokeWidth);
    }

    [Fact]
    public void Effective_SubgraphAndClassDef_AndIcon()
    {
        var src = "graph TD\n  subgraph S\n    A\n  end\n  style S fill:#abc\n  classDef k fill:#000,font-weight:bold\n  %% @icon A aws:lambda";
        var doc = MermaidStyleInspectorService.Parse(src, false, 0)!;
        Assert.Equal("#abc", MermaidStyleInspectorService.GetEffectiveStyle(doc, new StyleTarget(StyleTargetKind.Subgraph, "S")).Style.FillColor);
        var k = MermaidStyleInspectorService.GetEffectiveStyle(doc, new StyleTarget(StyleTargetKind.ClassDef, "k"));
        Assert.Equal("bold", k.Style.FontWeight);
        Assert.Equal(StyleValueSource.ClassDef, k.Provenance["font-weight"].Source);
        var a = MermaidStyleInspectorService.GetEffectiveStyle(doc, NodeA);
        Assert.Equal("aws:lambda", a.Style.IconId);
        Assert.Equal(7, a.Provenance["icon"].Line);
    }

    [Fact]
    public void ListTargets_NodesSubgraphsClassesEdges()
    {
        var src = "graph TD\n  subgraph S\n    A-->B\n  end\n  B-->C\n  classDef k fill:#000\n  classDef default fill:#fff";
        var doc = MermaidStyleInspectorService.Parse(src, false, 0)!;
        var targets = MermaidStyleInspectorService.ListTargets(doc, src);
        Assert.Equal(new[] { "A", "B", "C" }, targets.Where(t => t.Kind == StyleTargetKind.Node).Select(t => t.Id));
        Assert.Equal(new[] { "S" }, targets.Where(t => t.Kind == StyleTargetKind.Subgraph).Select(t => t.Id));
        Assert.Equal(new[] { "k", "default" }, targets.Where(t => t.Kind == StyleTargetKind.ClassDef).Select(t => t.Id));
        var edges = targets.Where(t => t.Kind == StyleTargetKind.Edge).ToList();
        Assert.Equal(new int?[] { 0, 1 }, edges.Select(e => e.EdgeOrdinal));
        Assert.Equal("B-->C", edges[1].Id);
    }

    [Fact]
    public void SerializeStyle_ExtraVerbatim_InvariantNumbers()
    {
        var style = new MermaidStyle(StrokeWidth: 1.5, BorderRadius: 10) { Extra = new[] { new KeyValuePair<string, string>("font-size", "12px") } };
        Assert.Equal("stroke-width:1.5px,rx:10,ry:10,font-size:12px", MermaidStyleInspectorService.SerializeStyle(style));
        Assert.Equal(string.Empty, MermaidStyleInspectorService.SerializeStyle(new MermaidStyle(IconId: "aws:lambda")));
    }

    [Fact]
    public void PreviewDirective_PerTargetKind()
    {
        var style = new MermaidStyle(FillColor: "#1f6feb");
        Assert.Equal("style Pay fill:#1f6feb", MermaidStyleInspectorService.PreviewDirective(new StyleTarget(StyleTargetKind.Node, "Pay"), style, StyleApplyMode.NodeOverride));
        Assert.Equal("classDef critical fill:#1f6feb", MermaidStyleInspectorService.PreviewDirective(new StyleTarget(StyleTargetKind.Node, "Pay"), style, StyleApplyMode.ClassDefinition, "critical"));
        Assert.Equal("linkStyle 3 fill:#1f6feb", MermaidStyleInspectorService.PreviewDirective(new StyleTarget(StyleTargetKind.Edge, "A-->B", 3), style, StyleApplyMode.NodeOverride));
    }

    #endregion

    #region Robustness

    [Fact]
    public void Fuzz_NeverThrows_AndEveryEditIsConsistent()
    {
        var pool = new[]
        {
            "graph TD", "flowchart LR;", "  A-->B", "  A --> B & C", "  B-->C-->D", "  subgraph S [Lane]", "  subgraph T", "  end",
            "  style A fill:#fff %% c", "  style S stroke:#000", "  classDef hot,cold fill:red", "  classDef default fill:#eee",
            "  class A,B hot", "  class C cold;", "  linkStyle 0,1 stroke:#999", "  linkStyle default stroke:red", "  %% @icon A aws:lambda",
            "  click A \"https://x.test\"", "", "%%{init: {'theme': 'dark'}}%%", "---", "config:", "  layout: elk", "  A:::hot --> D", "  style", "  linkStyle x"
        };
        var random = new System.Random(1801);
        var styles = new[] { new MermaidStyle(FillColor: "#f00"), new MermaidStyle(StrokeColor: ""), new MermaidStyle(StrokeWidth: 2, IconId: "aws:s3"), new MermaidStyle(FillColor: "bad;") };
        for (var i = 0; i < 300; i++)
        {
            var count = random.Next(1, 9);
            var lines = Enumerable.Range(0, count).Select(_ => pool[random.Next(pool.Length)]).ToList();
            if (random.Next(2) == 0) lines.Insert(0, "graph TD");
            var src = string.Join(random.Next(3) == 0 ? "\r\n" : "\n", lines);
            var md = random.Next(4) == 0;
            if (md) src = "text\n```mermaid\n" + src + "\n```";
            var doc = MermaidStyleInspectorService.Parse(src, md, 0);
            var targets = doc == null ? new List<StyleTarget> { NodeA } : MermaidStyleInspectorService.ListTargets(doc, src).ToList();
            targets.Add(new StyleTarget(StyleTargetKind.Subgraph, "S"));
            foreach (var target in targets.Take(6))
            {
                if (doc != null) MermaidStyleInspectorService.GetEffectiveStyle(doc, target);
                var mode = random.Next(2) == 0 ? StyleApplyMode.NodeOverride : StyleApplyMode.ClassDefinition;
                foreach (var result in new[]
                {
                    MermaidStyleInspectorService.ApplyStyle(src, md, 0, target, styles[random.Next(styles.Length)], mode, "hot"),
                    MermaidStyleInspectorService.ResetStyle(src, md, 0, target, random.Next(2) == 0),
                    MermaidStyleInspectorService.AssignClass(src, md, 0, "hot", new[] { target.Id }),
                    MermaidStyleInspectorService.RemoveClassDef(src, md, 0, "cold")
                })
                {
                    if (result.Edit != null) Edited(src, result);
                    else Assert.Equal(src, result.UpdatedSource);
                }
            }
        }
    }

    #endregion
}
