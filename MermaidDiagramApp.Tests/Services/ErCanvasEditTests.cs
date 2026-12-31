using MermaidDiagramApp.Services;
using H = MermaidDiagramApp.Tests.Services.ExtendedCanvasAssert;

namespace MermaidDiagramApp.Tests.Services;

/// <summary>Canvas Edit for ER diagrams: entities, attributes, relationships and cascading deletes (§3.3.2).</summary>
public class ErCanvasEditTests
{
    private const string Diagram =
        "erDiagram\n" +
        "»CUSTOMER {\n" +
        "»»string name PK\n" +
        "»}\n" +
        "»CUSTOMER ||--o{ ORDER : places";

    private static H.Operation Op(Func<string, int, bool, CanvasEditResult> f) => (s, d, m) => f(s, d, m);

    #region AddEntity

    [Theory]
    [MemberData(nameof(H.Hosts), MemberType = typeof(H))]
    public void AddEntity_AppendsEmptyBlockAtEndOfBody(H.Host host, string indent)
    {
        var result = H.Check(Diagram, Diagram + "\n»PRODUCT {\n»}",
            Op((s, d, m) => MermaidExtendedCanvasEditService.AddEntity(s, d, "PRODUCT", m)), host, indent);
        Assert.Equal("PRODUCT", result.NodeId);
        Assert.Equal((H.IsMarkdown(host) ? 10 : 0) + 6, result.ModifiedLine);
        Assert.Equal("Added entity PRODUCT", result.Summary);
    }

    [Fact]
    public void AddEntity_BareLineStyle_WhenSwitchedOff()
    {
        var previous = MermaidExtendedCanvasEditService.ErEmptyBlockStyle;
        try
        {
            MermaidExtendedCanvasEditService.ErEmptyBlockStyle = false;
            H.Check(Diagram, Diagram + "\n»LINE-ITEM", Op((s, d, m) => MermaidExtendedCanvasEditService.AddEntity(s, d, "LINE-ITEM", m)));
        }
        finally
        {
            MermaidExtendedCanvasEditService.ErEmptyBlockStyle = previous;
        }
    }

    [Fact]
    public void AddEntity_DefaultsToEmptyBlockStyle() => Assert.True(MermaidExtendedCanvasEditService.ErEmptyBlockStyle);

    [Theory]
    [InlineData("CUSTOMER")]
    [InlineData("ORDER")]
    public void AddEntity_Duplicate_Fails(string name)
    {
        H.Failure(Diagram, Op((s, d, m) => MermaidExtendedCanvasEditService.AddEntity(s, d, name, m)), $"Entity '{name}' already exists");
    }

    [Fact]
    public void AddEntity_IsCaseSensitive()
    {
        Assert.True(MermaidExtendedCanvasEditService.AddEntity(H.Wrap(Diagram, H.Host.Mmd), 0, "customer").Success);
    }

    [Theory]
    [InlineData("style")]
    [InlineData("CLASS")]
    [InlineData("direction")]
    [InlineData("erDiagram")]
    public void AddEntity_Reserved_Fails(string name)
    {
        H.Failure(Diagram, Op((s, d, m) => MermaidExtendedCanvasEditService.AddEntity(s, d, name, m)), $"'{name}' is a reserved word in Mermaid");
    }

    [Theory]
    [InlineData("")]
    [InlineData("1ABC")]
    [InlineData("A B")]
    [InlineData("-A")]
    [InlineData("A{")]
    public void AddEntity_InvalidName_Fails(string name)
    {
        H.Failure(Diagram, Op((s, d, m) => MermaidExtendedCanvasEditService.AddEntity(s, d, name, m)), "Use letters, digits, _ and - (start with a letter)");
    }

    [Fact]
    public void AddEntity_TooLong_Fails()
    {
        H.Failure(Diagram, Op((s, d, m) => MermaidExtendedCanvasEditService.AddEntity(s, d, new string('E', 65), m)), "Entity names are limited to 64 characters");
    }

    [Fact]
    public void AddEntity_OutputReparses()
    {
        var source = H.Wrap(Diagram, H.Host.MarkdownCrlf, H.Tab);
        var result = MermaidExtendedCanvasEditService.AddEntity(source, 1, "PRODUCT");
        var (lines, block) = H.BlockOf(result.UpdatedSource, true, 1);
        var entity = ErStatementParser.Parse(lines, block)!.Find("PRODUCT")!;
        Assert.False(entity.IsImplicit);
        Assert.Equal(result.ModifiedLine, Assert.Single(entity.Blocks).StartLine);
    }

    #endregion

    #region AddEntityAttribute

    [Theory]
    [MemberData(nameof(H.Hosts), MemberType = typeof(H))]
    public void AddAttribute_InsertsBeforeClosingBraceWithAttributeIndent(H.Host host, string indent)
    {
        var result = H.Check(Diagram, "erDiagram\n»CUSTOMER {\n»»string name PK\n»»int age\n»}\n»CUSTOMER ||--o{ ORDER : places",
            Op((s, d, m) => MermaidExtendedCanvasEditService.AddEntityAttribute(s, d, "CUSTOMER", "int", "age", isMarkdown: m)), host, indent);
        Assert.Equal((H.IsMarkdown(host) ? 10 : 0) + 4, result.ModifiedLine);
    }

    [Theory]
    [MemberData(nameof(H.Hosts), MemberType = typeof(H))]
    public void AddAttribute_ImplicitEntity_AppendsNewBlock(H.Host host, string indent)
    {
        var result = H.Check(Diagram, Diagram + "\n»ORDER {\n»»string id PK\n»}",
            Op((s, d, m) => MermaidExtendedCanvasEditService.AddEntityAttribute(s, d, "ORDER", "string", "id", "pk", null, m)), host, indent);
        Assert.Equal((H.IsMarkdown(host) ? 10 : 0) + 7, result.ModifiedLine);
    }

    [Theory]
    [InlineData("pk", "PK")]
    [InlineData("FK, PK", "PK, FK")]
    [InlineData("uk,fk,pk,PK", "PK, FK, UK")]
    [InlineData(" Uk ", "UK")]
    public void AddAttribute_KeysAreNormalized(string keys, string written)
    {
        H.Check(Diagram, "erDiagram\n»CUSTOMER {\n»»string name PK\n»»int ref " + written + "\n»}\n»CUSTOMER ||--o{ ORDER : places",
            Op((s, d, m) => MermaidExtendedCanvasEditService.AddEntityAttribute(s, d, "CUSTOMER", "int", "ref", keys, null, m)));
    }

    [Theory]
    [InlineData("XK")]
    [InlineData("PK FK")]
    [InlineData(",")]
    public void AddAttribute_BadKeys_Fail(string keys)
    {
        H.Failure(Diagram, Op((s, d, m) => MermaidExtendedCanvasEditService.AddEntityAttribute(s, d, "CUSTOMER", "int", "ref", keys, null, m)), "Key types are PK, FK and UK");
    }

    [Fact]
    public void AddAttribute_CommentIsQuotedSanitizedAndCapped()
    {
        H.Check(Diagram, "erDiagram\n»CUSTOMER {\n»»string name PK\n»»string email UK \"the 'main' address line 2\"\n»}\n»CUSTOMER ||--o{ ORDER : places",
            Op((s, d, m) => MermaidExtendedCanvasEditService.AddEntityAttribute(s, d, "CUSTOMER", "string", "email", "UK", " the \"main\" address\nline 2 ", m)));

        var source = H.Wrap(Diagram, H.Host.Mmd);
        var result = MermaidExtendedCanvasEditService.AddEntityAttribute(source, 0, "CUSTOMER", "string", "notes", null, new string('c', 250));
        Assert.Contains("string notes \"" + new string('c', 200) + "\"", result.UpdatedSource);
        H.AssertSingleEdit(source, result);
    }

    [Fact]
    public void AddAttribute_EmptyBlock_UsesBlockIndentPlusOneLevel()
    {
        H.Check("erDiagram\n»PRODUCT {\n»}", "erDiagram\n»PRODUCT {\n»»float price\n»}",
            Op((s, d, m) => MermaidExtendedCanvasEditService.AddEntityAttribute(s, d, "PRODUCT", "float", "price", isMarkdown: m)), H.Host.Mmd, H.Tab);
        H.Check("erDiagram\n»PRODUCT {\n»}", "erDiagram\n»PRODUCT {\n»»float price\n»}",
            Op((s, d, m) => MermaidExtendedCanvasEditService.AddEntityAttribute(s, d, "PRODUCT", "float", "price", isMarkdown: m)), H.Host.MarkdownCrlf, H.Spaces);
    }

    [Fact]
    public void AddAttribute_OneLineEmptyBlock_IsOpenedUp()
    {
        H.Check("erDiagram\n»PRODUCT[\"Product\"] { }", "erDiagram\n»PRODUCT[\"Product\"] {\n»»string sku\n»}",
            Op((s, d, m) => MermaidExtendedCanvasEditService.AddEntityAttribute(s, d, "PRODUCT", "string", "sku", isMarkdown: m)));
    }

    [Fact]
    public void AddAttribute_UsesLastBlockOfEntity()
    {
        H.Check("erDiagram\n»A {\n»»int x\n»}\n»A {\n»»int y\n»}", "erDiagram\n»A {\n»»int x\n»}\n»A {\n»»int y\n»»int z\n»}",
            Op((s, d, m) => MermaidExtendedCanvasEditService.AddEntityAttribute(s, d, "A", "int", "z", isMarkdown: m)));
    }

    [Fact]
    public void AddAttribute_Duplicate_Fails()
    {
        H.Failure(Diagram, Op((s, d, m) => MermaidExtendedCanvasEditService.AddEntityAttribute(s, d, "CUSTOMER", "int", "name", isMarkdown: m)), "Attribute 'name' already exists");
    }

    [Theory]
    [InlineData("1int", "x", "Attribute types use letters, digits and _()[],.- (up to 64 characters)")]
    [InlineData("", "x", "Attribute types use letters, digits and _()[],.- (up to 64 characters)")]
    [InlineData("int", "a b", "Attribute names use letters, digits, _ and - (up to 64 characters)")]
    [InlineData("int", "", "Attribute names use letters, digits, _ and - (up to 64 characters)")]
    [InlineData("int", "\"x\"", "Attribute names use letters, digits, _ and - (up to 64 characters)")]
    public void AddAttribute_InvalidTypeOrName_Fails(string type, string name, string error)
    {
        H.Failure(Diagram, Op((s, d, m) => MermaidExtendedCanvasEditService.AddEntityAttribute(s, d, "CUSTOMER", type, name, isMarkdown: m)), error);
    }

    [Theory]
    [InlineData("varchar(255)", "*id")]
    [InlineData("decimal(10,2)", "total_amount")]
    [InlineData("string[]", "tags")]
    public void AddAttribute_AcceptsRichTypesAndStarNames(string type, string name)
    {
        var source = H.Wrap(Diagram, H.Host.Mmd);
        var result = MermaidExtendedCanvasEditService.AddEntityAttribute(source, 0, "CUSTOMER", type, name);
        H.AssertSingleEdit(source, result);
        var (lines, block) = H.BlockOf(result.UpdatedSource, false, 0);
        Assert.Contains(ErStatementParser.Parse(lines, block)!.Find("CUSTOMER")!.Attributes, a => a.Type == type && a.Name == name);
    }

    [Fact]
    public void AddAttribute_UnknownEntity_Fails()
    {
        H.Failure(Diagram, Op((s, d, m) => MermaidExtendedCanvasEditService.AddEntityAttribute(s, d, "NOPE", "int", "x", isMarkdown: m)), "Entity 'NOPE' not found");
    }

    #endregion

    #region ConnectEntities

    [Theory]
    [MemberData(nameof(H.Hosts), MemberType = typeof(H))]
    public void Connect_AppendsRelationship(H.Host host, string indent)
    {
        var result = H.Check(Diagram, Diagram + "\n»ORDER }|..o| CUSTOMER : \"belongs to\"",
            Op((s, d, m) => MermaidExtendedCanvasEditService.ConnectEntities(s, d, "ORDER", "CUSTOMER", ErCardinality.OneOrMore, ErCardinality.ZeroOrOne, false, "belongs to", m)), host, indent);
        Assert.Equal("Connected ORDER → CUSTOMER", result.Summary);
    }

    [Theory]
    [InlineData(ErCardinality.ExactlyOne, ErCardinality.ExactlyOne, "||--||")]
    [InlineData(ErCardinality.ExactlyOne, ErCardinality.ZeroOrMore, "||--o{")]
    [InlineData(ErCardinality.ZeroOrOne, ErCardinality.ZeroOrOne, "|o--o|")]
    [InlineData(ErCardinality.OneOrMore, ErCardinality.OneOrMore, "}|--|{")]
    [InlineData(ErCardinality.ZeroOrMore, ErCardinality.ZeroOrMore, "}o--o{")]
    [InlineData(ErCardinality.ZeroOrMore, ErCardinality.ExactlyOne, "}o--||")]
    [InlineData(ErCardinality.ZeroOrOne, ErCardinality.OneOrMore, "|o--|{")]
    public void Connect_CardinalitySymbols(ErCardinality left, ErCardinality right, string symbols)
    {
        H.Check(Diagram, Diagram + "\n»CUSTOMER " + symbols + " ORDER : has",
            Op((s, d, m) => MermaidExtendedCanvasEditService.ConnectEntities(s, d, "CUSTOMER", "ORDER", left, right, true, "has", m)));
    }

    [Theory]
    [InlineData(null, "\"\"")]
    [InlineData("", "\"\"")]
    [InlineData("  places  ", "places")]
    [InlineData("has_many2", "has_many2")]
    [InlineData("is \"owned\" by", "\"is 'owned' by\"")]
    [InlineData("a:b", "\"a:b\"")]
    public void Connect_LabelQuoting(string? label, string written)
    {
        H.Check(Diagram, Diagram + "\n»ORDER ||..|| ORDER : " + written,
            Op((s, d, m) => MermaidExtendedCanvasEditService.ConnectEntities(s, d, "ORDER", "ORDER", ErCardinality.ExactlyOne, ErCardinality.ExactlyOne, false, label, m)));
    }

    [Fact]
    public void Connect_LabelTooLong_Fails()
    {
        H.Failure(Diagram, Op((s, d, m) => MermaidExtendedCanvasEditService.ConnectEntities(s, d, "ORDER", "CUSTOMER", ErCardinality.ExactlyOne, ErCardinality.ExactlyOne, true, new string('x', 201), m)),
            "Labels are limited to 200 characters");
    }

    [Fact]
    public void Connect_UnknownEntityOrCardinality_Fails()
    {
        H.Failure(Diagram, Op((s, d, m) => MermaidExtendedCanvasEditService.ConnectEntities(s, d, "CUSTOMER", "NOPE", ErCardinality.ExactlyOne, ErCardinality.ExactlyOne, true, null, m)),
            "Entity 'NOPE' not found");
        H.Failure(Diagram, Op((s, d, m) => MermaidExtendedCanvasEditService.ConnectEntities(s, d, "CUSTOMER", "ORDER", (ErCardinality)42, ErCardinality.ExactlyOne, true, null, m)),
            "Pick a cardinality");
    }

    [Fact]
    public void Connect_OutputReparses()
    {
        var source = H.Wrap(Diagram, H.Host.Markdown);
        var result = MermaidExtendedCanvasEditService.ConnectEntities(source, 1, "CUSTOMER", "ORDER", ErCardinality.ZeroOrOne, ErCardinality.OneOrMore, false, "second");
        var (lines, block) = H.BlockOf(result.UpdatedSource, true, 1);
        var model = ErStatementParser.Parse(lines, block)!;
        var relationship = model.Relationships[1];
        Assert.Equal(("CUSTOMER", "ORDER", "|o", "|{", false, "second", 1), (relationship.Left, relationship.Right, relationship.LeftSymbol, relationship.RightSymbol, relationship.Identifying, relationship.Label, relationship.Occurrence));
    }

    #endregion

    #region DeleteEntity / DeleteErRelationship

    private const string Rich =
        "erDiagram\n" +
        "»CUSTOMER {\n" +
        "»»string name PK\n" +
        "»}\n" +
        "»ORDER {\n" +
        "»»int id\n" +
        "»}\n" +
        "»CUSTOMER ||--o{ ORDER : places\n" +
        "»ORDER ||--|{ LINE_ITEM : contains\n" +
        "»CUSTOMER }|..|{ DELIVERY_ADDRESS : uses\n" +
        "»style CUSTOMER fill:#f9f\n" +
        "»class CUSTOMER,ORDER highlight\n" +
        "»class CUSTOMER solo";

    [Theory]
    [MemberData(nameof(H.Hosts), MemberType = typeof(H))]
    public void DeleteEntity_RemovesBlockRelationshipsStyleAndClass(H.Host host, string indent)
    {
        var result = H.Check(Rich, "erDiagram\n»ORDER {\n»»int id\n»}\n»ORDER ||--|{ LINE_ITEM : contains\n»class ORDER highlight",
            Op((s, d, m) => MermaidExtendedCanvasEditService.DeleteEntity(s, d, "CUSTOMER", m)), host, indent);
        Assert.Equal(2, result.RemovedEdgeCount);
        Assert.Equal("Deleted CUSTOMER and 2 relationships", result.Summary);
        Assert.Equal(12, result.Edit!.RemoveLineCount);
    }

    [Fact]
    public void DeleteEntity_Implicit_RemovesOnlyItsRelationships()
    {
        var result = H.Check(Rich, Rich.Replace("»CUSTOMER }|..|{ DELIVERY_ADDRESS : uses\n", string.Empty),
            Op((s, d, m) => MermaidExtendedCanvasEditService.DeleteEntity(s, d, "DELIVERY_ADDRESS", m)));
        Assert.Equal("Deleted DELIVERY_ADDRESS and 1 relationship", result.Summary);
    }

    [Fact]
    public void DeleteEntity_BareLineAndNoRelationships()
    {
        var result = H.Check("erDiagram\n»A\n»B {\n»}", "erDiagram\n»B {\n»}", Op((s, d, m) => MermaidExtendedCanvasEditService.DeleteEntity(s, d, "A", m)));
        Assert.Equal("Deleted A", result.Summary);
        Assert.Equal(0, result.RemovedEdgeCount);
    }

    [Fact]
    public void DeleteEntity_Unknown_Fails()
    {
        H.Failure(Rich, Op((s, d, m) => MermaidExtendedCanvasEditService.DeleteEntity(s, d, "customer", m)), "Entity 'customer' not found", H.Host.MarkdownCrlf);
    }

    [Fact]
    public void DeleteRelationship_ByWrittenOrderAndOccurrence()
    {
        const string before = "erDiagram\n»A ||--o{ B : first\n»B ||--o{ A : reverse\n»A |o..o| B : second";
        var result = H.Check(before, "erDiagram\n»A ||--o{ B : first\n»B ||--o{ A : reverse",
            Op((s, d, m) => MermaidExtendedCanvasEditService.DeleteErRelationship(s, d, "A", "B", 1, m)));
        Assert.Equal(1, result.RemovedEdgeCount);
        H.Check(before, "erDiagram\n»A ||--o{ B : first\n»A |o..o| B : second",
            Op((s, d, m) => MermaidExtendedCanvasEditService.DeleteErRelationship(s, d, "B", "A", 0, m)), H.Host.MarkdownCrlf, H.Tab);
    }

    [Theory]
    [InlineData("A", "B", 2)]
    [InlineData("A", "B", -1)]
    [InlineData("B", "C", 0)]
    public void DeleteRelationship_Missing_Fails(string left, string right, int occurrence)
    {
        H.Failure("erDiagram\n»A ||--o{ B : x\n»A ||--o{ B : y", Op((s, d, m) => MermaidExtendedCanvasEditService.DeleteErRelationship(s, d, left, right, occurrence, m)),
            "That relationship no longer exists. Click it again.");
    }

    #endregion

    #region Diagram selection and parsing helpers

    [Fact]
    public void WrongFamilyAndBadIndex_Fail()
    {
        var source = H.Wrap(Diagram, H.Host.Markdown);
        H.AssertFailed(source, MermaidExtendedCanvasEditService.AddEntity(source, 0, "X"), "Diagram 1 is a flowchart diagram");
        H.AssertFailed(source, MermaidExtendedCanvasEditService.AddEntity(source, 2, "X"), MermaidCanvasEditService.StaleDiagramMessage);
        H.AssertFailed(source, MermaidExtendedCanvasEditService.DeleteEntity(source, -1, "CUSTOMER"), MermaidCanvasEditService.StaleDiagramMessage);
        const string seq = "sequenceDiagram\n    A->>B: x";
        H.AssertFailed(seq, MermaidExtendedCanvasEditService.ConnectEntities(seq, 0, "A", "B", ErCardinality.ExactlyOne, ErCardinality.ExactlyOne, true, null), "Diagram 1 is a sequence diagram");
        H.AssertFailed(null, MermaidExtendedCanvasEditService.AddEntityAttribute(null, 0, "A", "int", "x"), MermaidCanvasEditService.StaleDiagramMessage);
    }

    [Fact]
    public void UnclosedEntityBlock_Fails()
    {
        H.Failure("erDiagram\n»A {\n»»int x", Op((s, d, m) => MermaidExtendedCanvasEditService.AddEntity(s, d, "B", m)), "Close the open entity block first");
    }

    [Theory]
    [InlineData("exactlyOne", ErCardinality.ExactlyOne)]
    [InlineData("ZEROORONE", ErCardinality.ZeroOrOne)]
    [InlineData(" oneOrMore ", ErCardinality.OneOrMore)]
    [InlineData("zeroOrMore", ErCardinality.ZeroOrMore)]
    [InlineData("||", ErCardinality.ExactlyOne)]
    [InlineData("|o", ErCardinality.ZeroOrOne)]
    [InlineData("o|", ErCardinality.ZeroOrOne)]
    [InlineData("}|", ErCardinality.OneOrMore)]
    [InlineData("|{", ErCardinality.OneOrMore)]
    [InlineData("}o", ErCardinality.ZeroOrMore)]
    [InlineData("o{", ErCardinality.ZeroOrMore)]
    public void TryParseErCardinality_NamesAndSymbols(string token, ErCardinality expected)
    {
        Assert.True(MermaidExtendedCanvasEditService.TryParseErCardinality(token, out var value));
        Assert.Equal(expected, value);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("many")]
    [InlineData("{o")]
    [InlineData("O{")]
    public void TryParseErCardinality_Rejects(string? token)
    {
        Assert.False(MermaidExtendedCanvasEditService.TryParseErCardinality(token, out _));
    }

    #endregion
}
