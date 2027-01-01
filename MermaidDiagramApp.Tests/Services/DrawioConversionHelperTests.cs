using System.Linq;
using MermaidDiagramApp.Services;

namespace MermaidDiagramApp.Tests.Services;

/// <summary>Colour, label and flowchart-structure helpers shared by the draw.io converters.</summary>
public class DrawioConversionHelperTests
{
    [Theory]
    [InlineData("#F9F", "#ff99ff")]
    [InlineData("#abcdef", "#abcdef")]
    [InlineData("#ABCDEF80", "#abcdef")]
    [InlineData("red", "#ff0000")]
    [InlineData("RebeccaPurple", "#663399")]
    [InlineData("rgb(255, 0, 128)", "#ff0080")]
    [InlineData("rgba(0,0,0,0.5)", "#000000")]
    [InlineData("rgb(100%,50%,0%)", "#ff8000")]
    [InlineData("transparent", "none")]
    public void ColorMap_ToDrawio_Normalizes(string input, string expected)
    {
        Assert.Equal(expected, DrawioColorMap.ToDrawio(input));
    }

    [Theory]
    [InlineData("hsl(120, 50%, 50%)")]
    [InlineData("notacolor")]
    [InlineData("rgb(300,0,0)")]
    [InlineData("")]
    [InlineData(null)]
    public void ColorMap_ToDrawio_RejectsUnsupported(string? input)
    {
        Assert.Null(DrawioColorMap.ToDrawio(input));
    }

    [Fact]
    public void ColorMap_KnowsEveryCssNamedColour()
    {
        Assert.Equal(148, DrawioColorMap.NamedCount);
        foreach (var name in MermaidStyleValueValidator.NamedColors) Assert.NotNull(DrawioColorMap.ToDrawio(name));
    }

    [Theory]
    [InlineData("none", null)]
    [InlineData("default", null)]
    [InlineData("#DAE8FC", "#dae8fc")]
    [InlineData("", null)]
    public void ColorMap_FromDrawio(string input, string? expected)
    {
        Assert.Equal(expected, DrawioColorMap.FromDrawio(input));
    }

    [Theory]
    [InlineData("a #quot;b#quot;", "a \"b\"")]
    [InlineData("#35;1", "#1")]
    [InlineData("I #9829; it", "I ♥ it")]
    [InlineData("#amp; #lt;", "& <")]
    [InlineData("#notanentity;", "#notanentity;")]
    [InlineData("plain", "plain")]
    public void DecodeMermaidEntities(string input, string expected)
    {
        Assert.Equal(expected, DrawioMermaidText.DecodeMermaidEntities(input));
    }

    [Fact]
    public void ToDrawioLabel_EscapesHtml_AndKeepsBreaks()
    {
        var label = DrawioMermaidText.ToDrawioLabel("a<br/>b & <i>c</i>");
        Assert.Equal("a<br>b &amp; &lt;i&gt;c&lt;/i&gt;", label.Html);
        Assert.Equal("a\nb & <i>c</i>", label.PlainText);
    }

    [Fact]
    public void ToDrawioLabel_FullyBoldMarkdown_IsBold()
    {
        var label = DrawioMermaidText.ToDrawioLabel("`**Important**`");
        Assert.True(label.Bold);
        Assert.False(label.WasMarkdown);
        Assert.Equal("Important", label.PlainText);
    }

    [Fact]
    public void ToDrawioLabel_MixedMarkdown_IsPlainWithFlag()
    {
        var label = DrawioMermaidText.ToDrawioLabel("`some **bold** and _it_`");
        Assert.True(label.WasMarkdown);
        Assert.Equal("some bold and it", label.PlainText);
    }

    [Fact]
    public void ToDrawioLabel_FlagsFontAwesome()
    {
        Assert.True(DrawioMermaidText.ToDrawioLabel("fa:fa-car Car").HasFontAwesome);
        Assert.False(DrawioMermaidText.ToDrawioLabel("Car").HasFontAwesome);
    }

    [Theory]
    [InlineData("Load balancer", "Load balancer")]
    [InlineData("say \"hi\"", "\"say #quot;hi#quot;\"")]
    [InlineData("a(b)", "\"a(b)\"")]
    [InlineData("line1\nline2", "\"line1<br>line2\"")]
    [InlineData(" padded ", "\" padded \"")]
    [InlineData("%%{init: {}}%%", "\"#37;#37;{init#58; {}}#37;#37;\"")]
    public void EscapeLabel_IsSafe(string input, string expected)
    {
        var actual = DrawioMermaidText.EscapeLabel(input);
        if (expected.Contains("#58;")) Assert.DoesNotContain("%%", actual);
        else Assert.Equal(expected, actual);
    }

    [Fact]
    public void EscapeLabel_BreakoutAttempt_StaysInsideQuotes()
    {
        var escaped = DrawioMermaidText.EscapeLabel("A\"]; click A call evil()");
        Assert.StartsWith("\"", escaped);
        Assert.EndsWith("\"", escaped);
        Assert.Equal(2, escaped.Count(c => c == '"'));
    }

    [Theory]
    [InlineData("Web_Server", true)]
    [InlineData("a-b", true)]
    [InlineData("end", false)]
    [InlineData("End", true)]
    [InlineData("1abc", false)]
    [InlineData("a b", false)]
    [InlineData("café", false)]
    [InlineData("", false)]
    [InlineData("x-", false)]
    public void IsValidMermaidId(string id, bool expected)
    {
        Assert.Equal(expected, DrawioMermaidText.IsValidMermaidId(id));
    }

    [Theory]
    [InlineData("Load Balancer", "Load_Balancer")]
    [InlineData("  42 API gateway!", "API_gateway")]
    [InlineData("!!!", null)]
    [InlineData("end", null)]
    [InlineData("A very long label that keeps going on", "A_very_long_label_that_k")]
    public void SlugFromLabel(string label, string? expected)
    {
        Assert.Equal(expected, DrawioMermaidText.SlugFromLabel(label));
    }

    [Theory]
    [InlineData("-->", "solid", null, "arrow")]
    [InlineData("---", "solid", null, null)]
    [InlineData("-.->", "dotted", null, "arrow")]
    [InlineData("-.-", "dotted", null, null)]
    [InlineData("==>", "thick", null, "arrow")]
    [InlineData("--o", "solid", null, "circle")]
    [InlineData("--x", "solid", null, "cross")]
    [InlineData("<-->", "solid", "arrow", "arrow")]
    [InlineData("~~~", "invisible", null, null)]
    [InlineData("-->|yes|", "solid", null, "arrow")]
    [InlineData("-- yes -->", "solid", null, "arrow")]
    [InlineData("-. maybe .->", "dotted", null, "arrow")]
    [InlineData("== big ==>", "thick", null, "arrow")]
    public void ParseLink(string token, string line, string? start, string? end)
    {
        var shape = DrawioFlowchartStructure.ParseLink(token);
        Assert.Equal(line, shape.Line);
        Assert.Equal(start, shape.StartHead);
        Assert.Equal(end, shape.EndHead);
    }

    [Theory]
    [InlineData("subgraph one [First group]", "one", "First group")]
    [InlineData("  subgraph api[\"API (v2)\"]", "api", "API (v2)")]
    [InlineData("subgraph Backend services", "Backend services", "Backend services")]
    [InlineData("subgraph \"Quoted\"", "Quoted", "Quoted")]
    public void ParseSubgraph(string line, string id, string title)
    {
        Assert.Equal((id, title), DrawioFlowchartStructure.ParseSubgraph(line));
    }

    [Theory]
    [InlineData("click A href \"https://x.y\" \"tip\"", "A", "https://x.y", false)]
    [InlineData("click B \"docs/readme.md\"", "B", "docs/readme.md", false)]
    [InlineData("click C call doIt()", "C", null, true)]
    [InlineData("click D callback", "D", null, true)]
    public void ParseClick(string line, string id, string? href, bool callback)
    {
        var click = DrawioFlowchartStructure.ParseClick(line);
        Assert.NotNull(click);
        Assert.Equal(id, click!.NodeId);
        Assert.Equal(href, click.Href);
        Assert.Equal(callback, click.IsCallback);
    }

    [Fact]
    public void ParseAttributes_ReadsShapeAndLabel()
    {
        Assert.Equal(("cyl", "DB main"), DrawioFlowchartStructure.ParseAttributes("@{ shape: Cyl, label: \"DB main\" }"));
        Assert.Equal((null, null), DrawioFlowchartStructure.ParseAttributes(null));
    }

    [Fact]
    public void Structure_ComputesNestingMembershipAndDirections()
    {
        const string text = "flowchart LR\n    X --> A\n    subgraph outer [Outer]\n        direction TB\n        A --> B\n        subgraph inner\n            C\n        end\n    end\n    click B href \"https://example.com\"\n";
        var lines = MarkdownFenceScanner.SplitLines(text);
        var block = MermaidElementLocator.EnumerateBlocks(text, false)[0];
        var model = FlowchartStatementParser.Parse(lines, block)!;
        var structure = DrawioFlowchartStructure.Build(model, lines);

        Assert.Equal("LR", structure.Direction);
        Assert.Equal(2, structure.Subgraphs.Count);
        Assert.Equal("outer", structure.Subgraphs[0].Id);
        Assert.Equal("Outer", structure.Subgraphs[0].Title);
        Assert.Equal("TB", structure.Subgraphs[0].Direction);
        Assert.Equal("outer", structure.Subgraphs[1].ParentId);
        Assert.Equal("outer", structure.Membership["A"]);
        Assert.Equal("outer", structure.Membership["B"]);
        Assert.Equal("inner", structure.Membership["C"]);
        Assert.False(structure.Membership.ContainsKey("X"));
        Assert.Single(structure.Clicks);
    }
}
