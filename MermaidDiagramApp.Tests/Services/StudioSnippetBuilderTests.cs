using MermaidDiagramApp.Models;
using MermaidDiagramApp.Services;
using Xunit;

namespace MermaidDiagramApp.Tests.Services;

public class StudioSnippetBuilderTests
{
    private static StudioSnippetResult Build(string id, string? current = null, params (string Key, string? Value)[] values) =>
        ModernDiagramStudioService.BuildSnippet(id, values.ToDictionary(v => v.Key, v => v.Value), current);

    private static void AssertOk(StudioSnippetResult result, string expected)
    {
        Assert.True(result.Success, result.Error);
        Assert.Null(result.Error);
        Assert.Null(result.Field);
        Assert.Equal(expected, result.Code);
    }

    private static void AssertError(StudioSnippetResult result, string field, string? message = null)
    {
        Assert.False(result.Success);
        Assert.Equal(string.Empty, result.Code);
        Assert.Equal(field, result.Field);
        Assert.False(string.IsNullOrWhiteSpace(result.Error));
        if (message != null) Assert.Equal(message, result.Error);
    }

    // ---- Architecture ----

    [Fact]
    public void Service_HappyPath()
    {
        AssertOk(Build("arch-add-service", null, ("id", "web"), ("icon", "server"), ("label", "Web Server"), ("group", "")),
            "service web(server)[Web Server]");
    }

    [Fact]
    public void Service_InGroup_AndLabelBracketsBecomeParentheses()
    {
        AssertOk(Build("arch-add-service", null, ("id", "db_1"), ("icon", "DATABASE"), ("label", "Main [primary]"), ("group", "api")),
            "service db_1(database)[Main (primary)] in api");
    }

    [Theory]
    [InlineData("1abc")]
    [InlineData("has space")]
    [InlineData("dot.id")]
    [InlineData("-lead")]
    public void Service_InvalidId(string id)
    {
        AssertError(Build("arch-add-service", null, ("id", id), ("icon", "server"), ("label", "X")), "id", "Use letters, digits, _ and -");
    }

    [Fact]
    public void Service_IconNotBuiltIn()
    {
        AssertError(Build("arch-add-service", null, ("id", "a"), ("icon", "logos:aws"), ("label", "X")), "icon");
    }

    [Fact]
    public void Service_MissingLabel()
    {
        AssertError(Build("arch-add-service", null, ("id", "a"), ("icon", "server"), ("label", "  ")), "label", "Label is required");
    }

    [Fact]
    public void Service_InvalidGroup()
    {
        AssertError(Build("arch-add-service", null, ("id", "a"), ("icon", "server"), ("label", "X"), ("group", "g 1")), "group");
    }

    [Theory]
    [InlineData("architecture-beta\n    service web(server)[Web]\n")]
    [InlineData("architecture-beta\n    group web(cloud)[Web]\n")]
    [InlineData("architecture-beta\n  junction web\n")]
    public void Service_DuplicateId(string current)
    {
        AssertError(Build("arch-add-service", current, ("id", "web"), ("icon", "server"), ("label", "X")), "id", "'web' already exists in this diagram");
    }

    [Fact]
    public void Service_SimilarIdIsNotADuplicate()
    {
        var current = "architecture-beta\n    service web-2(server)[Web]\n    service webby(server)[Web]\n    web:R -- L:x\n";
        AssertOk(Build("arch-add-service", current, ("id", "web"), ("icon", "server"), ("label", "W")), "service web(server)[W]");
    }

    [Fact]
    public void Group_HappyPathWithParent()
    {
        AssertOk(Build("arch-add-group", null, ("id", "inner"), ("icon", "cloud"), ("label", "Inner"), ("parent", "outer")),
            "group inner(cloud)[Inner] in outer");
        AssertOk(Build("arch-add-group", null, ("id", "outer"), ("icon", "cloud"), ("label", "Outer")), "group outer(cloud)[Outer]");
    }

    [Fact]
    public void Group_ParentCannotBeItself()
    {
        AssertError(Build("arch-add-group", null, ("id", "g"), ("icon", "cloud"), ("label", "G"), ("parent", "g")), "parent");
    }

    [Theory]
    [InlineData("--")]
    [InlineData("-->")]
    [InlineData("<--")]
    [InlineData("<-->")]
    public void Edge_HappyPathEveryArrow(string arrow)
    {
        AssertOk(Build("arch-add-edge", null, ("from", "a"), ("fromSide", "r"), ("arrow", arrow), ("toSide", "L"), ("to", "b")),
            $"a:R {arrow} L:b");
    }

    [Fact]
    public void Edge_InvalidSideAndArrow()
    {
        AssertError(Build("arch-add-edge", null, ("from", "a"), ("fromSide", "X"), ("arrow", "-->"), ("toSide", "L"), ("to", "b")), "fromSide");
        AssertError(Build("arch-add-edge", null, ("from", "a"), ("fromSide", "R"), ("arrow", "==>"), ("toSide", "L"), ("to", "b")), "arrow");
        AssertError(Build("arch-add-edge", null, ("from", "a"), ("fromSide", "R"), ("arrow", "-->"), ("toSide", "L"), ("to", "")), "to");
    }

    [Fact]
    public void Junction_HappyPathAndDuplicate()
    {
        AssertOk(Build("arch-add-junction", null, ("id", "j1")), "junction j1");
        AssertOk(Build("arch-add-junction", null, ("id", "j1"), ("group", "api")), "junction j1 in api");
        AssertError(Build("arch-add-junction", "architecture-beta\n    junction j1\n", ("id", "j1")), "id");
    }

    // ---- Kanban ----

    [Fact]
    public void Column_HappyPathAndDuplicate()
    {
        AssertOk(Build("kanban-add-column", null, ("id", "review"), ("title", "Review")), "review[Review]");
        AssertError(Build("kanban-add-column", "kanban\n  review[Review]\n", ("id", "review"), ("title", "Again")), "id", "'review' already exists in this diagram");
    }

    [Fact]
    public void Card_WithoutMetadata()
    {
        AssertOk(Build("kanban-add-card", null, ("id", "t9"), ("title", "Write docs")), "  t9[Write docs]");
    }

    [Fact]
    public void Card_WithAllMetadata()
    {
        AssertOk(Build("kanban-add-card", null, ("id", "t9"), ("title", "Write docs"), ("assigned", "alex"), ("ticket", "MD-7"), ("priority", "very high")),
            "  t9[Write docs]@{ ticket: MD-7, assigned: 'alex', priority: 'Very High' }");
    }

    [Fact]
    public void Card_ApostropheBecomesTypographic()
    {
        AssertOk(Build("kanban-add-card", null, ("id", "t1"), ("title", "Fix it"), ("assigned", "O'Brien")),
            "  t1[Fix it]@{ assigned: 'O’Brien' }");
    }

    [Fact]
    public void Card_InvalidTicketAndPriority()
    {
        AssertError(Build("kanban-add-card", null, ("id", "t1"), ("title", "X"), ("ticket", "MD 7")), "ticket");
        AssertError(Build("kanban-add-card", null, ("id", "t1"), ("title", "X"), ("ticket", new string('A', 41))), "ticket");
        AssertError(Build("kanban-add-card", null, ("id", "t1"), ("title", "X"), ("priority", "Urgent")), "priority");
    }

    [Fact]
    public void Card_DuplicateIdAgainstCards()
    {
        var current = "kanban\n  todo[To Do]\n    t1[First]@{ priority: 'High' }\n";
        AssertError(Build("kanban-add-card", current, ("id", "t1"), ("title", "X")), "id");
        AssertOk(Build("kanban-add-card", current, ("id", "t2"), ("title", "X")), "  t2[X]");
    }

    // ---- Packet ----

    [Fact]
    public void Packet_ExplicitRange()
    {
        AssertOk(Build("packet-add-range", null, ("start", "16"), ("bits", "16"), ("label", "Length")), "16-31: \"Length\"");
    }

    [Fact]
    public void Packet_SingleBit()
    {
        AssertOk(Build("packet-add-range", null, ("start", "7"), ("bits", "1"), ("label", "Flag")), "7: \"Flag\"");
    }

    [Fact]
    public void Packet_DefaultStartIsNextFreeBit()
    {
        var current = "packet-beta\n0-15: \"A\"\n16-31: \"B\"\n";
        AssertOk(Build("packet-add-range", current, ("start", ""), ("bits", "8"), ("label", "C")), "32-39: \"C\"");
        AssertOk(Build("packet-add-range", null, ("bits", "8"), ("label", "C")), "0-7: \"C\"");
    }

    [Fact]
    public void Packet_QuoteInLabelBecomesApostrophe()
    {
        AssertOk(Build("packet-add-range", null, ("start", "0"), ("bits", "4"), ("label", "The \"x\" bits")), "0-3: \"The 'x' bits\"");
    }

    [Theory]
    [InlineData("0")]
    [InlineData("1025")]
    [InlineData("abc")]
    [InlineData("1.5")]
    public void Packet_InvalidBits(string bits)
    {
        AssertError(Build("packet-add-range", null, ("start", "0"), ("bits", bits), ("label", "X")), "bits");
    }

    [Fact]
    public void Packet_NegativeStart()
    {
        AssertError(Build("packet-add-range", null, ("start", "-1"), ("bits", "8"), ("label", "X")), "start");
    }

    [Theory]
    [InlineData(null, 0)]
    [InlineData("", 0)]
    [InlineData("packet-beta\n", 0)]
    [InlineData("packet-beta\n0-15: \"A\"", 16)]
    [InlineData("packet-beta\n106: \"URG\"\n0-7: \"A\"", 107)]
    [InlineData("packet-beta\n  0-7: \"A\"\n+8: \"B\"", 16)]
    [InlineData("packet-beta\n+8: \"A\"\n+16: \"B\"", 24)]
    [InlineData("packet-beta\n0-31: \"A\"\n+1: \"B\"\n+7: \"C\"", 40)]
    [InlineData("packet-beta\ntitle Frame\n0-3 : \"A\"", 4)]
    public void ComputePacketNextBit_Cases(string? code, int expected)
    {
        Assert.Equal(expected, ModernDiagramStudioService.ComputePacketNextBit(code));
    }

    [Fact]
    public void ComputePacketNextBit_TcpTemplateIs256()
    {
        Assert.Equal(256, ModernDiagramStudioService.ComputePacketNextBit(ModernDiagramStudioService.GetTemplate("packet-tcp")!.Code));
    }

    // ---- Block ----

    [Theory]
    [InlineData("rect", "b1[\"Box\"]")]
    [InlineData("round", "b1(\"Box\")")]
    [InlineData("stadium", "b1([\"Box\"])")]
    [InlineData("cylinder", "b1[(\"Box\")]")]
    [InlineData("circle", "b1((\"Box\"))")]
    [InlineData("asymmetric", "b1>\"Box\"]")]
    [InlineData("rhombus", "b1{\"Box\"}")]
    [InlineData("hexagon", "b1{{\"Box\"}}")]
    public void Block_EveryShape(string shape, string expected)
    {
        AssertOk(Build("block-add-block", null, ("id", "b1"), ("label", "Box"), ("shape", shape)), expected);
    }

    [Fact]
    public void Block_WidthAndQuoteEscaping()
    {
        AssertOk(Build("block-add-block", null, ("id", "b1"), ("label", "Say \"hi\""), ("shape", "rect"), ("width", "3")), "b1[\"Say 'hi'\"]:3");
    }

    [Theory]
    [InlineData("0")]
    [InlineData("13")]
    [InlineData("two")]
    public void Block_InvalidWidth(string width)
    {
        AssertError(Build("block-add-block", null, ("id", "b1"), ("label", "Box"), ("shape", "rect"), ("width", width)), "width");
    }

    [Fact]
    public void Block_InvalidShape()
    {
        AssertError(Build("block-add-block", null, ("id", "b1"), ("label", "Box"), ("shape", "triangle")), "shape");
    }

    [Theory]
    [InlineData("block-beta\n  columns 3\n  api[\"API\"] space db\n", "api")]
    [InlineData("block-beta\n  columns 3\n  api[\"API\"] space db\n", "db")]
    [InlineData("block-beta\n  block:grp:2\n    a\n  end\n", "grp")]
    [InlineData("block-beta\n  x:2 y\n", "x")]
    public void Block_DuplicateId(string current, string id)
    {
        AssertError(Build("block-add-block", current, ("id", id), ("label", "Box"), ("shape", "rect")), "id", $"'{id}' already exists in this diagram");
    }

    [Fact]
    public void Block_IdOnlyUsedInArrowIsNotADeclaration()
    {
        AssertOk(Build("block-add-block", "block-beta\n  a --> api2\n", ("id", "api2"), ("label", "API"), ("shape", "rect")), "api2[\"API\"]");
    }

    [Fact]
    public void Arrow_PlainAndLabelled()
    {
        AssertOk(Build("block-add-arrow", null, ("from", "a"), ("to", "b")), "a --> b");
        AssertOk(Build("block-add-arrow", null, ("from", "a"), ("to", "b"), ("label", "calls \"x\"")), "a -- \"calls 'x'\" --> b");
        AssertError(Build("block-add-arrow", null, ("from", "a b"), ("to", "b")), "from");
    }

    // ---- Sankey ----

    [Fact]
    public void Sankey_PlainRow()
    {
        AssertOk(Build("sankey-add-row", null, ("source", "Solar"), ("target", "Grid"), ("value", "120")), "Solar,Grid,120");
    }

    [Fact]
    public void Sankey_QuotesFieldsWithCommasAndQuotes()
    {
        AssertOk(Build("sankey-add-row", null, ("source", "Oil, gas"), ("target", "The \"grid\""), ("value", "1.5")),
            "\"Oil, gas\",\"The \"\"grid\"\"\",1.5");
    }

    [Theory]
    [InlineData("0.123456", "0.123456")]
    [InlineData("2.50", "2.5")]
    [InlineData("007", "7")]
    public void Sankey_NumbersAreInvariant(string value, string expected)
    {
        AssertOk(Build("sankey-add-row", null, ("source", "A"), ("target", "B"), ("value", value)), "A,B," + expected);
    }

    [Theory]
    [InlineData("0")]
    [InlineData("-3")]
    [InlineData("1,5")]
    [InlineData("1e3")]
    [InlineData("0.1234567")]
    [InlineData("ten")]
    public void Sankey_InvalidValue(string value)
    {
        AssertError(Build("sankey-add-row", null, ("source", "A"), ("target", "B"), ("value", value)), "value");
    }

    [Fact]
    public void Sankey_NumbersIgnoreCurrentCulture()
    {
        var previous = System.Globalization.CultureInfo.CurrentCulture;
        try
        {
            System.Globalization.CultureInfo.CurrentCulture = new System.Globalization.CultureInfo("de-DE");
            AssertOk(Build("sankey-add-row", null, ("source", "A"), ("target", "B"), ("value", "1.25")), "A,B,1.25");
        }
        finally
        {
            System.Globalization.CultureInfo.CurrentCulture = previous;
        }
    }

    // ---- Timeline ----

    [Fact]
    public void Period_JoinsSemicolonSeparatedEvents()
    {
        AssertOk(Build("timeline-add-period", null, ("period", "Q3"), ("events", "Discovery; Prototype ;")), "Q3 : Discovery : Prototype");
        AssertOk(Build("timeline-add-period", null, ("period", "2027"), ("events", "Launch")), "2027 : Launch");
    }

    [Fact]
    public void Period_Errors()
    {
        AssertError(Build("timeline-add-period", null, ("period", "Q3"), ("events", " ; ;")), "events");
        AssertError(Build("timeline-add-period", null, ("period", "Q:3"), ("events", "x")), "period");
        AssertError(Build("timeline-add-period", null, ("period", "Q3"), ("events", "a:b")), "events");
    }

    [Fact]
    public void Section_HappyPathAndErrors()
    {
        AssertOk(Build("timeline-add-section", null, ("name", "2028")), "section 2028");
        AssertError(Build("timeline-add-section", null, ("name", "")), "name", "Name is required");
        AssertError(Build("timeline-add-section", null, ("name", "a\nb")), "name");
    }

    // ---- General ----

    [Fact]
    public void UnknownSnippet_Fails()
    {
        var result = Build("no-such-snippet");
        Assert.False(result.Success);
        Assert.Null(result.Field);
        Assert.Contains("no-such-snippet", result.Error);
    }

    [Fact]
    public void TooLongText_Fails()
    {
        AssertError(Build("kanban-add-column", null, ("id", "c"), ("title", new string('x', 201))), "title");
    }

    [Fact]
    public void NullValues_UseDefaultsAndNeverThrow()
    {
        var result = ModernDiagramStudioService.BuildSnippet("arch-add-service", null!, null);
        Assert.True(result.Success);
        Assert.Equal("service service1(server)[Service]", result.Code);
    }

    // ---- WrapAsDiagram ----

    [Fact]
    public void Wrap_IndentsByKind()
    {
        Assert.Equal("architecture-beta\n    service a(server)[A]\n", ModernDiagramStudioService.WrapAsDiagram(StudioDiagramKind.Architecture, "service a(server)[A]"));
        Assert.Equal("packet-beta\n0-7: \"A\"\n", ModernDiagramStudioService.WrapAsDiagram(StudioDiagramKind.Packet, "0-7: \"A\""));
        Assert.Equal("sankey-beta\nA,B,1\n", ModernDiagramStudioService.WrapAsDiagram(StudioDiagramKind.Sankey, "A,B,1\n"));
        Assert.Equal("kanban\n    t1[X]\n", ModernDiagramStudioService.WrapAsDiagram(StudioDiagramKind.Kanban, "  t1[X]"));
    }

    [Fact]
    public void Wrap_MultiLineKeepsRelativeIndentAndNormalizesNewlines()
    {
        var wrapped = ModernDiagramStudioService.WrapAsDiagram(StudioDiagramKind.Block, "block:g:2\r\n  a\r\n\r\nend\r\n");
        Assert.Equal("block-beta\n    block:g:2\n      a\n\n    end\n", wrapped);
        Assert.Equal(StudioDiagramKind.Block, ModernDiagramStudioService.DetectKind(wrapped));
    }

    [Fact]
    public void Wrap_EverySnippetDetectsAsItsKind()
    {
        foreach (var kind in ModernDiagramStudioService.Kinds)
        {
            foreach (var definition in ModernDiagramStudioService.GetSnippetDefinitions(kind))
            {
                var result = ModernDiagramStudioService.BuildSnippet(definition.Id, new Dictionary<string, string?>());
                Assert.Equal(kind, ModernDiagramStudioService.DetectKind(ModernDiagramStudioService.WrapAsDiagram(kind, result.Code)));
            }
        }
    }
}
