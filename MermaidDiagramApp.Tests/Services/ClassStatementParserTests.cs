using MermaidDiagramApp.Services;

namespace MermaidDiagramApp.Tests.Services;

/// <summary><see cref="ClassStatementParser"/>: declarations, bodies, members, stereotypes, namespaces and relationships.</summary>
public class ClassStatementParserTests
{
    private static ClassModel Parse(string text, bool isMarkdown = false, int index = 0)
    {
        var (lines, block) = ExtendedCanvasAssert.BlockOf(text, isMarkdown, index);
        return ClassStatementParser.Parse(lines, block)!;
    }

    [Fact]
    public void NonClassBlock_ReturnsNull()
    {
        var (lines, block) = ExtendedCanvasAssert.BlockOf("erDiagram\n  A ||--o{ B : x", false, 0);
        Assert.Null(ClassStatementParser.Parse(lines, block));
    }

    [Theory]
    [InlineData("class Animal", "Animal", null, null)]
    [InlineData("class Box~T~", "Box", "~T~", null)]
    [InlineData("class Svc[\"Payment service\"]", "Svc", null, "Payment service")]
    [InlineData("class Node:::hot", "Node", null, null)]
    [InlineData("class Map~K, V~[\"Map\"]", "Map", "~K, V~", "Map")]
    public void DeclarationForms(string line, string name, string? generic, string? label)
    {
        var info = Assert.Single(Parse("classDiagram\n  " + line).Classes);
        var declaration = Assert.Single(info.Declarations);
        Assert.Equal((name, generic, label, 2, 2, false), (declaration.Name, declaration.Generic, declaration.Label, declaration.StartLine, declaration.EndLine, declaration.HasBody));
    }

    [Fact]
    public void ClassBody_MembersAndAnnotation()
    {
        var info = Assert.Single(Parse("classDiagram\n  class Shape~T~ {\n    <<interface>>\n    +area() double\n    -String name\n  }").Classes);
        var declaration = Assert.Single(info.Declarations);
        Assert.Equal((2, 6, true, "~T~"), (declaration.StartLine, declaration.EndLine, declaration.HasBody, declaration.Generic));
        Assert.Equal(new[] { "interface" }, info.Stereotypes);
        Assert.Equal(new[] { "+area() double", "-String name" }, info.Members.Select(m => m.Text));
        Assert.All(info.Members, m => Assert.True(m.InBody));
    }

    [Fact]
    public void OneLinerMembersAndStereotypeLines()
    {
        var model = Parse("classDiagram\n  Duck : +swim()\n  Duck : -int age\n  <<abstract>> Duck");
        var info = Assert.Single(model.Classes);
        Assert.False(info.IsDeclared);
        Assert.Equal(new[] { 2, 3 }, info.Members.Select(m => m.Line));
        Assert.Equal(new[] { "+swim()", "-int age" }, info.Members.Select(m => m.Text));
        Assert.Equal(new[] { 4 }, info.StereotypeLines);
        Assert.Equal(new[] { "abstract" }, info.Stereotypes);
    }

    [Theory]
    [InlineData("A <|-- B", "A", "B", "<|--", null)]
    [InlineData("A *-- B", "A", "B", "*--", null)]
    [InlineData("A o-- B : has", "A", "B", "o--", "has")]
    [InlineData("A --> B", "A", "B", "-->", null)]
    [InlineData("A ..> B", "A", "B", "..>", null)]
    [InlineData("A <|.. B", "A", "B", "<|..", null)]
    [InlineData("A -- B", "A", "B", "--", null)]
    [InlineData("A .. B", "A", "B", "..", null)]
    [InlineData("A --|> B", "A", "B", "--|>", null)]
    [InlineData("A<|--B", "A", "B", "<|--", null)]
    [InlineData("Zoo-->Animal", "Zoo", "Animal", "-->", null)]
    [InlineData("Zoo o-- Animal", "Zoo", "Animal", "o--", null)]
    [InlineData("Box~T~ --> Item", "Box", "Item", "-->", null)]
    public void RelationshipArrows(string line, string left, string right, string arrow, string? label)
    {
        var relationship = Assert.Single(Parse("classDiagram\n  " + line).Relationships);
        Assert.Equal((left, right, arrow, label, 2), (relationship.Left, relationship.Right, relationship.Arrow, relationship.Label, relationship.Line));
    }

    [Fact]
    public void Relationship_Cardinalities()
    {
        var relationship = Assert.Single(Parse("classDiagram\n  Customer \"1\" --> \"*\" Ticket : buys").Relationships);
        Assert.Equal(("Customer", "1", "*", "Ticket", "buys"), (relationship.Left, relationship.LeftCardinality, relationship.RightCardinality, relationship.Right, relationship.Label));
    }

    [Fact]
    public void Occurrence_CountsSameWrittenPair()
    {
        var model = Parse("classDiagram\n  A --> B\n  B --> A\n  A ..> B");
        Assert.Equal(new[] { 0, 0, 1 }, model.Relationships.Select(r => r.Occurrence));
    }

    [Fact]
    public void ImplicitClasses_FromRelationshipsInFirstSeenOrder()
    {
        var model = Parse("classDiagram\n  Animal <|-- Duck\n  class Fish\n  Animal <|-- Fish");
        Assert.Equal(new[] { "Animal", "Duck", "Fish" }, model.Classes.Select(c => c.Name));
        Assert.False(model.Find("Duck")!.IsDeclared);
        Assert.True(model.Find("Fish")!.IsDeclared);
        Assert.Same(model.Find("Fish"), model.Find("Fish~T~"));
        Assert.Null(model.Find("fish"));
    }

    [Fact]
    public void Namespaces_ContainClasses()
    {
        var model = Parse("classDiagram\n  namespace Zoo {\n    class Lion\n    class Cage {\n      +lock()\n    }\n  }\n  Lion --> Cage");
        var ns = Assert.Single(model.Namespaces);
        Assert.Equal(("Zoo", 2, 7), (ns.Name, ns.StartLine, ns.EndLine));
        Assert.Equal("Zoo", Assert.Single(model.Find("Lion")!.Declarations).Namespace);
        Assert.Equal((4, 6), (model.Find("Cage")!.Declarations[0].StartLine, model.Find("Cage")!.Declarations[0].EndLine));
        Assert.Equal(ClassLineKind.NamespaceEnd, model.Lines[6].Kind);
        Assert.Null(model.Lines[7].Namespace);
    }

    [Theory]
    [InlineData("note for Animal \"x\"", "Note", "Animal")]
    [InlineData("note \"general\"", "Note", null)]
    [InlineData("click Animal href \"https://x\"", "Directive", "Animal")]
    [InlineData("link Animal \"https://x\"", "Directive", "Animal")]
    [InlineData("callback Animal \"cb\"", "Directive", "Animal")]
    [InlineData("style Animal fill:#f9f", "Directive", "Animal")]
    [InlineData("cssClass \"Animal,Duck\" hot", "Directive", null)]
    [InlineData("direction RL", "Directive", null)]
    public void NotesAndDirectives(string line, string kind, string? target)
    {
        var model = Parse("classDiagram\n  " + line);
        Assert.Equal((Enum.Parse<ClassLineKind>(kind), target), (model.Lines[1].Kind, model.Lines[1].Target));
        Assert.Empty(model.Classes);
    }

    [Fact]
    public void OneLineEmptyBody_IsADeclarationWithoutBody()
    {
        var declaration = Assert.Single(Assert.Single(Parse("classDiagram\n  class A {}").Classes).Declarations);
        Assert.Equal((2, 2, false), (declaration.StartLine, declaration.EndLine, declaration.HasBody));
    }

    [Fact]
    public void UnclosedBodyOrNamespace_IsFlagged()
    {
        Assert.True(Parse("classDiagram\n  class A {\n    +x").HasOpenBlock);
        Assert.True(Parse("classDiagram\n  namespace N {\n    class A").HasOpenBlock);
        Assert.False(Parse("classDiagram\n  class A {\n  }").HasOpenBlock);
    }

    [Fact]
    public void MarkdownCrlfAndTabs_UseDocumentLines()
    {
        var model = Parse("x\r\n~~~mermaid\r\nclassDiagram-v2\r\n\tclass A\r\n\tA --> B\r\n~~~", isMarkdown: true);
        Assert.Equal(4, model.Find("A")!.Declarations[0].StartLine);
        Assert.Equal(5, Assert.Single(model.Relationships).Line);
    }

    [Fact]
    public void BareName_StripsGenerics()
    {
        Assert.Equal("Box", ClassStatementParser.BareName("Box~T~"));
        Assert.Equal("Map", ClassStatementParser.BareName(" Map~K,V~ "));
        Assert.Equal("Plain", ClassStatementParser.BareName("Plain"));
    }
}
