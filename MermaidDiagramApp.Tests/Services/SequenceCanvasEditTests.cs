using MermaidDiagramApp.Services;

namespace MermaidDiagramApp.Tests.Services;

/// <summary>
/// Shared fixtures and assertions for the v1.7 extended canvas tests: hosts the diagram as a
/// <c>.mmd</c> file or as the second fence of a Markdown document (LF or CRLF), and checks every
/// success against the single-<see cref="SourceEdit"/> invariant.
/// </summary>
public static class ExtendedCanvasAssert
{
    public enum Host { Mmd, Markdown, MmdCrlf, MarkdownCrlf }

    public const string Spaces = "    ";
    public const string Tab = "\t";

    public static bool IsMarkdown(Host host) => host is Host.Markdown or Host.MarkdownCrlf;

    public static int Index(Host host) => IsMarkdown(host) ? 1 : 0;

    /// <summary>Hosts <paramref name="diagram"/> (» = one indent) as a .mmd file or as the second fence of a Markdown document after a flowchart.</summary>
    public static string Wrap(string diagram, Host host, string indent = Spaces)
    {
        diagram = diagram.Replace("»", indent);
        var text = IsMarkdown(host)
            ? "# Doc\n\n```mermaid\ngraph LR\n  X --> Y\n```\n\nText between\n\n```mermaid\n" + diagram + "\n```\n\nTail text\n"
            : diagram;
        return host is Host.MmdCrlf or Host.MarkdownCrlf ? text.Replace("\n", "\r\n") : text;
    }

    public static IEnumerable<object[]> Hosts() =>
        from host in Enum.GetValues<Host>()
        from indent in new[] { Spaces, Tab }
        select new object[] { host, indent };

    public delegate CanvasEditResult Operation(string source, int diagramIndex, bool isMarkdown);

    /// <summary>Checks the single-edit invariant: Apply(source, edit) == UpdatedSource, MatchesExpected on the input, and the replacement round-trip.</summary>
    public static void AssertSingleEdit(string source, CanvasEditResult result)
    {
        Assert.True(result.Success, result.ErrorMessage);
        var edit = Assert.IsType<SourceEdit>(result.Edit);
        Assert.True(MermaidSourceEditService.MatchesExpected(source, edit));
        Assert.Equal(result.UpdatedSource, MermaidSourceEditService.Apply(source, edit));
        Assert.Equal(edit.RemoveLineCount, edit.ExpectedOldLines.Count);
        Assert.True(result.ModifiedLine >= 1);
        Assert.False(string.IsNullOrEmpty(result.Summary));

        var lines = MarkdownFenceScanner.SplitLines(source);
        var (start, length, text) = edit.GetReplacement(lines);
        var applied = string.Join("\n", lines).Remove(start, length).Insert(start, text);
        Assert.Equal(result.UpdatedSource.Replace("\r\n", "\n"), applied);

        if (source.Contains("\r\n"))
        {
            Assert.DoesNotContain("\n", result.UpdatedSource.Replace("\r\n", string.Empty));
        }
    }

    /// <summary>Runs <paramref name="operation"/> on <paramref name="before"/> and checks the whole document.</summary>
    public static CanvasEditResult Check(string before, string expected, Operation operation, Host host = Host.Mmd, string indent = Spaces)
    {
        var source = Wrap(before, host, indent);
        var result = operation(source, Index(host), IsMarkdown(host));
        Assert.True(result.Success, result.ErrorMessage);
        Assert.Null(result.ErrorMessage);
        Assert.Equal(Wrap(expected, host, indent), result.UpdatedSource);
        AssertSingleEdit(source, result);
        return result;
    }

    /// <summary>Expects a failure with <paramref name="error"/> and the input text unchanged.</summary>
    public static CanvasEditResult Failure(string before, Operation operation, string error, Host host = Host.Mmd)
    {
        var source = Wrap(before, host);
        var result = operation(source, Index(host), IsMarkdown(host));
        AssertFailed(source, result, error);
        return result;
    }

    public static void AssertFailed(string? source, CanvasEditResult result, string error)
    {
        Assert.False(result.Success);
        Assert.Equal(error, result.ErrorMessage);
        Assert.Equal(source ?? string.Empty, result.UpdatedSource);
        Assert.Null(result.Edit);
        Assert.Equal(0, result.ModifiedLine);
    }

    /// <summary>The block at <paramref name="index"/> of <paramref name="text"/> with the document lines.</summary>
    public static (string[] Lines, DiagramBlock Block) BlockOf(string text, bool isMarkdown, int index)
    {
        var lines = MarkdownFenceScanner.SplitLines(text);
        return (lines, MermaidElementLocator.EnumerateBlocks(text, isMarkdown)[index]);
    }
}

/// <summary>Canvas Edit for sequence diagrams: participants, messages, labels and cascading deletes (§3.3.2).</summary>
public class SequenceCanvasEditTests
{
    private const string Diagram =
        "sequenceDiagram\n" +
        "»participant Alice\n" +
        "»actor Bob as B\n" +
        "»Alice->>Bob: Hello\n" +
        "»loop Every minute\n" +
        "»»Bob-->>Alice: Ping\n" +
        "»end";

    private static ExtendedCanvasAssert.Operation Op(Func<string, int, bool, CanvasEditResult> f) => (s, d, m) => f(s, d, m);

    #region AddParticipant

    [Theory]
    [MemberData(nameof(ExtendedCanvasAssert.Hosts), MemberType = typeof(ExtendedCanvasAssert))]
    public void AddParticipant_InsertsAfterLastTopLevelDeclaration(ExtendedCanvasAssert.Host host, string indent)
    {
        var result = ExtendedCanvasAssert.Check(Diagram,
            "sequenceDiagram\n»participant Alice\n»actor Bob as B\n»participant Carol\n»Alice->>Bob: Hello\n»loop Every minute\n»»Bob-->>Alice: Ping\n»end",
            Op((s, d, m) => MermaidExtendedCanvasEditService.AddParticipant(s, d, "Carol", isMarkdown: m)), host, indent);
        Assert.Equal("Carol", result.NodeId);
        Assert.Equal((ExtendedCanvasAssert.IsMarkdown(host) ? 10 : 0) + 4, result.ModifiedLine);
        Assert.Equal("Added participant Carol", result.Summary);
    }

    [Theory]
    [MemberData(nameof(ExtendedCanvasAssert.Hosts), MemberType = typeof(ExtendedCanvasAssert))]
    public void AddParticipant_ActorWithEscapedAlias(ExtendedCanvasAssert.Host host, string indent)
    {
        ExtendedCanvasAssert.Check(Diagram,
            "sequenceDiagram\n»participant Alice\n»actor Bob as B\n»actor Dan as A#59;B #35;1<br/>two\n»Alice->>Bob: Hello\n»loop Every minute\n»»Bob-->>Alice: Ping\n»end",
            Op((s, d, m) => MermaidExtendedCanvasEditService.AddParticipant(s, d, "Dan", " A;B #1\ntwo ", SequenceParticipantKind.Actor, m)), host, indent);
    }

    [Fact]
    public void AddParticipant_NoDeclarations_InsertsAfterHeaderDirectives()
    {
        ExtendedCanvasAssert.Check(
            "sequenceDiagram\n»title Login\n»autonumber\n»A->>B: hi",
            "sequenceDiagram\n»title Login\n»autonumber\n»participant C\n»A->>B: hi",
            Op((s, d, m) => MermaidExtendedCanvasEditService.AddParticipant(s, d, "C", isMarkdown: m)));
    }

    [Fact]
    public void AddParticipant_NoDeclarationsOrDirectives_InsertsAfterHeader()
    {
        ExtendedCanvasAssert.Check(
            "sequenceDiagram\n»A->>B: hi",
            "sequenceDiagram\n»participant C as Carol\n»A->>B: hi",
            Op((s, d, m) => MermaidExtendedCanvasEditService.AddParticipant(s, d, "C", "Carol", isMarkdown: m)));
    }

    [Fact]
    public void AddParticipant_DeclarationsOnlyInsideBox_InsertsAfterHeader()
    {
        ExtendedCanvasAssert.Check(
            "sequenceDiagram\n»box Aqua Team\n»»participant A\n»end\n»A->>A: think",
            "sequenceDiagram\n»participant C\n»box Aqua Team\n»»participant A\n»end\n»A->>A: think",
            Op((s, d, m) => MermaidExtendedCanvasEditService.AddParticipant(s, d, "C", isMarkdown: m)));
    }

    [Fact]
    public void AddParticipant_SkipsCreateDeclarations()
    {
        ExtendedCanvasAssert.Check(
            "sequenceDiagram\n»participant A\n»A->>A: start\n»create participant B\n»A->>B: make",
            "sequenceDiagram\n»participant A\n»participant C\n»A->>A: start\n»create participant B\n»A->>B: make",
            Op((s, d, m) => MermaidExtendedCanvasEditService.AddParticipant(s, d, "C", isMarkdown: m)));
    }

    [Fact]
    public void AddParticipant_EmptyBody_InsertsAfterHeaderWithDefaultIndent()
    {
        ExtendedCanvasAssert.Check("sequenceDiagram", "sequenceDiagram\n    participant A",
            Op((s, d, m) => MermaidExtendedCanvasEditService.AddParticipant(s, d, "A", isMarkdown: m)));
    }

    [Theory]
    [InlineData("Alice")]
    [InlineData("Bob")]
    public void AddParticipant_DuplicateDeclared_Fails(string id)
    {
        ExtendedCanvasAssert.Failure(Diagram, Op((s, d, m) => MermaidExtendedCanvasEditService.AddParticipant(s, d, id, isMarkdown: m)),
            $"Participant '{id}' already exists");
    }

    [Fact]
    public void AddParticipant_DuplicateImplicit_Fails()
    {
        ExtendedCanvasAssert.Failure("sequenceDiagram\n»A->>B: hi", Op((s, d, m) => MermaidExtendedCanvasEditService.AddParticipant(s, d, "B", isMarkdown: m)),
            "Participant 'B' already exists", ExtendedCanvasAssert.Host.Markdown);
    }

    [Fact]
    public void AddParticipant_IsCaseSensitive()
    {
        var result = MermaidExtendedCanvasEditService.AddParticipant(ExtendedCanvasAssert.Wrap(Diagram, ExtendedCanvasAssert.Host.Mmd), 0, "alice");
        Assert.True(result.Success, result.ErrorMessage);
    }

    [Theory]
    [InlineData("end")]
    [InlineData("loop")]
    [InlineData("note")]
    [InlineData("NOTE")]
    [InlineData("autonumber")]
    [InlineData("title")]
    [InlineData("box")]
    [InlineData("participant")]
    [InlineData("destroy")]
    public void AddParticipant_ReservedId_Fails(string id)
    {
        ExtendedCanvasAssert.Failure(Diagram, Op((s, d, m) => MermaidExtendedCanvasEditService.AddParticipant(s, d, id, isMarkdown: m)),
            $"'{id}' is a reserved word in Mermaid");
    }

    [Theory]
    [InlineData("")]
    [InlineData("1abc")]
    [InlineData("a-b")]
    [InlineData("a b")]
    [InlineData("a;b")]
    public void AddParticipant_InvalidId_Fails(string id)
    {
        ExtendedCanvasAssert.Failure(Diagram, Op((s, d, m) => MermaidExtendedCanvasEditService.AddParticipant(s, d, id, isMarkdown: m)),
            "Use letters, digits and _ (start with a letter)");
    }

    [Fact]
    public void AddParticipant_TooLongIdOrAlias_Fails()
    {
        ExtendedCanvasAssert.Failure(Diagram, Op((s, d, m) => MermaidExtendedCanvasEditService.AddParticipant(s, d, new string('a', 65), isMarkdown: m)),
            "Participant IDs are limited to 64 characters");
        ExtendedCanvasAssert.Failure(Diagram, Op((s, d, m) => MermaidExtendedCanvasEditService.AddParticipant(s, d, "Zed", new string('a', 201), isMarkdown: m)),
            "Aliases are limited to 200 characters");
    }

    [Fact]
    public void AddParticipant_OutputReparses()
    {
        var source = ExtendedCanvasAssert.Wrap(Diagram, ExtendedCanvasAssert.Host.Markdown);
        var result = MermaidExtendedCanvasEditService.AddParticipant(source, 1, "Carol", "C", SequenceParticipantKind.Actor);
        var (lines, block) = ExtendedCanvasAssert.BlockOf(result.UpdatedSource, true, 1);
        var model = SequenceStatementParser.Parse(lines, block)!;
        var declaration = Assert.Single(model.Declarations, d => d.Id == "Carol");
        Assert.Equal(SequenceParticipantKind.Actor, declaration.Kind);
        Assert.Equal("C", declaration.Alias);
        Assert.Equal(result.ModifiedLine, declaration.Line);
    }

    #endregion

    #region AddSequenceMessage

    [Theory]
    [MemberData(nameof(ExtendedCanvasAssert.Hosts), MemberType = typeof(ExtendedCanvasAssert))]
    public void AddMessage_AppendsAtTopLevelAfterClosedBlock(ExtendedCanvasAssert.Host host, string indent)
    {
        var result = ExtendedCanvasAssert.Check(Diagram, Diagram + "\n»Alice->>Bob: Hi there",
            Op((s, d, m) => MermaidExtendedCanvasEditService.AddSequenceMessage(s, d, "Alice", "Bob", "->>", " Hi there ", m)), host, indent);
        Assert.Equal((ExtendedCanvasAssert.IsMarkdown(host) ? 10 : 0) + 8, result.ModifiedLine);
    }

    [Theory]
    [InlineData("->>")]
    [InlineData("-->>")]
    [InlineData("->")]
    [InlineData("-->")]
    [InlineData("-x")]
    [InlineData("--x")]
    public void AddMessage_EveryWhitelistedArrow(string arrow)
    {
        ExtendedCanvasAssert.Check(Diagram, Diagram + "\n»Bob" + arrow + "Alice: ok",
            Op((s, d, m) => MermaidExtendedCanvasEditService.AddSequenceMessage(s, d, "Bob", "Alice", arrow, "ok", m)));
    }

    [Theory]
    [InlineData("=>")]
    [InlineData("<<->>")]
    [InlineData("-)")]
    [InlineData("")]
    [InlineData(null)]
    public void AddMessage_ArrowNotWhitelisted_Fails(string? arrow)
    {
        ExtendedCanvasAssert.Failure(Diagram, Op((s, d, m) => MermaidExtendedCanvasEditService.AddSequenceMessage(s, d, "Alice", "Bob", arrow!, "x", m)),
            "Pick an arrow style");
    }

    [Fact]
    public void AddMessage_UnknownParticipant_Fails()
    {
        ExtendedCanvasAssert.Failure(Diagram, Op((s, d, m) => MermaidExtendedCanvasEditService.AddSequenceMessage(s, d, "Alice", "Zed", "->>", "x", m)),
            "Unknown participant 'Zed'");
        ExtendedCanvasAssert.Failure(Diagram, Op((s, d, m) => MermaidExtendedCanvasEditService.AddSequenceMessage(s, d, "alice", "Bob", "->>", "x", m)),
            "Unknown participant 'alice'");
    }

    [Fact]
    public void AddMessage_ImplicitEndpointsAndSelfMessage()
    {
        ExtendedCanvasAssert.Check("sequenceDiagram\n»A->>B: hi", "sequenceDiagram\n»A->>B: hi\n»B->>B: think",
            Op((s, d, m) => MermaidExtendedCanvasEditService.AddSequenceMessage(s, d, "B", "B", "->>", "think", m)));
    }

    [Fact]
    public void AddMessage_EmptyLabel_WritesColonAndSpace()
    {
        ExtendedCanvasAssert.Check(Diagram, Diagram + "\n»Alice-->Bob: ",
            Op((s, d, m) => MermaidExtendedCanvasEditService.AddSequenceMessage(s, d, "Alice", "Bob", "-->", null, m)));
    }

    [Fact]
    public void AddMessage_LabelIsEscaped()
    {
        ExtendedCanvasAssert.Check(Diagram, Diagram + "\n»Alice->>Bob: a#59; b #35;2<br/>c<br/>d",
            Op((s, d, m) => MermaidExtendedCanvasEditService.AddSequenceMessage(s, d, "Alice", "Bob", "->>", "a; b #2\r\nc\nd", m)));
    }

    [Fact]
    public void AddMessage_LabelTooLong_Fails()
    {
        ExtendedCanvasAssert.Failure(Diagram, Op((s, d, m) => MermaidExtendedCanvasEditService.AddSequenceMessage(s, d, "Alice", "Bob", "->>", new string('x', 501), m)),
            "Labels are limited to 500 characters");
    }

    [Fact]
    public void AddMessage_UnclosedBlock_Fails()
    {
        ExtendedCanvasAssert.Failure("sequenceDiagram\n»A->>B: hi\n»alt ok\n»»B->>A: yes", Op((s, d, m) => MermaidExtendedCanvasEditService.AddSequenceMessage(s, d, "A", "B", "->>", "x", m)),
            "Close the open 'alt' block first");
    }

    [Fact]
    public void AddMessage_SkipsTrailingBlankLinesInMarkdownFence()
    {
        var source = "```mermaid\nsequenceDiagram\n    A->>B: hi\n\n```\n";
        var result = MermaidExtendedCanvasEditService.AddSequenceMessage(source, 0, "B", "A", "-->>", "back");
        Assert.Equal("```mermaid\nsequenceDiagram\n    A->>B: hi\n    B-->>A: back\n\n```\n", result.UpdatedSource);
        ExtendedCanvasAssert.AssertSingleEdit(source, result);
    }

    [Fact]
    public void AddMessage_OutputReparses()
    {
        var source = ExtendedCanvasAssert.Wrap(Diagram, ExtendedCanvasAssert.Host.MarkdownCrlf);
        var result = MermaidExtendedCanvasEditService.AddSequenceMessage(source, 1, "Bob", "Alice", "--x", "bye");
        var (lines, block) = ExtendedCanvasAssert.BlockOf(result.UpdatedSource, true, 1);
        var model = SequenceStatementParser.Parse(lines, block)!;
        Assert.Equal(3, model.Messages.Count);
        var message = model.Messages[2];
        Assert.Equal(("Bob", "Alice", "--x", "bye", 0), (message.From, message.To, message.Arrow, message.Label, message.Depth));
    }

    #endregion

    #region EditSequenceMessageLabel

    [Theory]
    [MemberData(nameof(ExtendedCanvasAssert.Hosts), MemberType = typeof(ExtendedCanvasAssert))]
    public void EditLabel_ReplacesTextAfterColon(ExtendedCanvasAssert.Host host, string indent)
    {
        ExtendedCanvasAssert.Check(Diagram, Diagram.Replace("Bob-->>Alice: Ping", "Bob-->>Alice: Pong #35;1"),
            Op((s, d, m) => MermaidExtendedCanvasEditService.EditSequenceMessageLabel(s, d, 1, "Pong #1", m)), host, indent);
    }

    [Fact]
    public void EditLabel_KeepsActivationMarkers()
    {
        ExtendedCanvasAssert.Check("sequenceDiagram\n»A->>+B:old\n»B-->>-A: done", "sequenceDiagram\n»A->>+B: new\n»B-->>-A: done",
            Op((s, d, m) => MermaidExtendedCanvasEditService.EditSequenceMessageLabel(s, d, 0, "new", m)));
        ExtendedCanvasAssert.Check("sequenceDiagram\n»A->>+B:old\n»B-->>-A: done", "sequenceDiagram\n»A->>+B:old\n»B-->>-A: ",
            Op((s, d, m) => MermaidExtendedCanvasEditService.EditSequenceMessageLabel(s, d, 1, "", m)));
    }

    [Fact]
    public void EditLabel_KeepsColonsInsideNewLabel()
    {
        ExtendedCanvasAssert.Check("sequenceDiagram\n»A->>B: a: b", "sequenceDiagram\n»A->>B: time: 10:00",
            Op((s, d, m) => MermaidExtendedCanvasEditService.EditSequenceMessageLabel(s, d, 0, "time: 10:00", m)));
    }

    [Fact]
    public void EditLabel_MessageIndexIgnoresNotesAndActivations()
    {
        const string before = "sequenceDiagram\n»autonumber\n»Note over A: n\n»activate A\n»A->>B: one\n»%% A->>B: comment\n»par first\n»»A->>C: two\n»and second\n»»A->>D: three\n»end";
        ExtendedCanvasAssert.Check(before, before.Replace("A->>D: three", "A->>D: 3"),
            Op((s, d, m) => MermaidExtendedCanvasEditService.EditSequenceMessageLabel(s, d, 2, "3", m)));
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(2)]
    [InlineData(100)]
    public void EditLabel_IndexOutOfRange_IsStale(int index)
    {
        ExtendedCanvasAssert.Failure(Diagram, Op((s, d, m) => MermaidExtendedCanvasEditService.EditSequenceMessageLabel(s, d, index, "x", m)),
            MermaidCanvasEditService.StaleDiagramMessage);
    }

    #endregion

    #region DeleteParticipant / DeleteSequenceMessage

    [Theory]
    [MemberData(nameof(ExtendedCanvasAssert.Hosts), MemberType = typeof(ExtendedCanvasAssert))]
    public void DeleteParticipant_RemovesDeclarationAndMessages_WarnsEmptyBlock(ExtendedCanvasAssert.Host host, string indent)
    {
        var result = ExtendedCanvasAssert.Check(Diagram, "sequenceDiagram\n»participant Alice\n»loop Every minute\n»end",
            Op((s, d, m) => MermaidExtendedCanvasEditService.DeleteParticipant(s, d, "Bob", m)), host, indent);
        Assert.Equal(2, result.RemovedEdgeCount);
        Assert.Equal("Deleted Bob and 2 messages", result.Summary);
        Assert.Equal(new[] { "An empty 'loop' block remains" }, result.Warnings);
        var edit = result.Edit!;
        Assert.Equal(4, edit.RemoveLineCount);
        Assert.Equal(new[] { indent + "loop Every minute" }, edit.NewLines);
    }

    [Fact]
    public void DeleteParticipant_CascadesToNotesActivationsDestroyAndLinks()
    {
        const string before =
            "sequenceDiagram\n" +
            "»participant A\n" +
            "»create participant B\n" +
            "»A->>B: make\n" +
            "»activate B\n" +
            "»Note right of B: hi\n" +
            "»Note over A,B: both\n" +
            "»Note left of A: only A\n" +
            "»B-->>A: done\n" +
            "»deactivate B\n" +
            "»destroy B\n" +
            "»links B: {\"Docs\": \"https://example.com\"}\n" +
            "»A->>A: self";
        var result = ExtendedCanvasAssert.Check(before, "sequenceDiagram\n»participant A\n»Note left of A: only A\n»A->>A: self",
            Op((s, d, m) => MermaidExtendedCanvasEditService.DeleteParticipant(s, d, "B", m)));
        Assert.Equal(2, result.RemovedEdgeCount);
        Assert.Empty(result.Warnings);
        Assert.Equal(3, result.ModifiedLine);
    }

    [Fact]
    public void DeleteParticipant_Implicit_RemovesItsMessages()
    {
        var result = ExtendedCanvasAssert.Check("sequenceDiagram\n»A->>B: hi\n»A->>C: yo\n»C->>B: x", "sequenceDiagram\n»A->>B: hi",
            Op((s, d, m) => MermaidExtendedCanvasEditService.DeleteParticipant(s, d, "C", m)));
        Assert.Equal("Deleted C and 2 messages", result.Summary);
    }

    [Fact]
    public void DeleteParticipant_WithoutMessages_SummaryHasNoCount()
    {
        var result = ExtendedCanvasAssert.Check("sequenceDiagram\n»participant A\n»participant Z\n»A->>A: hi", "sequenceDiagram\n»participant A\n»A->>A: hi",
            Op((s, d, m) => MermaidExtendedCanvasEditService.DeleteParticipant(s, d, "Z", m)));
        Assert.Equal("Deleted Z", result.Summary);
        Assert.Equal(0, result.RemovedEdgeCount);
    }

    [Fact]
    public void DeleteParticipant_KeepsNonEmptyBlocksAndWarnsOnlyForEmptied()
    {
        const string before = "sequenceDiagram\n»alt yes\n»»A->>B: y\n»else no\n»»A->>C: n\n»end\n»opt maybe\n»»B->>A: m\n»end";
        var result = ExtendedCanvasAssert.Check(before, "sequenceDiagram\n»alt yes\n»else no\n»»A->>C: n\n»end\n»opt maybe\n»end",
            Op((s, d, m) => MermaidExtendedCanvasEditService.DeleteParticipant(s, d, "B", m)));
        Assert.Equal(new[] { "An empty 'opt' block remains" }, result.Warnings);
    }

    [Fact]
    public void DeleteParticipant_Unknown_Fails()
    {
        ExtendedCanvasAssert.Failure(Diagram, Op((s, d, m) => MermaidExtendedCanvasEditService.DeleteParticipant(s, d, "Zed", m)), "Participant 'Zed' not found");
        ExtendedCanvasAssert.Failure(Diagram, Op((s, d, m) => MermaidExtendedCanvasEditService.DeleteParticipant(s, d, "bob", m)), "Participant 'bob' not found");
    }

    [Theory]
    [MemberData(nameof(ExtendedCanvasAssert.Hosts), MemberType = typeof(ExtendedCanvasAssert))]
    public void DeleteMessage_RemovesExactlyThatLine(ExtendedCanvasAssert.Host host, string indent)
    {
        var result = ExtendedCanvasAssert.Check(Diagram, Diagram.Replace("»Alice->>Bob: Hello\n", string.Empty),
            Op((s, d, m) => MermaidExtendedCanvasEditService.DeleteSequenceMessage(s, d, 0, m)), host, indent);
        Assert.Equal(1, result.RemovedEdgeCount);
        Assert.Empty(result.Edit!.NewLines);
        Assert.Empty(result.Warnings);
    }

    [Fact]
    public void DeleteMessage_LastInBlock_Warns()
    {
        var result = ExtendedCanvasAssert.Check(Diagram, Diagram.Replace("»»Bob-->>Alice: Ping\n", string.Empty),
            Op((s, d, m) => MermaidExtendedCanvasEditService.DeleteSequenceMessage(s, d, 1, m)));
        Assert.Equal(new[] { "An empty 'loop' block remains" }, result.Warnings);
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(2)]
    public void DeleteMessage_IndexOutOfRange_IsStale(int index)
    {
        ExtendedCanvasAssert.Failure(Diagram, Op((s, d, m) => MermaidExtendedCanvasEditService.DeleteSequenceMessage(s, d, index, m)),
            MermaidCanvasEditService.StaleDiagramMessage, ExtendedCanvasAssert.Host.MarkdownCrlf);
    }

    #endregion

    #region Diagram selection

    [Fact]
    public void WrongFamily_Fails_WithOneBasedDiagramNumber()
    {
        var source = ExtendedCanvasAssert.Wrap(Diagram, ExtendedCanvasAssert.Host.Markdown);
        var result = MermaidExtendedCanvasEditService.AddParticipant(source, 0, "Carol");
        ExtendedCanvasAssert.AssertFailed(source, result, "Diagram 1 is a flowchart diagram");

        const string er = "erDiagram\n    A ||--o{ B : has";
        ExtendedCanvasAssert.AssertFailed(er, MermaidExtendedCanvasEditService.AddSequenceMessage(er, 0, "A", "B", "->>", "x"), "Diagram 1 is an er diagram");
        ExtendedCanvasAssert.AssertFailed(er, MermaidExtendedCanvasEditService.DeleteSequenceMessage(er, 0, 0), "Diagram 1 is an er diagram");
    }

    [Fact]
    public void UnknownDiagramType_FailsWithUnsupportedMessage()
    {
        const string text = "notADiagram\n  A->>B: x";
        ExtendedCanvasAssert.AssertFailed(text, MermaidExtendedCanvasEditService.AddParticipant(text, 0, "C"), MermaidExtendedCanvasEditService.UnsupportedDiagramMessage);
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(2)]
    [InlineData(int.MaxValue)]
    public void BadDiagramIndex_IsStale(int index)
    {
        var source = ExtendedCanvasAssert.Wrap(Diagram, ExtendedCanvasAssert.Host.Markdown);
        ExtendedCanvasAssert.AssertFailed(source, MermaidExtendedCanvasEditService.DeleteParticipant(source, index, "Bob"), MermaidCanvasEditService.StaleDiagramMessage);
    }

    [Fact]
    public void NullOrEmptySource_FailsWithoutThrowing()
    {
        ExtendedCanvasAssert.AssertFailed(null, MermaidExtendedCanvasEditService.AddParticipant(null, 0, "A"), MermaidCanvasEditService.StaleDiagramMessage);
        ExtendedCanvasAssert.AssertFailed("", MermaidExtendedCanvasEditService.EditSequenceMessageLabel("", 0, 0, "x"), MermaidCanvasEditService.StaleDiagramMessage);
        ExtendedCanvasAssert.AssertFailed(Diagram, MermaidExtendedCanvasEditService.AddParticipant(Diagram, 0, null!), "Use letters, digits and _ (start with a letter)");
        ExtendedCanvasAssert.AssertFailed(Diagram, MermaidExtendedCanvasEditService.DeleteParticipant(Diagram, 0, null!), "Participant '' not found");
    }

    [Fact]
    public void IsMarkdownNull_AutoDetects()
    {
        var md = ExtendedCanvasAssert.Wrap(Diagram, ExtendedCanvasAssert.Host.Markdown);
        Assert.True(MermaidExtendedCanvasEditService.AddParticipant(md, 1, "Carol").Success);
        var mmd = ExtendedCanvasAssert.Wrap(Diagram, ExtendedCanvasAssert.Host.Mmd);
        Assert.True(MermaidExtendedCanvasEditService.AddParticipant(mmd, 0, "Carol").Success);
    }

    [Fact]
    public void SequenceArrows_AreTheSixCanvasArrows()
    {
        Assert.Equal(new[] { "->>", "-->>", "->", "-->", "-x", "--x" }, MermaidExtendedCanvasEditService.SequenceArrows);
        Assert.Equal("Canvas editing supports flowchart, sequence, ER and class diagrams", MermaidExtendedCanvasEditService.UnsupportedDiagramMessage);
    }

    [Theory]
    [InlineData("a;b", "a#59;b")]
    [InlineData("#", "#35;")]
    [InlineData("#59;", "#35;59#59;")]
    [InlineData("x\r\ny\rz", "x<br/>y<br/>z")]
    [InlineData("plain", "plain")]
    public void EscapeSequenceText_ReplacesSpecialCharacters(string input, string expected)
    {
        Assert.Equal(expected, MermaidExtendedCanvasEditService.EscapeSequenceText(input));
    }

    #endregion
}
