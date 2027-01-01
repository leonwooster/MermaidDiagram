using System.Linq;
using MermaidDiagramApp.Models;
using MermaidDiagramApp.Services;
using static MermaidDiagramApp.Tests.Services.DrawioConversionTestHelper;

namespace MermaidDiagramApp.Tests.Services;

public class MermaidToDrawioErTests
{
    private const string Shop = "erDiagram\n    CUSTOMER ||--o{ ORDER : places\n    ORDER ||--|{ LINE-ITEM : contains\n    CUSTOMER {\n        string name PK \"full name\"\n        int age\n        string email UK\n    }\n";

    [Fact]
    public void Entities_AreStackLayoutSwimlanes()
    {
        var customer = Cell(ExportPage(Shop), "CUSTOMER");
        Assert.True(customer.Style.HasBaseStyle("swimlane"));
        Assert.Equal("stackLayout", customer.Style.Get("childLayout"));
        Assert.Equal("26", customer.Style.Get("startSize"));
        Assert.Equal("CUSTOMER", customer.Value);
        Assert.Equal("entity", customer.GetAttribute("mdd-kind"));
    }

    [Fact]
    public void Attributes_AreRows()
    {
        var page = ExportPage(Shop);
        var rows = page.ChildrenOf("n-CUSTOMER").ToList();
        Assert.Equal(3, rows.Count);
        Assert.All(rows, r => Assert.Equal("row", r.GetAttribute("mdd-kind")));
        Assert.Equal("string name PK &quot;full name&quot;", rows[0].Value);
        Assert.Equal("int age", rows[1].Value);
        Assert.Equal("string email UK", rows[2].Value);
    }

    [Fact]
    public void Rows_AreStackedBelowTheHeader()
    {
        var rows = ExportPage(Shop).ChildrenOf("n-CUSTOMER").ToList();
        Assert.Equal(26, rows[0].Geometry!.Y);
        Assert.Equal(52, rows[1].Geometry!.Y);
        Assert.Equal(78, rows[2].Geometry!.Y);
    }

    [Fact]
    public void EntityHeight_FitsRows()
    {
        Assert.Equal(26 + 3 * 26, Cell(ExportPage(Shop), "CUSTOMER").Geometry!.Height);
    }

    [Fact]
    public void RowStyle_IsLeftAlignedText()
    {
        var row = ExportPage(Shop).ChildrenOf("n-CUSTOMER").First();
        Assert.True(row.Style.HasBaseStyle("text"));
        Assert.Equal("left", row.Style.Get("align"));
        Assert.Equal("none", row.Style.Get("fillColor"));
    }

    [Fact]
    public void ImplicitEntities_AreCreated_WithoutRows()
    {
        var page = ExportPage(Shop);
        Assert.Empty(page.ChildrenOf("n-ORDER"));
        Assert.Equal("LINE-ITEM", Cell(page, "LINE-ITEM").Value);
    }

    [Theory]
    [InlineData("||", "||", "ERmandOne", "ERmandOne")]
    [InlineData("|o", "o|", "ERzeroToOne", "ERzeroToOne")]
    [InlineData("}|", "|{", "ERoneToMany", "ERoneToMany")]
    [InlineData("}o", "o{", "ERzeroToMany", "ERzeroToMany")]
    [InlineData("||", "o{", "ERmandOne", "ERzeroToMany")]
    [InlineData("|o", "|{", "ERzeroToOne", "ERoneToMany")]
    public void Cardinalities_MapToErArrows(string left, string right, string start, string end)
    {
        var edge = ExportPage("erDiagram\n    A " + left + "--" + right + " B : rel\n").Edges.Single();
        Assert.Equal(start, edge.Style.Get("startArrow"));
        Assert.Equal(end, edge.Style.Get("endArrow"));
        Assert.Equal("entityRelationEdgeStyle", edge.Style.Get("edgeStyle"));
    }

    [Fact]
    public void NonIdentifying_IsDashed()
    {
        Assert.True(ExportPage("erDiagram\n    A ||..o{ B : rel\n").Edges.Single().Style.IsTrue("dashed"));
        Assert.False(ExportPage("erDiagram\n    A ||--o{ B : rel\n").Edges.Single().Style.IsTrue("dashed"));
    }

    [Fact]
    public void Relationship_LabelIsTheValue()
    {
        Assert.Equal("places", ExportPage(Shop).Edges.First().Value);
    }

    [Fact]
    public void QuotedLabel_IsUnquoted()
    {
        Assert.Equal("is part of", ExportPage("erDiagram\n    A ||--o{ B : \"is part of\"\n").Edges.Single().Value);
    }

    [Fact]
    public void Relationship_EndsAreTheEntities()
    {
        var edge = ExportPage(Shop).Edges.First();
        Assert.Equal("n-CUSTOMER", edge.SourceId);
        Assert.Equal("n-ORDER", edge.TargetId);
    }

    [Fact]
    public void Relationship_StoresExactCardinality()
    {
        Assert.Equal("||--o{", ExportPage(Shop).Edges.First().GetAttribute("mdd-cardinality"));
    }

    [Fact]
    public void Entities_DoNotOverlap()
    {
        var boxes = ExportPage(Shop).Vertices.Where(v => v.ParentId == "1").Select(v => v.Geometry!.Bounds).ToList();
        for (var i = 0; i < boxes.Count; i++)
            for (var j = i + 1; j < boxes.Count; j++)
                Assert.False(boxes[i].Intersects(boxes[j]));
    }

    [Fact]
    public void EntityWidth_FitsTheLongestRow()
    {
        var page = ExportPage("erDiagram\n    A {\n        string a_really_long_attribute_name_here PK \"and a comment\"\n    }\n");
        Assert.True(Cell(page, "A").Geometry!.Width > 300);
    }

    [Fact]
    public void Counts_ExcludeRows()
    {
        var result = ExportOk(Shop);
        Assert.Equal(3, result.Shapes);
        Assert.Equal(2, result.Connectors);
        Assert.Equal(DrawioDiagramKind.Er, result.Kind);
    }

    [Fact]
    public void Metadata_TypeIsEr()
    {
        var info = DrawioRoundTripMetadata.Read(ExportPage(Shop))!;
        Assert.Equal("er", info.Type);
        Assert.Equal("erDiagram", info.Header);
    }

    [Fact]
    public void RowIds_AreDeterministic()
    {
        var rows = ExportPage(Shop).ChildrenOf("n-CUSTOMER").Select(r => r.Id).ToList();
        Assert.Equal(new[] { "r-CUSTOMER-0", "r-CUSTOMER-1", "r-CUSTOMER-2" }, rows);
    }

    [Fact]
    public void SelfRelationship_IsExported()
    {
        var edge = ExportPage("erDiagram\n    EMP ||--o{ EMP : manages\n").Edges.Single();
        Assert.Equal(edge.SourceId, edge.TargetId);
    }

    [Fact]
    public void MultipleBlocks_ForOneEntity_AreMerged()
    {
        var page = ExportPage("erDiagram\n    A {\n        int x\n    }\n    A {\n        int y\n    }\n");
        Assert.Equal(2, page.ChildrenOf("n-A").Count());
    }

    [Fact]
    public void AttributeComment_WithoutKeys()
    {
        Assert.Equal("int n &quot;count&quot;", ExportPage("erDiagram\n    A {\n        int n \"count\"\n    }\n").ChildrenOf("n-A").Single().Value);
    }

    [Fact]
    public void MultipleKeys_AreJoined()
    {
        Assert.Equal("int id PK, FK", ExportPage("erDiagram\n    A {\n        int id PK,FK\n    }\n").ChildrenOf("n-A").Single().Value);
    }
}
