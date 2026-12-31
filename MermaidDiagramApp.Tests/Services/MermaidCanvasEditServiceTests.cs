using System.Text.Json;
using MermaidDiagramApp.Services;

namespace MermaidDiagramApp.Tests.Services;

/// <summary>
/// Canvas Edit source operations: add / connect / reshape / delete node / delete edge, the
/// insertion point, id rules, quoting, chain and group splitting, directive cleanup, linkStyle
/// renumbering and the edge map. Table-driven over .mmd and Markdown, LF and CRLF, space and tab
/// indents; every success is checked against <see cref="SourceEdit.GetReplacement"/> too.
/// </summary>
public class MermaidCanvasEditServiceTests
{
    public enum Host { Mmd, Markdown, MmdCrlf, MarkdownCrlf }

    private const string Spaces = "    ";
    private const string Tab = "\t";

    private static bool IsMarkdown(Host host) => host is Host.Markdown or Host.MarkdownCrlf;

    private static int Index(Host host) => IsMarkdown(host) ? 1 : 0;

    /// <summary>Document line of the target diagram's first line, minus one.</summary>
    private static int Offset(Host host) => IsMarkdown(host) ? 11 : 0;

    /// <summary>The diagram as a .mmd file, or as the second fence of a Markdown document (after another flowchart).</summary>
    private static string Wrap(string diagram, Host host, string indent = Spaces)
    {
        diagram = diagram.Replace("»", indent);
        var text = IsMarkdown(host)
            ? "# Doc\n\n```mermaid\ngraph LR\n  X --> Y\n  Y --> N1\n```\n\nText between\n\n```mermaid\n" + diagram + "\n```\n\nTail text\n"
            : diagram;
        return host is Host.MmdCrlf or Host.MarkdownCrlf ? text.Replace("\n", "\r\n") : text;
    }

    public static IEnumerable<object[]> Cases() =>
        from host in Enum.GetValues<Host>()
        from indent in new[] { Spaces, Tab }
        select new object[] { host, indent };

    private delegate CanvasEditResult Operation(string source, int diagramIndex, bool isMarkdown);

    /// <summary>Runs <paramref name="operation"/> on <paramref name="before"/> and checks the whole document and the replacement round-trip.</summary>
    private static CanvasEditResult Check(string before, string expected, Operation operation, Host host = Host.Mmd, string indent = Spaces)
    {
        var source = Wrap(before, host, indent);
        var result = operation(source, Index(host), IsMarkdown(host));
        Assert.True(result.Success, result.ErrorMessage);
        Assert.Null(result.ErrorMessage);

        var want = Wrap(expected, host, indent);
        Assert.Equal(want, result.UpdatedSource);

        var edit = Assert.IsType<SourceEdit>(result.Edit);
        Assert.True(MermaidSourceEditService.MatchesExpected(source, edit));
        var lines = MarkdownFenceScanner.SplitLines(source);
        var (start, length, text) = edit.GetReplacement(lines);
        var applied = string.Join("\n", lines).Remove(start, length).Insert(start, text);
        Assert.Equal(want.Replace("\r\n", "\n"), applied);
        return result;
    }

    private static CanvasEditResult Failure(string before, Operation operation, string error, Host host = Host.Mmd)
    {
        var source = Wrap(before, host);
        var result = operation(source, Index(host), IsMarkdown(host));
        Assert.False(result.Success);
        Assert.Equal(error, result.ErrorMessage);
        Assert.Equal(source, result.UpdatedSource);
        Assert.Null(result.Edit);
        return result;
    }

    #region Helpers

    [Theory]
    [InlineData(CanvasNodeShape.Rect, "[", "]")]
    [InlineData(CanvasNodeShape.Rounded, "(", ")")]
    [InlineData(CanvasNodeShape.Diamond, "{", "}")]
    [InlineData(CanvasNodeShape.Database, "[(", ")]")]
    [InlineData(CanvasNodeShape.Circle, "((", "))")]
    public void GetDelimiters_AndNameRoundTrip(CanvasNodeShape shape, string open, string close)
    {
        Assert.Equal((open, close), MermaidCanvasEditService.GetDelimiters(shape));
        Assert.True(MermaidCanvasEditService.TryParseShape(" " + MermaidCanvasEditService.GetShapeName(shape).ToUpperInvariant() + " ", out var parsed));
        Assert.Equal(shape, parsed);
    }

    [Theory]
    [InlineData(CanvasEdgeStyle.Arrow, "-->")]
    [InlineData(CanvasEdgeStyle.Dotted, "-.->")]
    [InlineData(CanvasEdgeStyle.Thick, "==>")]
    public void GetArrow_AndNameRoundTrip(CanvasEdgeStyle style, string arrow)
    {
        Assert.Equal(arrow, MermaidCanvasEditService.GetArrow(style));
        Assert.True(MermaidCanvasEditService.TryParseEdgeStyle(MermaidCanvasEditService.GetEdgeStyleName(style), out var parsed));
        Assert.Equal(style, parsed);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("square")]
    [InlineData("Rect ")]
    public void TryParse_RejectsUnknown(string? value)
    {
        if (value == "Rect ")
        {
            Assert.True(MermaidCanvasEditService.TryParseShape(value, out _));
            Assert.False(MermaidCanvasEditService.TryParseEdgeStyle(value, out _));
            return;
        }
        Assert.False(MermaidCanvasEditService.TryParseShape(value, out _));
        Assert.False(MermaidCanvasEditService.TryParseEdgeStyle(value, out _));
    }

    [Fact]
    public void GenerateNodeId_FirstFreeCaseInsensitive()
    {
        Assert.Equal("N1", MermaidCanvasEditService.GenerateNodeId(new HashSet<string>()));
        Assert.Equal("N3", MermaidCanvasEditService.GenerateNodeId(new HashSet<string> { "N1", "n2", "N4" }));
    }

    [Theory]
    [InlineData("Valid_1", null)]
    [InlineData("_x", null)]
    [InlineData("", "Use letters, digits and _ (start with a letter)")]
    [InlineData(null, "Use letters, digits and _ (start with a letter)")]
    [InlineData("1abc", "Use letters, digits and _ (start with a letter)")]
    [InlineData("a-b", "Use letters, digits and _ (start with a letter)")]
    [InlineData("a b", "Use letters, digits and _ (start with a letter)")]
    [InlineData("end", "'end' is a reserved word in Mermaid")]
    [InlineData("End", "'End' is a reserved word in Mermaid")]
    [InlineData("classDef", "'classDef' is a reserved word in Mermaid")]
    [InlineData("HREF", "'HREF' is a reserved word in Mermaid")]
    [InlineData("taken", "Node ID 'taken' already exists")]
    [InlineData("TAKEN", "Node ID 'TAKEN' already exists")]
    public void ValidateNodeId(string? id, string? error)
    {
        Assert.Equal(error, MermaidCanvasEditService.ValidateNodeId(id, new HashSet<string> { "taken" }));
    }

    [Fact]
    public void ValidateNodeId_LengthLimit()
    {
        Assert.Null(MermaidCanvasEditService.ValidateNodeId(new string('a', 64), new HashSet<string>()));
        Assert.Equal("Node IDs are limited to 64 characters", MermaidCanvasEditService.ValidateNodeId(new string('a', 65), new HashSet<string>()));
    }

    [Fact]
    public void ReservedIds_ListsMermaidKeywords()
    {
        foreach (var word in new[] { "end", "graph", "flowchart", "subgraph", "style", "class", "classDef", "click", "linkStyle", "direction", "default", "call", "href" })
        {
            Assert.Contains(word, MermaidCanvasEditService.ReservedIds);
        }
    }

    #endregion

    #region Failures shared by every operation

    public static IEnumerable<object[]> AllOperations() => new[]
    {
        new object[] { "add" }, new object[] { "connect" }, new object[] { "shape" }, new object[] { "deleteNode" }, new object[] { "deleteEdge" }
    };

    private static CanvasEditResult RunNamed(string name, string? source, int index, bool? isMarkdown) => name switch
    {
        "add" => MermaidCanvasEditService.AddNode(source, index, "X", CanvasNodeShape.Rect, isMarkdown: isMarkdown),
        "connect" => MermaidCanvasEditService.ConnectNodes(source, index, "A", "B", isMarkdown: isMarkdown),
        "shape" => MermaidCanvasEditService.ChangeNodeShape(source, index, "A", CanvasNodeShape.Circle, isMarkdown),
        "deleteNode" => MermaidCanvasEditService.DeleteNode(source, index, "A", isMarkdown),
        _ => MermaidCanvasEditService.DeleteEdge(source, index, "A", "B", 0, isMarkdown)
    };

    [Theory]
    [MemberData(nameof(AllOperations))]
    public void NonFlowchart_Fails(string operation)
    {
        var result = RunNamed(operation, "sequenceDiagram\n    A->>B: hi", 0, false);
        Assert.False(result.Success);
        Assert.Equal(MermaidCanvasEditService.NotFlowchartMessage, result.ErrorMessage);
    }

    [Theory]
    [MemberData(nameof(AllOperations))]
    public void StaleDiagramIndex_Fails(string operation)
    {
        foreach (var index in new[] { -1, 1, 7 })
        {
            var result = RunNamed(operation, "graph TD\n    A --> B", index, false);
            Assert.False(result.Success);
            Assert.Equal(MermaidCanvasEditService.StaleDiagramMessage, result.ErrorMessage);
        }
    }

    [Theory]
    [MemberData(nameof(AllOperations))]
    public void NullOrEmptySource_NeverThrows(string operation)
    {
        foreach (var source in new[] { null, string.Empty, "\n\n" })
        {
            var result = RunNamed(operation, source, 0, null);
            Assert.False(result.Success);
            Assert.Equal(MermaidCanvasEditService.StaleDiagramMessage, result.ErrorMessage);
        }
    }

    [Fact]
    public void AutoDetectsMarkdown()
    {
        var text = "# T\n\n```mermaid\ngraph TD\n    A --> B\n```\n";
        var result = MermaidCanvasEditService.AddNode(text, 0, "New", CanvasNodeShape.Rect);
        Assert.True(result.Success, result.ErrorMessage);
        Assert.Equal("# T\n\n```mermaid\ngraph TD\n    A --> B\n    N1[New]\n```\n", result.UpdatedSource);

        var mmd = MermaidCanvasEditService.AddNode("graph TD\n    A --> B", 0, "New", CanvasNodeShape.Rect);
        Assert.Equal("graph TD\n    A --> B\n    N1[New]", mmd.UpdatedSource);
    }

    #endregion

    #region AddNode

    public static IEnumerable<object[]> ShapeCases() =>
        from shape in new[]
        {
            (CanvasNodeShape.Rect, "N1[Orders DB]"), (CanvasNodeShape.Rounded, "N1(Orders DB)"), (CanvasNodeShape.Diamond, "N1{Orders DB}"),
            (CanvasNodeShape.Database, "N1[(Orders DB)]"), (CanvasNodeShape.Circle, "N1((Orders DB))")
        }
        from host in Enum.GetValues<Host>()
        from indent in new[] { Spaces, Tab }
        select new object[] { shape.Item1, shape.Item2, host, indent };

    [Theory]
    [MemberData(nameof(ShapeCases))]
    public void AddNode_EveryShape(CanvasNodeShape shape, string written, Host host, string indent)
    {
        var result = Check("flowchart TD\n»A --> B\n»B --> C", "flowchart TD\n»A --> B\n»B --> C\n»" + written,
            (s, i, md) => MermaidCanvasEditService.AddNode(s, i, "Orders DB", shape, isMarkdown: md), host, indent);

        Assert.Equal("N1", result.NodeId);
        Assert.Equal("Added node N1 \"Orders DB\"", result.Summary);
        Assert.Equal(Offset(host) + 4, result.ModifiedLine);
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public void AddNode_BeforeTrailingStylingLines(Host host, string indent)
    {
        Check("graph TD\n»A --> B\n\n»classDef hot fill:#f00\n»class A hot\n»linkStyle 0 stroke:red\n»click A href \"https://x\"\n»style B fill:#0f0",
              "graph TD\n»A --> B\n»N1[New]\n\n»classDef hot fill:#f00\n»class A hot\n»linkStyle 0 stroke:red\n»click A href \"https://x\"\n»style B fill:#0f0",
              (s, i, md) => MermaidCanvasEditService.AddNode(s, i, "New", CanvasNodeShape.Rect, isMarkdown: md), host, indent);
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public void AddNode_AfterSubgraphEnd(Host host, string indent)
    {
        Check("graph TD\n»subgraph S [Group]\n»»A --> B\n»end\n",
              "graph TD\n»subgraph S [Group]\n»»A --> B\n»end\n»N1(Box)\n",
              (s, i, md) => MermaidCanvasEditService.AddNode(s, i, "Box", CanvasNodeShape.Rounded, isMarkdown: md), host, indent);
    }

    [Theory]
    [InlineData(Host.Mmd)]
    [InlineData(Host.Markdown)]
    [InlineData(Host.MarkdownCrlf)]
    public void AddNode_HeaderOnly_IndentsFourSpaces(Host host)
    {
        var result = Check("graph TD", "graph TD\n    N1{Decide}",
            (s, i, md) => MermaidCanvasEditService.AddNode(s, i, "Decide", CanvasNodeShape.Diamond, isMarkdown: md), host);
        Assert.Equal(Offset(host) + 2, result.ModifiedLine);
    }

    [Theory]
    [InlineData(Host.Mmd)]
    [InlineData(Host.MarkdownCrlf)]
    public void AddNode_HeaderWithStatements(Host host)
    {
        Check("graph TD; A-->B", "graph TD; A-->B\n    N1[New]",
            (s, i, md) => MermaidCanvasEditService.AddNode(s, i, "New", CanvasNodeShape.Rect, isMarkdown: md), host);
    }

    [Fact]
    public void AddNode_UnclosedFence_InsertsAfterLastContentLine()
    {
        var text = "# T\n\n```mermaid\ngraph TD\n    A --> B\n\n";
        var result = MermaidCanvasEditService.AddNode(text, 0, "New", CanvasNodeShape.Rect, isMarkdown: true);
        Assert.True(result.Success, result.ErrorMessage);
        Assert.Equal("# T\n\n```mermaid\ngraph TD\n    A --> B\n    N1[New]\n\n", result.UpdatedSource);
        Assert.Equal(6, result.ModifiedLine);
    }

    [Fact]
    public void AddNode_GeneratedId_AvoidsEveryKnownId()
    {
        var result = Check(
            "graph TD\n»N1 --> n2\n»subgraph N5 [Group]\n»»A\n»end\n»classDef N3 fill:#fff\n»click N4 href \"https://x\"",
            "graph TD\n»N1 --> n2\n»subgraph N5 [Group]\n»»A\n»end\n»N6[New]\n»classDef N3 fill:#fff\n»click N4 href \"https://x\"",
            (s, i, md) => MermaidCanvasEditService.AddNode(s, i, "New", CanvasNodeShape.Rect, isMarkdown: md));
        Assert.Equal("N6", result.NodeId);
    }

    [Fact]
    public void AddNode_ExplicitId()
    {
        var result = Check("graph TD\n»A --> B", "graph TD\n»A --> B\n»orders_db[(Orders)]",
            (s, i, md) => MermaidCanvasEditService.AddNode(s, i, "Orders", CanvasNodeShape.Database, "orders_db", md));
        Assert.Equal("orders_db", result.NodeId);
        Assert.Equal("Added node orders_db \"Orders\"", result.Summary);
    }

    [Theory]
    [InlineData("A", "Node ID 'A' already exists")]
    [InlineData("hot", "Node ID 'hot' already exists")]
    [InlineData("Linked", "Node ID 'Linked' already exists")]
    [InlineData("grp", "Node ID 'grp' already exists")]
    [InlineData("Painted", "Node ID 'Painted' already exists")]
    [InlineData("end", "'end' is a reserved word in Mermaid")]
    [InlineData("subgraph", "'subgraph' is a reserved word in Mermaid")]
    [InlineData("9lives", "Use letters, digits and _ (start with a letter)")]
    public void AddNode_IdCollisionsAndRules(string id, string error)
    {
        foreach (var host in Enum.GetValues<Host>())
        {
            Failure("graph TD\n    A --> B\n    subgraph grp [Group]\n        C\n    end\n    classDef hot fill:#f00\n    click Linked href \"https://x\"\n    style Painted fill:#0f0",
                (s, i, md) => MermaidCanvasEditService.AddNode(s, i, "Label", CanvasNodeShape.Rect, id, md), error, host);
        }
    }

    [Theory]
    [InlineData("a (b)", CanvasNodeShape.Rect, "N1[\"a (b)\"]")]
    [InlineData("say \"hi\"", CanvasNodeShape.Rect, "N1[\"say #quot;hi#quot;\"]")]
    [InlineData("x|y", CanvasNodeShape.Rounded, "N1(\"x|y\")")]
    [InlineData("50% #1", CanvasNodeShape.Diamond, "N1{\"50% #1\"}")]
    [InlineData("a;b", CanvasNodeShape.Circle, "N1((\"a;b\"))")]
    [InlineData("Orders (main)", CanvasNodeShape.Database, "N1[(\"Orders (main)\")]")]
    [InlineData("  padded  ", CanvasNodeShape.Rect, "N1[padded]")]
    [InlineData("Plain words", CanvasNodeShape.Rect, "N1[Plain words]")]
    public void AddNode_QuotesSpecialLabels(string label, CanvasNodeShape shape, string written)
    {
        Check("graph TD\n»A", "graph TD\n»A\n»" + written,
            (s, i, md) => MermaidCanvasEditService.AddNode(s, i, label, shape, isMarkdown: md));
    }

    [Theory]
    [InlineData("", "Enter a label")]
    [InlineData("   ", "Enter a label")]
    [InlineData("two\nlines", "Use <br/> for line breaks")]
    public void AddNode_InvalidLabel(string label, string error)
    {
        Failure("graph TD\n    A", (s, i, md) => MermaidCanvasEditService.AddNode(s, i, label, CanvasNodeShape.Rect, isMarkdown: md), error);
    }

    [Fact]
    public void AddNode_LongLabel_Fails()
    {
        Failure("graph TD\n    A", (s, i, md) => MermaidCanvasEditService.AddNode(s, i, new string('x', 501), CanvasNodeShape.Rect, isMarkdown: md),
            "Labels are limited to 500 characters");
    }

    #endregion

    #region ConnectNodes

    public static IEnumerable<object[]> ConnectCases() =>
        from style in new[]
        {
            (CanvasEdgeStyle.Arrow, (string?)null, "A --> B", "Connected A → B"),
            (CanvasEdgeStyle.Dotted, null, "A -.-> B", "Connected A → B (dotted)"),
            (CanvasEdgeStyle.Thick, null, "A ==> B", "Connected A → B (thick)"),
            (CanvasEdgeStyle.Arrow, "yes", "A -->|yes| B", "Connected A → B (\"yes\")"),
            (CanvasEdgeStyle.Dotted, "x", "A -.->|x| B", "Connected A → B (dotted, \"x\")"),
            (CanvasEdgeStyle.Thick, "go", "A ==>|go| B", "Connected A → B (thick, \"go\")")
        }
        from host in Enum.GetValues<Host>()
        from indent in new[] { Spaces, Tab }
        select new object[] { style.Item1, style.Item2!, style.Item3, style.Item4, host, indent };

    [Theory]
    [MemberData(nameof(ConnectCases))]
    public void ConnectNodes_StylesAndLabels(CanvasEdgeStyle style, string? label, string written, string summary, Host host, string indent)
    {
        var result = Check("graph LR\n»A[Start]\n»B[End]\n»classDef hot fill:#f00", "graph LR\n»A[Start]\n»B[End]\n»" + written + "\n»classDef hot fill:#f00",
            (s, i, md) => MermaidCanvasEditService.ConnectNodes(s, i, "A", "B", style, label, md), host, indent);
        Assert.Equal(summary, result.Summary);
    }

    [Theory]
    [InlineData("x (y)", "A -->|\"x (y)\"| B")]
    [InlineData("say \"hi\"", "A -->|\"say #quot;hi#quot;\"| B")]
    [InlineData(" ok ", "A -->|ok| B")]
    [InlineData("", "A --> B")]
    [InlineData("   ", "A --> B")]
    public void ConnectNodes_LabelQuoting(string label, string written)
    {
        Check("graph LR\n»A --> C\n»B", "graph LR\n»A --> C\n»B\n»" + written,
            (s, i, md) => MermaidCanvasEditService.ConnectNodes(s, i, "A", "B", CanvasEdgeStyle.Arrow, label, md));
    }

    [Fact]
    public void ConnectNodes_SelfLoop()
    {
        var result = Check("graph LR\n»A", "graph LR\n»A\n»A --> A",
            (s, i, md) => MermaidCanvasEditService.ConnectNodes(s, i, "A", "A", isMarkdown: md));
        Assert.Equal("Connected A → A", result.Summary);
    }

    [Fact]
    public void ConnectNodes_PipeInLabel_Fails()
    {
        Failure("graph LR\n    A --> B", (s, i, md) => MermaidCanvasEditService.ConnectNodes(s, i, "A", "B", CanvasEdgeStyle.Arrow, "a|b", md),
            "Edge labels can't contain |");
    }

    [Theory]
    [InlineData("A", "grp", "Connect nodes, not subgraphs")]
    [InlineData("grp", "A", "Connect nodes, not subgraphs")]
    [InlineData("A", "Zed", "Node 'Zed' not found")]
    [InlineData("hot", "A", "Node 'hot' not found")]
    public void ConnectNodes_InvalidEnds(string from, string to, string error)
    {
        Failure("graph LR\n    A --> B\n    subgraph grp\n        C\n    end\n    classDef hot fill:#f00",
            (s, i, md) => MermaidCanvasEditService.ConnectNodes(s, i, from, to, isMarkdown: md), error);
    }

    #endregion

    #region ChangeNodeShape

    public static IEnumerable<object[]> ReshapeCases() =>
        from shape in new (string Before, CanvasNodeShape Shape, string After)[]
        {
            ("A[Label]", CanvasNodeShape.Diamond, "A{Label}"),
            ("A(Label)", CanvasNodeShape.Rect, "A[Label]"),
            ("A{Label}", CanvasNodeShape.Circle, "A((Label))"),
            ("A[(Label)]", CanvasNodeShape.Rounded, "A(Label)"),
            ("A((Label))", CanvasNodeShape.Database, "A[(Label)]"),
            ("A{{Label}}", CanvasNodeShape.Rect, "A[Label]"),
            ("A[/Label/]", CanvasNodeShape.Rounded, "A(Label)"),
            ("A[\"Quoted (x)\"]", CanvasNodeShape.Diamond, "A{\"Quoted (x)\"}"),
            ("A[ spaced ]", CanvasNodeShape.Circle, "A(( spaced ))"),
            ("A[x #quot;y#quot;]", CanvasNodeShape.Rounded, "A(x #quot;y#quot;)"),
            ("A[\"`**bold**`\"]", CanvasNodeShape.Diamond, "A{\"`**bold**`\"}"),
            ("A[f(x)]", CanvasNodeShape.Rounded, "A(\"f(x)\")"),
            ("A(a [b])", CanvasNodeShape.Database, "A[(\"a [b]\")]"),
            ("A[Go]:::hot", CanvasNodeShape.Diamond, "A{Go}:::hot")
        }
        from host in new[] { Host.Mmd, Host.MarkdownCrlf }
        select new object[] { shape.Before, shape.Shape, shape.After, host };

    [Theory]
    [MemberData(nameof(ReshapeCases))]
    public void ChangeNodeShape_ReplacesDelimitersOnly(string before, CanvasNodeShape shape, string after, Host host)
    {
        var result = Check("graph TD\n»" + before + " --> B\n»A --> C", "graph TD\n»" + after + " --> B\n»A --> C",
            (s, i, md) => MermaidCanvasEditService.ChangeNodeShape(s, i, "A", shape, md), host, Tab);
        Assert.Equal("A", result.NodeId);
        Assert.StartsWith("Changed A to a ", result.Summary);
    }

    [Fact]
    public void ChangeNodeShape_UsesFirstShapedDeclaration()
    {
        Check("graph TD\n»A --> B\n»A[First]\n»A(Second)", "graph TD\n»A --> B\n»A((First))\n»A(Second)",
            (s, i, md) => MermaidCanvasEditService.ChangeNodeShape(s, i, "A", CanvasNodeShape.Circle, md));
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public void ChangeNodeShape_BareNode_InsertsDeclaration(Host host, string indent)
    {
        var result = Check("graph TD\n»A --> B", "graph TD\n»B{B}\n»A --> B",
            (s, i, md) => MermaidCanvasEditService.ChangeNodeShape(s, i, "B", CanvasNodeShape.Diamond, md), host, indent);
        Assert.Equal("Changed B to a diamond", result.Summary);
    }

    [Fact]
    public void ChangeNodeShape_OnHeaderLine()
    {
        Check("graph TD; A[x]-->B", "graph TD; A{x}-->B",
            (s, i, md) => MermaidCanvasEditService.ChangeNodeShape(s, i, "A", CanvasNodeShape.Diamond, md));
    }

    [Fact]
    public void ChangeNodeShape_SameShape_NoEdit()
    {
        var source = "graph TD\n    A{Decide} --> B";
        var result = MermaidCanvasEditService.ChangeNodeShape(source, 0, "A", CanvasNodeShape.Diamond, false);
        Assert.True(result.Success);
        Assert.Null(result.Edit);
        Assert.Equal("Already a diamond", result.Summary);
        Assert.Equal(source, result.UpdatedSource);
        Assert.Equal(0, result.ModifiedLine);
    }

    [Fact]
    public void ChangeNodeShape_AttributeShape_Refused()
    {
        Failure("graph TD\n    A@{ shape: cyl } --> B", (s, i, md) => MermaidCanvasEditService.ChangeNodeShape(s, i, "A", CanvasNodeShape.Rect, md),
            "Nodes declared with @{ shape } can't be reshaped here. Edit the source.");
    }

    [Theory]
    [InlineData("grp", "Subgraphs have no node shape")]
    [InlineData("Nope", "Node 'Nope' not found")]
    public void ChangeNodeShape_InvalidTargets(string id, string error)
    {
        Failure("graph TD\n    A --> B\n    subgraph grp\n        C\n    end",
            (s, i, md) => MermaidCanvasEditService.ChangeNodeShape(s, i, id, CanvasNodeShape.Rect, md), error);
    }

    [Fact]
    public void GetNodeShape_ReadsDeclaration()
    {
        const string source = "graph TD\n    A[(DB)] --> B\n    C{{Hex}}";
        Assert.Equal(CanvasNodeShape.Database, MermaidCanvasEditService.GetNodeShape(source, 0, "A"));
        Assert.Null(MermaidCanvasEditService.GetNodeShape(source, 0, "B"));
        Assert.Null(MermaidCanvasEditService.GetNodeShape(source, 0, "C"));
        Assert.Null(MermaidCanvasEditService.GetNodeShape(source, 3, "A"));
    }

    #endregion

    #region DeleteNode

    public static IEnumerable<object[]> DeleteNodeCases() =>
        from c in new (string Before, string Id, string After, int Edges)[]
        {
            ("graph TD\n»A --> B --> C", "B", "graph TD\n»A\n»C", 2),
            ("graph TD\n»A --> B --> C", "C", "graph TD\n»A --> B", 1),
            ("graph TD\n»A --> B --> C", "A", "graph TD\n»B --> C", 1),
            ("graph TD\n»A --> B", "A", "graph TD\n»B", 1),
            ("graph TD\n»A & B --> C", "A", "graph TD\n»B --> C", 1),
            ("graph TD\n»A --> B & C", "B", "graph TD\n»A --> C", 1),
            ("graph TD\n»A & B --> C --> D", "C", "graph TD\n»A & B\n»D", 3),
            ("graph TD\n»A --> B --> C --> D", "B", "graph TD\n»A\n»C --> D", 2),
            ("graph TD\n»A --> B; B --> C\n»D", "B", "graph TD\n»A\n»C\n»D", 2),
            ("graph TD\n»A[Start]:::go -->|yes| B{Q} -.-> C((End))", "B", "graph TD\n»A[Start]:::go\n»C((End))", 2),
            ("graph TD\n»A -->|yes| B -.-> C -->|no| D", "D", "graph TD\n»A -->|yes| B -.-> C", 1),
            ("graph TD\n»A --> B %% note\n»C", "B", "graph TD\n»A %% note\n»C", 1),
            ("graph TD\n»B\n»A --> C", "B", "graph TD\n»A --> C", 0),
            ("graph TD\n»B %% lonely\n»A", "B", "graph TD\n»%% lonely\n»A", 0),
            ("graph TD\n»A --> B\n»C --> B\n»C --> D", "B", "graph TD\n»A\n»C\n»C --> D", 2),
            ("graph TD\n»subgraph S [Group]\n»»A --> B\n»»B --> C\n»end\n»C --> D", "B", "graph TD\n»subgraph S [Group]\n»»A\n»»C\n»end\n»C --> D", 2),
        }
        from host in Enum.GetValues<Host>()
        from indent in new[] { Spaces, Tab }
        select new object[] { c.Before, c.Id, c.After, c.Edges, host, indent };

    [Theory]
    [MemberData(nameof(DeleteNodeCases))]
    public void DeleteNode_RewritesStatements(string before, string id, string after, int edges, Host host, string indent)
    {
        var result = Check(before, after, (s, i, md) => MermaidCanvasEditService.DeleteNode(s, i, id, md), host, indent);
        Assert.Equal(edges, result.RemovedEdgeCount);
        Assert.Equal($"Deleted node {id}" + (edges == 0 ? string.Empty : $" and {edges} edge{(edges == 1 ? string.Empty : "s")}"), result.Summary);
        Assert.Empty(result.Warnings);
    }

    [Theory]
    [InlineData(Host.Mmd)]
    [InlineData(Host.MarkdownCrlf)]
    public void DeleteNode_OnHeaderLine(Host host)
    {
        Check("graph TD; A-->B; B-->C", "graph TD\n    A\n    C",
            (s, i, md) => MermaidCanvasEditService.DeleteNode(s, i, "B", md), host);
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public void DeleteNode_CleansClickStyleAndClass(Host host, string indent)
    {
        var result = Check(
            "graph TD\n»A --> B\n»B --> C\n»classDef hot fill:#f00\n»class A,B,C hot\n»class B cold\n»click B href \"https://x\"\n»click A href \"https://y\"\n»style B fill:#0f0\n»style C fill:#00f",
            "graph TD\n»A\n»C\n»classDef hot fill:#f00\n»class A,C hot\n»click A href \"https://y\"\n»style C fill:#00f",
            (s, i, md) => MermaidCanvasEditService.DeleteNode(s, i, "B", md), host, indent);
        Assert.Equal(2, result.RemovedEdgeCount);
        Assert.Equal(Offset(host) + 2, result.ModifiedLine);
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public void DeleteNode_RenumbersLinkStyle(Host host, string indent)
    {
        var result = Check(
            "graph TD\n»A --> B\n»B --> C\n»C --> D\n»D --> E\n»linkStyle 0 stroke:red\n»linkStyle 1,2,3 stroke:blue\n»linkStyle 3 stroke-width:4px\n»linkStyle default stroke:gray",
            "graph TD\n»A\n»C\n»C --> D\n»D --> E\n»linkStyle 0,1 stroke:blue\n»linkStyle 1 stroke-width:4px\n»linkStyle default stroke:gray",
            (s, i, md) => MermaidCanvasEditService.DeleteNode(s, i, "B", md), host, indent);
        Assert.Equal(new[] { MermaidCanvasEditService.LinkStyleRenumberedWarning }, result.Warnings);
    }

    [Fact]
    public void DeleteNode_LinkStyleBeforeRemovedEdgesUnchanged_NoWarning()
    {
        var result = Check("graph TD\n»A --> B\n»B --> C\n»linkStyle 0 stroke:red", "graph TD\n»A --> B\n»B\n»linkStyle 0 stroke:red",
            (s, i, md) => MermaidCanvasEditService.DeleteNode(s, i, "C", md));
        Assert.Empty(result.Warnings);
    }

    [Theory]
    [InlineData("grp", "Delete subgraphs in the editor")]
    [InlineData("Nope", "Node 'Nope' not found")]
    [InlineData("hot", "Node 'hot' not found")]
    public void DeleteNode_InvalidTargets(string id, string error)
    {
        Failure("graph TD\n    A --> B\n    subgraph grp\n        C\n    end\n    classDef hot fill:#f00",
            (s, i, md) => MermaidCanvasEditService.DeleteNode(s, i, id, md), error);
    }

    #endregion

    #region DeleteEdge

    public static IEnumerable<object[]> DeleteEdgeCases() =>
        from c in new (string Before, string From, string To, int Occ, string After, string Summary)[]
        {
            ("graph TD\n»A --> B\n»A --> C\n»B --> C", "A", "B", 0, "graph TD\n»A --> C\n»B --> C", "Deleted edge A → B"),
            ("graph TD\n»A[Start] --> B", "A", "B", 0, "graph TD\n»A[Start]\n»B", "Deleted edge A → B"),
            ("graph TD\n»A --> B\n»A -->|two| B\n»B --> C", "A", "B", 0, "graph TD\n»A -->|two| B\n»B --> C", "Deleted edge A → B"),
            ("graph TD\n»A --> B\n»A -->|two| B\n»B --> C", "A", "B", 1, "graph TD\n»A --> B\n»B --> C", "Deleted edge A → B"),
            ("graph TD\n»A --> B --> C", "B", "C", 0, "graph TD\n»A --> B\n»C", "Deleted edge B → C"),
            ("graph TD\n»A --> B --> C\n»C --> D", "B", "C", 0, "graph TD\n»A --> B\n»C --> D", "Deleted edge B → C"),
            ("graph TD\n»A --> B --> C --> D", "B", "C", 0, "graph TD\n»A --> B\n»C --> D", "Deleted edge B → C"),
            ("graph TD\n»A[a] --> B[b] --> C[c]", "A", "B", 0, "graph TD\n»B[b] --> C[c]\n»A[a]", "Deleted edge A → B"),
            ("graph TD\n»A & B --> C", "A", "C", 0, "graph TD\n»B --> C\n»A", "Deleted edge A → C"),
            ("graph TD\n»A & B --> C\n»A --> D", "A", "C", 0, "graph TD\n»B --> C\n»A --> D", "Deleted edge A → C"),
            ("graph TD\n»A --> B & C", "A", "C", 0, "graph TD\n»A --> B\n»C", "Deleted edge A → C"),
            ("graph TD\n»A & B --> C & D", "B", "C", 0, "graph TD\n»A --> C & D\n»B --> D", "Deleted edge B → C"),
            ("graph TD\n»A & B --> C & D", "A", "D", 0, "graph TD\n»A --> C\n»B --> C & D", "Deleted edge A → D"),
            ("graph TD\n»X --> A & B --> C", "A", "C", 0, "graph TD\n»X --> A & B\n»B --> C", "Deleted edge A → C"),
            ("graph TD\n»A <--> B\n»A --> C\n»B --> C", "B", "A", 0, "graph TD\n»A --> C\n»B --> C", "Deleted edge A → B"),
            ("graph TD\n»A <--> B\n»A --> C\n»B --> C", "A", "B", 0, "graph TD\n»A --> C\n»B --> C", "Deleted edge A → B"),
            ("graph TD\n»A --> A\n»A --> B", "A", "A", 0, "graph TD\n»A --> B", "Deleted edge A → A"),
            ("graph TD\n»A --> B; B --> C", "B", "C", 0, "graph TD\n»A --> B\n»C", "Deleted edge B → C"),
            ("graph TD\n»A -->|yes| B -.-> C %% c", "A", "B", 0, "graph TD\n»B -.-> C\n»A %% c", "Deleted edge A → B"),
        }
        from host in Enum.GetValues<Host>()
        from indent in new[] { Spaces, Tab }
        select new object[] { c.Before, c.From, c.To, c.Occ, c.After, c.Summary, host, indent };

    [Theory]
    [MemberData(nameof(DeleteEdgeCases))]
    public void DeleteEdge_RewritesStatement(string before, string from, string to, int occurrence, string after, string summary, Host host, string indent)
    {
        var result = Check(before, after, (s, i, md) => MermaidCanvasEditService.DeleteEdge(s, i, from, to, occurrence, md), host, indent);
        Assert.Equal(summary, result.Summary);
        Assert.Equal(1, result.RemovedEdgeCount);
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public void DeleteEdge_RenumbersLinkStyle(Host host, string indent)
    {
        var result = Check(
            "graph TD\n»A --> B\n»A --> C\n»C --> B\n»linkStyle 1 stroke:red\n»linkStyle 0,2 stroke:blue",
            "graph TD\n»A --> B\n»C --> B\n»linkStyle 0,1 stroke:blue",
            (s, i, md) => MermaidCanvasEditService.DeleteEdge(s, i, "A", "C", 0, md), host, indent);
        Assert.Equal(new[] { MermaidCanvasEditService.LinkStyleRenumberedWarning }, result.Warnings);
    }

    [Fact]
    public void DeleteEdge_KeepsMermaidOrderForLaterLinkStyles()
    {
        // Remaining edges of "A & B --> C & D" keep their relative order, so later ordinals only shift by one
        var source = "graph TD\n    A & B --> C & D\n    D --> E\n    linkStyle 3,4 stroke:red";
        var result = MermaidCanvasEditService.DeleteEdge(source, 0, "B", "C", 0, false);
        Assert.True(result.Success, result.ErrorMessage);
        Assert.Equal("graph TD\n    A --> C & D\n    B --> D\n    D --> E\n    linkStyle 2,3 stroke:red", result.UpdatedSource);

        var lines = MarkdownFenceScanner.SplitLines(result.UpdatedSource);
        var model = FlowchartStatementParser.Parse(lines, MermaidElementLocator.EnumerateBlocks(result.UpdatedSource, false)[0])!;
        Assert.Equal("A>C,A>D,B>D,D>E", string.Join(",", model.Edges.Select(e => e.From + ">" + e.To)));
    }

    [Theory]
    [InlineData("A", "B", 1)]
    [InlineData("A", "B", -1)]
    [InlineData("B", "A", 0)]
    [InlineData("A", "Z", 0)]
    public void DeleteEdge_Missing_Fails(string from, string to, int occurrence)
    {
        Failure("graph TD\n    A --> B\n    B --> C", (s, i, md) => MermaidCanvasEditService.DeleteEdge(s, i, from, to, occurrence, md),
            "That edge no longer exists. Click it again.");
    }

    #endregion

    #region Edge map

    [Fact]
    public void SerializeEdgeMap_ListsFlowchartEdgesPerDiagram()
    {
        var text = "```mermaid\ngraph LR\na_b --> c\na_b --> c\n```\n\n```mermaid\nsequenceDiagram\nA->>B: hi\n```\n\n```mermaid\nflowchart TD\nX & Y --> Z\n```";
        var json = MermaidCanvasEditService.SerializeEdgeMap(text, isMarkdown: true);

        using var document = JsonDocument.Parse(json);
        var items = document.RootElement.EnumerateArray().ToList();
        Assert.Equal(4, items.Count);
        Assert.Equal(0, items[0].GetProperty("d").GetInt32());
        Assert.Equal("a_b", items[0].GetProperty("from").GetString());
        Assert.Equal("c", items[0].GetProperty("to").GetString());
        Assert.Equal(1, items[1].GetProperty("occ").GetInt32());
        Assert.Equal(1, items[1].GetProperty("ord").GetInt32());
        Assert.Equal(4, items[1].GetProperty("line").GetInt32());
        Assert.Equal(2, items[2].GetProperty("d").GetInt32());
        Assert.Equal(("X", "Z", 0), (items[2].GetProperty("from").GetString(), items[2].GetProperty("to").GetString(), items[2].GetProperty("ord").GetInt32()));
        Assert.Equal(1, items[3].GetProperty("ord").GetInt32());
        Assert.Equal(new[] { "d", "from", "to", "occ", "ord", "line" }, items[0].EnumerateObject().Select(p => p.Name));
    }

    [Fact]
    public void SerializeEdgeMap_EmptyAndNonFlowchart()
    {
        Assert.Equal("[]", MermaidCanvasEditService.SerializeEdgeMap(null, false));
        Assert.Equal("[]", MermaidCanvasEditService.SerializeEdgeMap("sequenceDiagram\nA->>B: x", false));
    }
    #endregion
}
