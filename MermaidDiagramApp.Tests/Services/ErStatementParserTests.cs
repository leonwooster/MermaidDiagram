using MermaidDiagramApp.Services;

namespace MermaidDiagramApp.Tests.Services;

/// <summary><see cref="ErStatementParser"/>: entity blocks, attributes, relationships and implicit entities.</summary>
public class ErStatementParserTests
{
    private static ErDiagramModel Parse(string text, bool isMarkdown = false, int index = 0)
    {
        var (lines, block) = ExtendedCanvasAssert.BlockOf(text, isMarkdown, index);
        return ErStatementParser.Parse(lines, block)!;
    }

    [Fact]
    public void NonErBlock_ReturnsNull()
    {
        var (lines, block) = ExtendedCanvasAssert.BlockOf("classDiagram\n  class A", false, 0);
        Assert.Null(ErStatementParser.Parse(lines, block));
    }

    [Fact]
    public void EntityBlock_WithAttributes()
    {
        var model = Parse("erDiagram\n  CUSTOMER {\n    string name PK \"full name\"\n    int id PK, FK\n    varchar(255) email UK\n  }");
        var entity = Assert.Single(model.Entities);
        var block = Assert.Single(entity.Blocks);
        Assert.Equal((2, 6), (block.StartLine, block.EndLine));
        Assert.Equal(new[] { "name", "id", "email" }, block.Attributes.Select(a => a.Name));
        Assert.Equal(new[] { "string", "int", "varchar(255)" }, block.Attributes.Select(a => a.Type));
        Assert.Equal(new[] { "PK", "PK, FK", "UK" }, block.Attributes.Select(a => a.Keys));
        Assert.Equal("full name", block.Attributes[0].Comment);
        Assert.Equal(new[] { 3, 4, 5 }, block.Attributes.Select(a => a.Line));
    }

    [Theory]
    [InlineData("CUSTOMER {", "CUSTOMER")]
    [InlineData("LINE-ITEM{", "LINE-ITEM")]
    [InlineData("p[\"Person\"] {", "p")]
    [InlineData("_x {  ", "_x")]
    public void BlockStartForms(string line, string name)
    {
        var model = Parse("erDiagram\n  " + line + "\n  }");
        Assert.Equal(name, Assert.Single(model.Entities).Name);
        Assert.Equal(ErDiagramLineKind.BlockStart, model.Lines[1].Kind);
        Assert.Equal(ErDiagramLineKind.BlockEnd, model.Lines[2].Kind);
    }

    [Theory]
    [InlineData("A ||--|| B : x", "||", "||", true, "x")]
    [InlineData("A |o..o| B : \"may have\"", "|o", "o|", false, "may have")]
    [InlineData("A }|--|{ B : many", "}|", "|{", true, "many")]
    [InlineData("A }o..o{ B : \"\"", "}o", "o{", false, "")]
    [InlineData("A ||--o{ B:places", "||", "o{", true, "places")]
    [InlineData("A ||--o{ B : has many  ", "||", "o{", true, "has many")]
    public void Relationships(string line, string left, string right, bool identifying, string label)
    {
        var relationship = Assert.Single(Parse("erDiagram\n  " + line).Relationships);
        Assert.Equal(("A", "B", left, right, identifying, label, 2, 0),
            (relationship.Left, relationship.Right, relationship.LeftSymbol, relationship.RightSymbol, relationship.Identifying, relationship.Label, relationship.Line, relationship.Occurrence));
    }

    [Fact]
    public void Relationship_EntityAliasIsStrippedFromName()
    {
        var relationship = Assert.Single(Parse("erDiagram\n  p[\"Person\"] ||--o{ CAR : drives").Relationships);
        Assert.Equal("p", relationship.Left);
    }

    [Fact]
    public void Occurrence_CountsSameWrittenPairOnly()
    {
        var model = Parse("erDiagram\n  A ||--o{ B : one\n  B ||--o{ A : rev\n  A ||--o{ B : two\n  A ||--o{ C : other");
        Assert.Equal(new[] { 0, 0, 1, 0 }, model.Relationships.Select(r => r.Occurrence));
    }

    [Fact]
    public void ImplicitEntities_FromRelationships()
    {
        var model = Parse("erDiagram\n  CUSTOMER ||--o{ ORDER : places\n  ORDER {\n    int id\n  }");
        Assert.Equal(new[] { "CUSTOMER", "ORDER" }, model.Entities.Select(e => e.Name));
        Assert.True(model.Find("CUSTOMER")!.IsImplicit);
        Assert.False(model.Find("ORDER")!.IsImplicit);
        Assert.Equal(2, model.Find("ORDER")!.FirstLine);
        Assert.Null(model.Find("customer"));
    }

    [Fact]
    public void BareEntityLines()
    {
        var model = Parse("erDiagram\n  CUSTOMER\n  ORDER[\"Order\"]\n  direction LR");
        Assert.Equal(new[] { "CUSTOMER", "ORDER" }, model.Entities.Select(e => e.Name));
        Assert.Equal(new[] { 2 }, model.Find("CUSTOMER")!.BareLines);
        Assert.Equal(ErDiagramLineKind.Directive, model.Lines[3].Kind);
    }

    [Fact]
    public void OneLineEmptyBlock()
    {
        var entity = Assert.Single(Parse("erDiagram\n  PRODUCT { }").Entities);
        var block = Assert.Single(entity.Blocks);
        Assert.Equal((2, 2, 0), (block.StartLine, block.EndLine, block.Attributes.Count));
    }

    [Fact]
    public void MultipleBlocksOfSameEntity_AreMerged()
    {
        var entity = Assert.Single(Parse("erDiagram\n  A {\n    int x\n  }\n  A {\n    int y\n  }").Entities);
        Assert.Equal(2, entity.Blocks.Count);
        Assert.Equal(new[] { "x", "y" }, entity.Attributes.Select(a => a.Name));
    }

    [Theory]
    [InlineData("style CUSTOMER fill:#f9f")]
    [InlineData("classDef hot fill:#f00")]
    [InlineData("class CUSTOMER hot")]
    [InlineData("title Shop")]
    [InlineData("accTitle: x")]
    public void Directives_AreNotEntities(string line)
    {
        var model = Parse("erDiagram\n  " + line);
        Assert.Empty(model.Entities);
        Assert.Equal(ErDiagramLineKind.Directive, model.Lines[1].Kind);
    }

    [Fact]
    public void RelationshipInsideBlock_IsAnAttributeLine()
    {
        var model = Parse("erDiagram\n  A {\n    string b\n  }\n  %% A ||--o{ X : c");
        Assert.Single(model.Entities);
        Assert.Empty(model.Relationships);
        Assert.Equal(ErDiagramLineKind.Comment, model.Lines[4].Kind);
    }

    [Fact]
    public void UnclosedBlock_IsFlagged()
    {
        var model = Parse("erDiagram\n  A {\n    int x");
        Assert.True(model.HasOpenBlock);
        Assert.Equal(0, Assert.Single(model.Find("A")!.Blocks).EndLine);
    }

    [Fact]
    public void MarkdownAndCrlf_UseDocumentLines()
    {
        var text = "# t\r\n```mermaid\r\nerDiagram\r\n  A ||--o{ B : x\r\n```\r\n";
        var model = Parse(text, isMarkdown: true);
        Assert.Equal(4, Assert.Single(model.Relationships).Line);
    }
}
