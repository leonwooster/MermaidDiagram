using System.Linq;
using MermaidDiagramApp.Models;
using MermaidDiagramApp.Services;
using static MermaidDiagramApp.Tests.Services.DrawioConversionTestHelper;

namespace MermaidDiagramApp.Tests.Services;

public class MermaidToDrawioClassTests
{
    private const string Zoo = "classDiagram\n    class Animal {\n        +String name\n        +int age\n        +eat() void\n        +sleep()\n    }\n    class Duck\n    Animal <|-- Duck\n";

    [Fact]
    public void Class_IsStackLayoutSwimlane()
    {
        var animal = Cell(ExportPage(Zoo), "Animal");
        Assert.True(animal.Style.HasBaseStyle("swimlane"));
        Assert.Equal("stackLayout", animal.Style.Get("childLayout"));
        Assert.Equal("class", animal.GetAttribute("mdd-kind"));
        Assert.Equal("Animal", animal.Value);
    }

    [Fact]
    public void Members_SplitIntoAttributesSeparatorMethods()
    {
        var children = ExportPage(Zoo).ChildrenOf("n-Animal").ToList();
        Assert.Equal(new[] { "row", "row", "separator", "row", "row" }, children.Select(c => c.GetAttribute("mdd-kind")).ToArray());
        Assert.Equal("+String name", children[0].Value);
        Assert.Equal("+eat() void", children[3].Value);
        Assert.Equal("attribute", children[0].GetAttribute("mdd-member"));
        Assert.Equal("method", children[3].GetAttribute("mdd-member"));
    }

    [Fact]
    public void Separator_IsALine()
    {
        var separator = CellsOfKind(ExportPage(Zoo), "separator").First();
        Assert.True(separator.Style.HasBaseStyle("line"));
        Assert.Equal(8, separator.Geometry!.Height);
    }

    [Fact]
    public void EmptyClass_StillHasASeparator()
    {
        var page = ExportPage(Zoo);
        Assert.Single(page.ChildrenOf("n-Duck"));
    }

    [Fact]
    public void Annotation_IsPrefixedToHeader()
    {
        var header = Cell(ExportPage("classDiagram\n    class Shape\n    <<interface>> Shape\n"), "Shape");
        Assert.Equal("&lt;&lt;interface&gt;&gt;<br>Shape", header.Value);
    }

    [Fact]
    public void Generics_BecomeAngleBrackets()
    {
        var page = ExportPage("classDiagram\n    class Box~T~ {\n        +List~T~ items\n    }\n");
        Assert.Equal("Box&lt;T&gt;", Cell(page, "Box").Value);
        Assert.Equal("+List&lt;T&gt; items", page.ChildrenOf("n-Box").First().Value);
    }

    [Fact]
    public void ClassLabel_IsUsedAsHeader()
    {
        Assert.Equal("Nice Name", Cell(ExportPage("classDiagram\n    class A[\"Nice Name\"]\n"), "A").Value);
    }

    [Fact]
    public void OneLinerMembers_AreRows()
    {
        var page = ExportPage("classDiagram\n    Car : +drive()\n    Car : +int wheels\n");
        var kinds = page.ChildrenOf("n-Car").Select(c => c.GetAttribute("mdd-member") ?? c.GetAttribute("mdd-kind")).ToList();
        Assert.Equal(new[] { "attribute", "separator", "method" }, kinds);
    }

    [Theory]
    [InlineData("A <|-- B", "n-B", "n-A", "block", "0", false, "inheritance")]
    [InlineData("A --|> B", "n-A", "n-B", "block", "0", false, "inheritance")]
    [InlineData("A *-- B", "n-B", "n-A", "diamondThin", "1", false, "composition")]
    [InlineData("A o-- B", "n-B", "n-A", "diamondThin", "0", false, "aggregation")]
    [InlineData("A --> B", "n-A", "n-B", "open", "0", false, "association")]
    [InlineData("A <-- B", "n-B", "n-A", "open", "0", false, "association")]
    [InlineData("A ..> B", "n-A", "n-B", "open", "0", true, "dependency")]
    [InlineData("A ..|> B", "n-A", "n-B", "block", "0", true, "realization")]
    [InlineData("A <|.. B", "n-B", "n-A", "block", "0", true, "realization")]
    [InlineData("A -- B", "n-A", "n-B", "none", null, false, "link")]
    [InlineData("A .. B", "n-A", "n-B", "none", null, true, "link-dashed")]
    public void Relationships_NormaliseTheHeadToTheTarget(string line, string source, string target, string endArrow, string? endFill, bool dashed, string kind)
    {
        var edge = ExportPage("classDiagram\n    " + line + "\n").Edges.Single();
        Assert.Equal(source, edge.SourceId);
        Assert.Equal(target, edge.TargetId);
        Assert.Equal(endArrow, edge.Style.Get("endArrow"));
        Assert.Equal(endFill, edge.Style.Get("endFill"));
        Assert.Equal(dashed, edge.Style.IsTrue("dashed"));
        Assert.Equal(kind, edge.GetAttribute("mdd-relation"));
    }

    [Fact]
    public void Cardinalities_BecomeEdgeLabels()
    {
        var page = ExportPage("classDiagram\n    Customer \"1\" --> \"*\" Order : places\n");
        var edge = page.Edges.Single();
        Assert.Equal("places", edge.Value);
        var cards = CellsOfKind(page, "cardinality");
        Assert.Equal(2, cards.Length);
        Assert.All(cards, c => Assert.Equal(edge.Id, c.ParentId));
        Assert.Equal("1", cards.Single(c => c.GetAttribute("mdd-end") == "source").Value);
        Assert.Equal("*", cards.Single(c => c.GetAttribute("mdd-end") == "target").Value);
    }

    [Fact]
    public void Cardinalities_FollowNormalisation()
    {
        var page = ExportPage("classDiagram\n    Whole \"1\" *-- \"many\" Part\n");
        var cards = CellsOfKind(page, "cardinality");
        Assert.Equal("many", cards.Single(c => c.GetAttribute("mdd-end") == "source").Value);
        Assert.Equal("1", cards.Single(c => c.GetAttribute("mdd-end") == "target").Value);
    }

    [Fact]
    public void Cardinality_Geometry_IsRelativeToTheEdge()
    {
        var card = CellsOfKind(ExportPage("classDiagram\n    A \"1\" --> B\n"), "cardinality").Single();
        Assert.True(card.Geometry!.Relative);
        Assert.Equal(-1, card.Geometry.X);
        Assert.False(card.Connectable);
    }

    [Fact]
    public void Namespaces_BecomeContainers()
    {
        var page = ExportPage("classDiagram\n    namespace Shapes {\n        class Circle\n        class Square\n    }\n");
        var ns = Cell(page, "Shapes");
        Assert.Equal("namespace", ns.GetAttribute("mdd-kind"));
        Assert.Equal(ns.Id, Cell(page, "Circle").ParentId);
        Assert.Equal(ns.Id, Cell(page, "Square").ParentId);
    }

    [Fact]
    public void Notes_AreSkipped_WithWarning()
    {
        Assert.Contains(ExportOk("classDiagram\n    class A\n    note for A \"hello\"\n").Warnings, w => w.Code == "W-NOTE-SKIPPED");
    }

    [Fact]
    public void Counts_And_Kind()
    {
        var result = ExportOk(Zoo);
        Assert.Equal(2, result.Shapes);
        Assert.Equal(1, result.Connectors);
        Assert.Equal(DrawioDiagramKind.Class, result.Kind);
    }

    [Fact]
    public void Classes_DoNotOverlap()
    {
        var boxes = ExportPage("classDiagram\n    A <|-- B\n    A <|-- C\n    C *-- D\n").Vertices.Where(v => v.ParentId == "1").Select(v => v.Geometry!.Bounds).ToList();
        for (var i = 0; i < boxes.Count; i++)
            for (var j = i + 1; j < boxes.Count; j++)
                Assert.False(boxes[i].Intersects(boxes[j]));
    }

    [Fact]
    public void Members_AreHtmlEscaped()
    {
        Assert.Equal("+compare(a &amp; b) bool", ExportPage("classDiagram\n    class A {\n        +compare(a & b) bool\n    }\n").ChildrenOf("n-A").Last().Value);
    }

    [Fact]
    public void Metadata_TypeIsClass()
    {
        Assert.Equal("class", DrawioRoundTripMetadata.Read(ExportPage(Zoo))!.Type);
    }
}
