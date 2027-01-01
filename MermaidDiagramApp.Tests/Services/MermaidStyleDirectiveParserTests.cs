using System.Linq;
using MermaidDiagramApp.Models;
using MermaidDiagramApp.Services;
using Xunit;

namespace MermaidDiagramApp.Tests.Services;

/// <summary>
/// Style directive parsing (spec §3.2.3): classDef (multi-name, default), class lists, inline
/// <c>:::</c>, style, linkStyle lists/default, comments, <c>rgb(…)</c> commas, unknown pairs →
/// Extra, <c>%% @icon</c>; .mmd, Markdown fences and CRLF.
/// </summary>
public class MermaidStyleDirectiveParserTests
{
    private static StyleDocument Doc(string text, bool isMarkdown = false, int index = 0)
    {
        var doc = MermaidStyleInspectorService.Parse(text, isMarkdown, index);
        Assert.NotNull(doc);
        return doc!;
    }

    private static string Md(string diagram) => "# Title\n\nSome text.\n\n```mermaid\n" + diagram + "\n```\n\nAfter.\n";

    [Fact]
    public void ClassDef_SingleName_ParsesKnownKeys()
    {
        var doc = Doc("graph TD\n  A-->B\n  classDef hot fill:#f96,stroke:#333,stroke-width:4px,color:#fff");
        var def = Assert.Single(doc.ClassDefs);
        Assert.Equal(3, def.Line);
        Assert.Equal(new[] { "hot" }, def.Names);
        Assert.Equal("#f96", def.Style.FillColor);
        Assert.Equal("#333", def.Style.StrokeColor);
        Assert.Equal(4, def.Style.StrokeWidth);
        Assert.Equal("#fff", def.Style.TextColor);
        Assert.Empty(def.Style.Extra);
    }

    [Fact]
    public void ClassDef_MultiName_KeepsAllNames()
    {
        var doc = Doc("graph TD\n  A-->B\n  classDef a,b,c fill:#000");
        Assert.Equal(new[] { "a", "b", "c" }, Assert.Single(doc.ClassDefs).Names);
    }

    [Fact]
    public void ClassDef_Default_IsParsedAsName()
    {
        var doc = Doc("graph TD\n  A-->B\n  classDef default fill:#eee");
        Assert.Equal("default", Assert.Single(Assert.Single(doc.ClassDefs).Names));
    }

    [Fact]
    public void ClassAssign_List_ParsesIdsAndClass()
    {
        var doc = Doc("graph TD\n  A-->B\n  B-->C\n  class A,B,C hot");
        var assign = Assert.Single(doc.ClassAssignments);
        Assert.Equal(new[] { "A", "B", "C" }, assign.Ids);
        Assert.Equal("hot", assign.ClassName);
        Assert.Equal(4, assign.Line);
    }

    [Fact]
    public void ClassAssign_SpacesAfterCommas_Tolerated()
    {
        var doc = Doc("graph TD\n  A-->B\n  class A, B hot;");
        var assign = Assert.Single(doc.ClassAssignments);
        Assert.Equal(new[] { "A", "B" }, assign.Ids);
        Assert.Equal("hot", assign.ClassName);
    }

    [Fact]
    public void InlineClass_TripleColon_Recorded()
    {
        var doc = Doc("graph TD\n  A:::hot --> B[Label]:::cold");
        Assert.Equal(2, doc.InlineClasses.Count);
        Assert.Equal(("A", "hot"), (doc.InlineClasses[0].Id, doc.InlineClasses[0].ClassName));
        Assert.Equal(("B", "cold"), (doc.InlineClasses[1].Id, doc.InlineClasses[1].ClassName));
        Assert.All(doc.InlineClasses, u => Assert.Equal(2, u.Line));
    }

    [Fact]
    public void NodeStyle_Parsed()
    {
        var doc = Doc("graph TD\n  A-->B\n  style A fill:#f9f,stroke:#333,stroke-width:4px");
        var style = Assert.Single(doc.NodeStyles);
        Assert.Equal("A", style.Id);
        Assert.Equal(3, style.Line);
        Assert.Equal("#f9f", style.Style.FillColor);
        Assert.Equal(4, style.Style.StrokeWidth);
    }

    [Fact]
    public void LinkStyle_SingleOrdinal()
    {
        var doc = Doc("graph TD\n  A-->B\n  linkStyle 0 stroke:#ff3,stroke-width:4px");
        var link = Assert.Single(doc.LinkStyles);
        Assert.Equal(new[] { 0 }, link.Ordinals);
        Assert.Equal("#ff3", link.Style.StrokeColor);
    }

    [Fact]
    public void LinkStyle_OrdinalList()
    {
        var doc = Doc("graph TD\n  A-->B-->C-->D\n  linkStyle 0,2 stroke:red");
        Assert.Equal(new[] { 0, 2 }, Assert.Single(doc.LinkStyles).Ordinals);
    }

    [Fact]
    public void LinkStyle_Default_HasNullOrdinals()
    {
        var doc = Doc("graph TD\n  A-->B\n  linkStyle default stroke:#999");
        var link = Assert.Single(doc.LinkStyles);
        Assert.Null(link.Ordinals);
        Assert.Equal("#999", link.Style.StrokeColor);
    }

    [Fact]
    public void EdgeCount_FromModel()
    {
        var doc = Doc("graph TD\n  A-->B & C\n  C-->D-->E");
        Assert.Equal(4, doc.EdgeCount);
        Assert.Null(doc.EdgeStylingUnsupportedReason);
    }

    [Fact]
    public void TrailingComment_IsNotPartOfStyle()
    {
        var doc = Doc("graph TD\n  A-->B\n  style A fill:#fff %% keep me");
        var style = Assert.Single(doc.NodeStyles).Style;
        Assert.Equal("#fff", style.FillColor);
        Assert.Empty(style.Extra);
    }

    [Fact]
    public void TrailingSemicolon_Tolerated()
    {
        var doc = Doc("graph TD\n  A-->B\n  style A fill:#fff,stroke:#000;");
        var style = Assert.Single(doc.NodeStyles).Style;
        Assert.Equal("#000", style.StrokeColor);
        Assert.Empty(style.Extra);
    }

    [Fact]
    public void RgbCommas_StayInOneValue()
    {
        var style = MermaidStyleDirectiveParser.ParseStyle("fill:rgb(1, 2, 3),stroke:rgba(0,0,0,0.5)");
        Assert.Equal("rgb(1, 2, 3)", style.FillColor);
        Assert.Equal("rgba(0,0,0,0.5)", style.StrokeColor);
    }

    [Fact]
    public void UnknownPairs_GoToExtra_InOrder()
    {
        var style = MermaidStyleDirectiveParser.ParseStyle("fill:#fff,font-size:12px,opacity:0.5");
        Assert.Equal("#fff", style.FillColor);
        Assert.Equal(new[] { "font-size", "opacity" }, style.Extra.Select(p => p.Key));
        Assert.Equal(new[] { "12px", "0.5" }, style.Extra.Select(p => p.Value));
    }

    [Fact]
    public void Keys_AreLowerCasedAndTrimmed()
    {
        var style = MermaidStyleDirectiveParser.ParseStyle(" FILL : #abc , Stroke-Width : 2 ");
        Assert.Equal("#abc", style.FillColor);
        Assert.Equal(2, style.StrokeWidth);
    }

    [Theory]
    [InlineData("stroke-width:3", 3.0)]
    [InlineData("stroke-width:3px", 3.0)]
    [InlineData("stroke-width:2.5px", 2.5)]
    public void StrokeWidth_PxOptional(string text, double expected)
    {
        Assert.Equal(expected, MermaidStyleDirectiveParser.ParseStyle(text).StrokeWidth);
    }

    [Fact]
    public void StrokeWidth_NonNumeric_GoesToExtra()
    {
        var style = MermaidStyleDirectiveParser.ParseStyle("stroke-width:thick");
        Assert.Null(style.StrokeWidth);
        Assert.Equal("stroke-width", Assert.Single(style.Extra).Key);
    }

    [Fact]
    public void Radius_FromRx_OrRy()
    {
        Assert.Equal(10, MermaidStyleDirectiveParser.ParseStyle("rx:10,ry:10").BorderRadius);
        Assert.Equal(6, MermaidStyleDirectiveParser.ParseStyle("ry:6").BorderRadius);
        Assert.Equal(4, MermaidStyleDirectiveParser.ParseStyle("rx:4px,ry:8").BorderRadius);
    }

    [Fact]
    public void DashArray_AndFontWeight()
    {
        var style = MermaidStyleDirectiveParser.ParseStyle("stroke-dasharray:5 5,font-weight:bold");
        Assert.Equal("5 5", style.StrokeDashArray);
        Assert.Equal("bold", style.FontWeight);
    }

    [Fact]
    public void EmptyStyle_IsEmpty()
    {
        Assert.True(MermaidStyleDirectiveParser.ParseStyle("").IsEmpty);
        Assert.True(MermaidStyleDirectiveParser.ParseStyle(null).IsEmpty);
        Assert.True(MermaidStyleDirectiveParser.ParseStyle(" ; ").IsEmpty);
    }

    [Fact]
    public void LaterDuplicateKey_Wins()
    {
        Assert.Equal("#222", MermaidStyleDirectiveParser.ParseStyle("fill:#111,fill:#222").FillColor);
    }

    [Fact]
    public void PairWithoutColon_KeptInExtra()
    {
        var style = MermaidStyleDirectiveParser.ParseStyle("fill:#fff,weird");
        Assert.Equal("weird", Assert.Single(style.Extra).Key);
    }

    [Fact]
    public void IconDirective_Parsed()
    {
        var doc = Doc("graph TD\n  A-->B\n  %% @icon A aws:lambda\n  %% plain comment");
        var icon = Assert.Single(doc.Icons);
        Assert.Equal(("A", "aws:lambda", 3), (icon.Id, icon.IconId, icon.Line));
    }

    [Fact]
    public void IconDirective_BeforeHeader_Ignored()
    {
        var doc = Doc("%% @icon A aws:lambda\ngraph TD\n  A-->B");
        Assert.Empty(doc.Icons);
    }

    [Fact]
    public void FrontMatterLines_AreNotDirectives()
    {
        var doc = Doc("---\nconfig:\n  theme: dark\n---\ngraph TD\n  A-->B\n  style A fill:#fff");
        Assert.Equal(7, Assert.Single(doc.NodeStyles).Line);
        Assert.Empty(doc.ClassDefs);
    }

    [Fact]
    public void ClickAndDirectionLines_AreIgnored()
    {
        var doc = Doc("graph TD\n  A-->B\n  click A \"https://x.test\"\n  direction LR");
        Assert.Empty(doc.NodeStyles);
        Assert.Empty(doc.ClassAssignments);
        Assert.Empty(doc.LinkStyles);
    }

    [Fact]
    public void Markdown_LinesAreDocumentLines()
    {
        var doc = Doc(Md("graph TD\n  A-->B\n  style A fill:#fff"), isMarkdown: true);
        Assert.Equal(8, Assert.Single(doc.NodeStyles).Line);
        Assert.True(doc.Block.IsMarkdownFence);
    }

    [Fact]
    public void Markdown_SecondBlock()
    {
        var text = "```mermaid\ngraph TD\n  X-->Y\n```\n\n```mermaid\nflowchart LR\n  A-->B\n  classDef k fill:#000\n```";
        var doc = Doc(text, isMarkdown: true, index: 1);
        Assert.Equal(9, Assert.Single(doc.ClassDefs).Line);
    }

    [Fact]
    public void Crlf_ParsesSameAsLf()
    {
        var lf = Doc("graph TD\n  A-->B\n  style A fill:#fff,stroke:#000\n  linkStyle 0 stroke:red");
        var crlf = Doc("graph TD\r\n  A-->B\r\n  style A fill:#fff,stroke:#000\r\n  linkStyle 0 stroke:red");
        Assert.Equal(lf.NodeStyles[0].Style.StrokeColor, crlf.NodeStyles[0].Style.StrokeColor);
        Assert.Equal(lf.LinkStyles[0].Line, crlf.LinkStyles[0].Line);
        Assert.Empty(crlf.NodeStyles[0].Style.Extra);
    }

    [Fact]
    public void NonFlowchart_ParseReturnsNull()
    {
        Assert.Null(MermaidStyleInspectorService.Parse("sequenceDiagram\n  A->>B: hi", false, 0));
        Assert.Null(MermaidStyleInspectorService.Parse("classDiagram\n  class A", false, 0));
    }

    [Fact]
    public void MissingBlock_ParseReturnsNull()
    {
        Assert.Null(MermaidStyleInspectorService.Parse("graph TD\n  A-->B", false, 3));
        Assert.Null(MermaidStyleInspectorService.Parse(null, false, 0));
        Assert.Null(MermaidStyleInspectorService.Parse("graph TD\n  A-->B", false, -1));
    }

    [Fact]
    public void SplitComment_KeepsComment()
    {
        var (code, comment) = MermaidStyleDirectiveParser.SplitComment("  style A fill:#fff %% note");
        Assert.Equal("  style A fill:#fff", code);
        Assert.Equal("%% note", comment);
    }

    [Fact]
    public void Directives_InsideSubgraph_Parsed()
    {
        var doc = Doc("graph TD\n  subgraph S\n    A-->B\n    style A fill:#fff\n  end");
        Assert.Equal(4, Assert.Single(doc.NodeStyles).Line);
    }

    [Fact]
    public void MultipleDirectives_InSourceOrder()
    {
        var doc = Doc("graph TD\n  A-->B\n  classDef x fill:#111\n  class A x\n  classDef y fill:#222\n  class B y");
        Assert.Equal(new[] { 3, 5 }, doc.ClassDefs.Select(d => d.Line));
        Assert.Equal(new[] { "x", "y" }, doc.ClassAssignments.Select(a => a.ClassName));
    }
}
