using MermaidDiagramApp.Services;
using H = MermaidDiagramApp.Tests.Services.ExtendedCanvasAssert;

namespace MermaidDiagramApp.Tests.Services;

/// <summary>Canvas Edit for class diagrams: classes, members, relationships and cascading deletes (§3.3.2).</summary>
public class ClassCanvasEditTests
{
    private const string Diagram =
        "classDiagram\n" +
        "»class Animal {\n" +
        "»»+String name\n" +
        "»»+eat()\n" +
        "»}\n" +
        "»class Duck\n" +
        "»Animal <|-- Duck";

    private static H.Operation Op(Func<string, int, bool, CanvasEditResult> f) => (s, d, m) => f(s, d, m);

    #region AddClass

    [Theory]
    [MemberData(nameof(H.Hosts), MemberType = typeof(H))]
    public void AddClass_AppendsAtEndOfBody(H.Host host, string indent)
    {
        var result = H.Check(Diagram, Diagram + "\n»class Fish",
            Op((s, d, m) => MermaidExtendedCanvasEditService.AddClass(s, d, "Fish", isMarkdown: m)), host, indent);
        Assert.Equal("Fish", result.NodeId);
        Assert.Equal((H.IsMarkdown(host) ? 10 : 0) + 8, result.ModifiedLine);
        Assert.Equal("Added class Fish", result.Summary);
    }

    [Theory]
    [MemberData(nameof(H.Hosts), MemberType = typeof(H))]
    public void AddClass_WithStereotype_WritesBlock(H.Host host, string indent)
    {
        H.Check(Diagram, Diagram + "\n»class Shape {\n»»<<interface>>\n»}",
            Op((s, d, m) => MermaidExtendedCanvasEditService.AddClass(s, d, "Shape", "interface", m)), host, indent);
    }

    [Theory]
    [InlineData("Interface", "interface")]
    [InlineData("<<service>>", "service")]
    [InlineData("ENUMERATION", "enumeration")]
    [InlineData("abstract", "abstract")]
    [InlineData("Data Model", "Data Model")]
    [InlineData("value-object_2", "value-object_2")]
    public void AddClass_StereotypeWhitelistAndCustom(string stereotype, string written)
    {
        H.Check(Diagram, Diagram + "\n»class Shape {\n»»<<" + written + ">>\n»}",
            Op((s, d, m) => MermaidExtendedCanvasEditService.AddClass(s, d, "Shape", stereotype, m)));
    }

    [Theory]
    [InlineData("x!")]
    [InlineData("1abc")]
    [InlineData("<<a>b>>")]
    [InlineData("abcdefghijklmnopqrstuvwxyz0123456")]
    public void AddClass_BadStereotype_Fails(string stereotype)
    {
        H.Failure(Diagram, Op((s, d, m) => MermaidExtendedCanvasEditService.AddClass(s, d, "Shape", stereotype, m)),
            "Stereotypes use letters, digits, spaces, _ and - (up to 31 characters)");
    }

    [Fact]
    public void AddClass_EmptyOrWhitespaceStereotype_WritesPlainClass()
    {
        H.Check(Diagram, Diagram + "\n»class Shape", Op((s, d, m) => MermaidExtendedCanvasEditService.AddClass(s, d, "Shape", "  ", m)));
    }

    [Fact]
    public void AddClass_Generic()
    {
        var result = H.Check(Diagram, Diagram + "\n»class Box~T~", Op((s, d, m) => MermaidExtendedCanvasEditService.AddClass(s, d, "Box~T~", isMarkdown: m)));
        Assert.Equal("Box", result.NodeId);
        H.Failure(Diagram + "\n»class Box~T~", Op((s, d, m) => MermaidExtendedCanvasEditService.AddClass(s, d, "Box", isMarkdown: m)), "Class 'Box' already exists");
    }

    [Theory]
    [InlineData("Animal")]
    [InlineData("Duck")]
    [InlineData("Animal~T~")]
    public void AddClass_Duplicate_Fails(string name)
    {
        H.Failure(Diagram, Op((s, d, m) => MermaidExtendedCanvasEditService.AddClass(s, d, name, isMarkdown: m)), $"Class '{name.Split('~')[0]}' already exists");
    }

    [Fact]
    public void AddClass_DuplicateImplicitAndCaseSensitive()
    {
        H.Failure("classDiagram\n»A --> B", Op((s, d, m) => MermaidExtendedCanvasEditService.AddClass(s, d, "B", isMarkdown: m)), "Class 'B' already exists");
        Assert.True(MermaidExtendedCanvasEditService.AddClass(H.Wrap(Diagram, H.Host.Mmd), 0, "animal").Success);
    }

    [Theory]
    [InlineData("namespace")]
    [InlineData("Class")]
    [InlineData("note")]
    [InlineData("cssClass")]
    public void AddClass_Reserved_Fails(string name)
    {
        H.Failure(Diagram, Op((s, d, m) => MermaidExtendedCanvasEditService.AddClass(s, d, name, isMarkdown: m)), $"'{name}' is a reserved word in Mermaid");
    }

    [Theory]
    [InlineData("")]
    [InlineData("1A")]
    [InlineData("A-B")]
    [InlineData("A B")]
    [InlineData("Box~T")]
    public void AddClass_InvalidName_Fails(string name)
    {
        H.Failure(Diagram, Op((s, d, m) => MermaidExtendedCanvasEditService.AddClass(s, d, name, isMarkdown: m)), "Use letters, digits and _ (start with a letter); generics as Name~T~");
    }

    [Fact]
    public void AddClass_OutputReparses()
    {
        var source = H.Wrap(Diagram, H.Host.MarkdownCrlf);
        var result = MermaidExtendedCanvasEditService.AddClass(source, 1, "Shape", "abstract");
        var (lines, block) = H.BlockOf(result.UpdatedSource, true, 1);
        var info = ClassStatementParser.Parse(lines, block)!.Find("Shape")!;
        Assert.True(Assert.Single(info.Declarations).HasBody);
        Assert.Equal(new[] { "abstract" }, info.Stereotypes);
    }

    #endregion

    #region AddClassMember

    [Theory]
    [MemberData(nameof(H.Hosts), MemberType = typeof(H))]
    public void AddMember_ClassWithBody_InsertsBeforeBrace(H.Host host, string indent)
    {
        var result = H.Check(Diagram, Diagram.Replace("»»+eat()\n", "»»+eat()\n»»+sleep()\n"),
            Op((s, d, m) => MermaidExtendedCanvasEditService.AddClassMember(s, d, "Animal", "+", "sleep", true, m)), host, indent);
        Assert.Equal("Added method +sleep() to Animal", result.Summary);
        Assert.Equal((H.IsMarkdown(host) ? 10 : 0) + 5, result.ModifiedLine);
    }

    [Theory]
    [MemberData(nameof(H.Hosts), MemberType = typeof(H))]
    public void AddMember_DeclaredWithoutBody_WritesOneLinerAfterDeclaration(H.Host host, string indent)
    {
        H.Check(Diagram, Diagram.Replace("»class Duck\n", "»class Duck\n»Duck : -int age\n"),
            Op((s, d, m) => MermaidExtendedCanvasEditService.AddClassMember(s, d, "Duck", "-", " int age ", false, m)), host, indent);
    }

    [Fact]
    public void AddMember_AfterExistingOneLiner()
    {
        H.Check("classDiagram\n»class Duck\n»Duck : +swim()\n»Duck --> Pond", "classDiagram\n»class Duck\n»Duck : +swim()\n»Duck : #quack() bool\n»Duck --> Pond",
            Op((s, d, m) => MermaidExtendedCanvasEditService.AddClassMember(s, d, "Duck", "#", "quack() bool", true, m)));
    }

    [Fact]
    public void AddMember_ImplicitClass_AppendsAtEndOfBody()
    {
        H.Check("classDiagram\n»Animal <|-- Cat", "classDiagram\n»Animal <|-- Cat\n»Cat : ~purr()",
            Op((s, d, m) => MermaidExtendedCanvasEditService.AddClassMember(s, d, "Cat", "~", "purr", true, m)));
    }

    [Fact]
    public void AddMember_GenericClass_UsesBareName()
    {
        H.Check("classDiagram\n»class Box~T~", "classDiagram\n»class Box~T~\n»Box : +get() T",
            Op((s, d, m) => MermaidExtendedCanvasEditService.AddClassMember(s, d, "Box~T~", "+", "get() T", true, m)));
    }

    [Fact]
    public void AddMember_EmptyBody_UsesDeclarationIndentPlusOneLevel()
    {
        H.Check("classDiagram\n»class A {\n»}", "classDiagram\n»class A {\n»»+int x\n»}",
            Op((s, d, m) => MermaidExtendedCanvasEditService.AddClassMember(s, d, "A", "+", "int x", false, m)), H.Host.MmdCrlf, H.Tab);
    }

    [Fact]
    public void AddMember_ClassInsideNamespace_OneLinerGoesToTopLevel()
    {
        H.Check("classDiagram\n»namespace Zoo {\n»»class Lion\n»}", "classDiagram\n»namespace Zoo {\n»»class Lion\n»}\n»Lion : +roar()",
            Op((s, d, m) => MermaidExtendedCanvasEditService.AddClassMember(s, d, "Lion", "+", "roar()", true, m)));
    }

    [Fact]
    public void AddMember_EmptyVisibilityAllowed()
    {
        H.Check("classDiagram\n»class A", "classDiagram\n»class A\n»A : count",
            Op((s, d, m) => MermaidExtendedCanvasEditService.AddClassMember(s, d, "A", "", "count", false, m)));
    }

    [Theory]
    [InlineData("*", "x", false, "Pick a visibility (+ - # ~)")]
    [InlineData("public", "x", false, "Pick a visibility (+ - # ~)")]
    [InlineData("+", "   ", false, "Enter a member signature")]
    [InlineData("+", "run(int a)", false, "Fields can't contain parentheses")]
    [InlineData("+", "a { b }", false, "Members can't contain { } or line breaks")]
    [InlineData("+", "a\nb()", true, "Members can't contain { } or line breaks")]
    public void AddMember_Invalid_Fails(string visibility, string signature, bool isMethod, string error)
    {
        H.Failure(Diagram, Op((s, d, m) => MermaidExtendedCanvasEditService.AddClassMember(s, d, "Animal", visibility, signature, isMethod, m)), error);
    }

    [Fact]
    public void AddMember_TooLongOrUnknownClass_Fails()
    {
        H.Failure(Diagram, Op((s, d, m) => MermaidExtendedCanvasEditService.AddClassMember(s, d, "Animal", "+", new string('x', 201), false, m)), "Members are limited to 200 characters");
        H.Failure(Diagram, Op((s, d, m) => MermaidExtendedCanvasEditService.AddClassMember(s, d, "Fish", "+", "x", false, m)), "Class 'Fish' not found");
    }

    [Fact]
    public void AddMember_OutputReparses()
    {
        var source = H.Wrap(Diagram, H.Host.Markdown, H.Tab);
        var result = MermaidExtendedCanvasEditService.AddClassMember(source, 1, "Duck", "+", "quack", true);
        var (lines, block) = H.BlockOf(result.UpdatedSource, true, 1);
        var member = Assert.Single(ClassStatementParser.Parse(lines, block)!.Find("Duck")!.Members);
        Assert.Equal(("+quack()", result.ModifiedLine, false), (member.Text, member.Line, member.InBody));
    }

    #endregion

    #region ConnectClasses

    [Theory]
    [InlineData(ClassRelationType.Inheritance, "Animal <|-- Fish")]
    [InlineData(ClassRelationType.Composition, "Fish *-- Animal")]
    [InlineData(ClassRelationType.Aggregation, "Fish o-- Animal")]
    [InlineData(ClassRelationType.Association, "Fish --> Animal")]
    [InlineData(ClassRelationType.Dependency, "Fish ..> Animal")]
    [InlineData(ClassRelationType.Realization, "Animal <|.. Fish")]
    public void Connect_RelationTable(ClassRelationType type, string written)
    {
        var before = Diagram + "\n»class Fish";
        H.Check(before, before + "\n»" + written, Op((s, d, m) => MermaidExtendedCanvasEditService.ConnectClasses(s, d, "Fish", "Animal", type, null, m)));
    }

    [Theory]
    [MemberData(nameof(H.Hosts), MemberType = typeof(H))]
    public void Connect_WithLabel(H.Host host, string indent)
    {
        var result = H.Check(Diagram, Diagram + "\n»Duck --> Animal : feeds #58; daily",
            Op((s, d, m) => MermaidExtendedCanvasEditService.ConnectClasses(s, d, "Duck", "Animal", ClassRelationType.Association, " feeds : daily ", m)), host, indent);
        Assert.Equal("Connected Duck → Animal (association)", result.Summary);
    }

    [Fact]
    public void Connect_SelfAndGenericNames()
    {
        H.Check("classDiagram\n»class Node~T~", "classDiagram\n»class Node~T~\n»Node --> Node : next",
            Op((s, d, m) => MermaidExtendedCanvasEditService.ConnectClasses(s, d, "Node~T~", "Node", ClassRelationType.Association, "next", m)));
    }

    [Fact]
    public void Connect_UnknownClassOrBadInput_Fails()
    {
        H.Failure(Diagram, Op((s, d, m) => MermaidExtendedCanvasEditService.ConnectClasses(s, d, "Duck", "Fish", ClassRelationType.Association, null, m)), "Class 'Fish' not found");
        H.Failure(Diagram, Op((s, d, m) => MermaidExtendedCanvasEditService.ConnectClasses(s, d, "Duck", "Animal", (ClassRelationType)9, null, m)), "Pick a relationship type");
        H.Failure(Diagram, Op((s, d, m) => MermaidExtendedCanvasEditService.ConnectClasses(s, d, "Duck", "Animal", ClassRelationType.Dependency, new string('l', 201), m)), "Labels are limited to 200 characters");
    }

    [Fact]
    public void Connect_OutputReparses()
    {
        var source = H.Wrap(Diagram, H.Host.MmdCrlf);
        var result = MermaidExtendedCanvasEditService.ConnectClasses(source, 0, "Duck", "Animal", ClassRelationType.Realization, "x");
        var (lines, block) = H.BlockOf(result.UpdatedSource, false, 0);
        var relationship = ClassStatementParser.Parse(lines, block)!.Relationships[1];
        Assert.Equal(("Animal", "Duck", "<|..", "x", 1), (relationship.Left, relationship.Right, relationship.Arrow, relationship.Label, relationship.Occurrence));
    }

    #endregion

    #region DeleteClass / DeleteClassRelationship

    private const string Rich =
        "classDiagram\n" +
        "»class Animal {\n" +
        "»»+eat()\n" +
        "»}\n" +
        "»<<abstract>> Animal\n" +
        "»Animal : +int age\n" +
        "»class Duck\n" +
        "»Animal <|-- Duck\n" +
        "»Zoo o-- Animal : keeps\n" +
        "»note for Animal \"base type\"\n" +
        "»note \"general\"\n" +
        "»click Animal href \"https://example.com\"\n" +
        "»link Animal \"https://example.com\"\n" +
        "»callback Animal \"cb\"\n" +
        "»style Animal fill:#f9f\n" +
        "»style Duck fill:#ff0\n" +
        "»cssClass \"Animal,Duck\" highlight\n" +
        "»cssClass \"Animal\" solo";

    [Theory]
    [MemberData(nameof(H.Hosts), MemberType = typeof(H))]
    public void DeleteClass_RemovesEverythingTouchingIt(H.Host host, string indent)
    {
        var result = H.Check(Rich, "classDiagram\n»class Duck\n»note \"general\"\n»style Duck fill:#ff0\n»cssClass \"Duck\" highlight",
            Op((s, d, m) => MermaidExtendedCanvasEditService.DeleteClass(s, d, "Animal", m)), host, indent);
        Assert.Equal(2, result.RemovedEdgeCount);
        Assert.Equal("Deleted Animal and 2 relationships", result.Summary);
        Assert.Equal(17, result.Edit!.RemoveLineCount);
        Assert.Empty(result.Warnings);
    }

    [Fact]
    public void DeleteClass_EmptiedNamespace_Warns()
    {
        var result = H.Check("classDiagram\n»namespace Zoo {\n»»class Lion\n»}\n»namespace Farm {\n»»class Cow\n»»class Pig\n»}\n»Lion --> Cow",
            "classDiagram\n»namespace Zoo {\n»}\n»namespace Farm {\n»»class Cow\n»»class Pig\n»}",
            Op((s, d, m) => MermaidExtendedCanvasEditService.DeleteClass(s, d, "Lion", m)));
        Assert.Equal(new[] { "An empty namespace 'Zoo' remains" }, result.Warnings);
        Assert.Equal(1, result.RemovedEdgeCount);
    }

    [Fact]
    public void DeleteClass_Implicit_RemovesRelationshipsOnly()
    {
        var result = H.Check(Diagram + "\n»Duck --> Pond", Diagram, Op((s, d, m) => MermaidExtendedCanvasEditService.DeleteClass(s, d, "Pond", m)));
        Assert.Equal("Deleted Pond and 1 relationship", result.Summary);
    }

    [Fact]
    public void DeleteClass_GenericDeclaration()
    {
        H.Check("classDiagram\n»class Box~T~ {\n»»+T value\n»}\n»class Crate\n»Crate *-- Box", "classDiagram\n»class Crate",
            Op((s, d, m) => MermaidExtendedCanvasEditService.DeleteClass(s, d, "Box", m)));
    }

    [Fact]
    public void DeleteClass_Unknown_Fails()
    {
        H.Failure(Diagram, Op((s, d, m) => MermaidExtendedCanvasEditService.DeleteClass(s, d, "duck", m)), "Class 'duck' not found", H.Host.Markdown);
    }

    [Theory]
    [MemberData(nameof(H.Hosts), MemberType = typeof(H))]
    public void DeleteRelationship_ByWrittenTokens(H.Host host, string indent)
    {
        var result = H.Check(Diagram, Diagram.Replace("\n»Animal <|-- Duck", string.Empty),
            Op((s, d, m) => MermaidExtendedCanvasEditService.DeleteClassRelationship(s, d, "Animal", "Duck", 0, m)), host, indent);
        Assert.Equal(1, result.RemovedEdgeCount);
    }

    [Fact]
    public void DeleteRelationship_Occurrence()
    {
        H.Check("classDiagram\n»A --> B : one\n»B --> A : back\n»A ..> B : two", "classDiagram\n»A --> B : one\n»B --> A : back",
            Op((s, d, m) => MermaidExtendedCanvasEditService.DeleteClassRelationship(s, d, "A", "B", 1, m)));
    }

    [Theory]
    [InlineData("Duck", "Animal", 0)]
    [InlineData("Animal", "Duck", 1)]
    [InlineData("Animal", "Duck", -1)]
    public void DeleteRelationship_Missing_Fails(string from, string to, int occurrence)
    {
        H.Failure(Diagram, Op((s, d, m) => MermaidExtendedCanvasEditService.DeleteClassRelationship(s, d, from, to, occurrence, m)), "That relationship no longer exists. Click it again.");
    }

    #endregion

    #region Diagram selection and parsing helpers

    [Fact]
    public void WrongFamilyBadIndexAndOpenBlock_Fail()
    {
        var source = H.Wrap(Diagram, H.Host.MarkdownCrlf);
        H.AssertFailed(source, MermaidExtendedCanvasEditService.AddClass(source, 0, "X"), "Diagram 1 is a flowchart diagram");
        H.AssertFailed(source, MermaidExtendedCanvasEditService.DeleteClass(source, 5, "Animal"), MermaidCanvasEditService.StaleDiagramMessage);
        const string seq = "sequenceDiagram\n    A->>B: x";
        H.AssertFailed(seq, MermaidExtendedCanvasEditService.DeleteClassRelationship(seq, 0, "A", "B", 0), "Diagram 1 is a sequence diagram");
        H.Failure("classDiagram\n»class A {\n»»+x", Op((s, d, m) => MermaidExtendedCanvasEditService.AddClass(s, d, "B", isMarkdown: m)), "Close the open block first");
    }

    [Theory]
    [InlineData("inheritance", ClassRelationType.Inheritance)]
    [InlineData("Composition", ClassRelationType.Composition)]
    [InlineData(" AGGREGATION ", ClassRelationType.Aggregation)]
    [InlineData("association", ClassRelationType.Association)]
    [InlineData("dependency", ClassRelationType.Dependency)]
    [InlineData("realization", ClassRelationType.Realization)]
    public void TryParseClassRelation_Names(string value, ClassRelationType expected)
    {
        Assert.True(MermaidExtendedCanvasEditService.TryParseClassRelation(value, out var type));
        Assert.Equal(expected, type);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("<|--")]
    [InlineData("extends")]
    public void TryParseClassRelation_Rejects(string? value)
    {
        Assert.False(MermaidExtendedCanvasEditService.TryParseClassRelation(value, out _));
    }

    #endregion
}
