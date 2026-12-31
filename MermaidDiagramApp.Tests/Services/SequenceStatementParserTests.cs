using MermaidDiagramApp.Services;

namespace MermaidDiagramApp.Tests.Services;

/// <summary><see cref="SequenceStatementParser"/>: declarations, messages, notes, blocks and implicit participants.</summary>
public class SequenceStatementParserTests
{
    private static SequenceModel Parse(string text, bool isMarkdown = false, int index = 0)
    {
        var (lines, block) = ExtendedCanvasAssert.BlockOf(text, isMarkdown, index);
        return SequenceStatementParser.Parse(lines, block)!;
    }

    [Fact]
    public void NonSequenceBlock_ReturnsNull()
    {
        var (lines, block) = ExtendedCanvasAssert.BlockOf("graph TD\n  A --> B", false, 0);
        Assert.Null(SequenceStatementParser.Parse(lines, block));
    }

    [Theory]
    [InlineData("participant Alice", "Alice", null, SequenceParticipantKind.Participant, false)]
    [InlineData("actor Bob as Robert B.", "Bob", "Robert B.", SequenceParticipantKind.Actor, false)]
    [InlineData("create participant C", "C", null, SequenceParticipantKind.Participant, true)]
    [InlineData("participant API@{ \"type\": \"boundary\" } as Gateway", "API", "Gateway", SequenceParticipantKind.Participant, false)]
    [InlineData("participant Svc as   spaced   ", "Svc", "spaced", SequenceParticipantKind.Participant, false)]
    public void Declarations(string line, string id, string? alias, SequenceParticipantKind kind, bool isCreate)
    {
        var declaration = Assert.Single(Parse("sequenceDiagram\n    " + line).Declarations);
        Assert.Equal((id, alias, kind, 2, isCreate), (declaration.Id, declaration.Alias, declaration.Kind, declaration.Line, declaration.IsCreate));
    }

    [Theory]
    [InlineData("A->>B: hi", "A", "B", "->>", null, "hi")]
    [InlineData("A-->>B: hi", "A", "B", "-->>", null, "hi")]
    [InlineData("A->B:hi", "A", "B", "->", null, "hi")]
    [InlineData("A-->B: hi", "A", "B", "-->", null, "hi")]
    [InlineData("A-xB: lost", "A", "B", "-x", null, "lost")]
    [InlineData("A--xB: lost", "A", "B", "--x", null, "lost")]
    [InlineData("A-)B: async", "A", "B", "-)", null, "async")]
    [InlineData("A--)B: async", "A", "B", "--)", null, "async")]
    [InlineData("A<<->>B: both", "A", "B", "<<->>", null, "both")]
    [InlineData("A <<-->> B : both", "A", "B", "<<-->>", null, "both")]
    [InlineData("A->>+B: go", "A", "B", "->>", "+", "go")]
    [InlineData("B-->>-A: done", "B", "A", "-->>", "-", "done")]
    [InlineData("A->>A: ", "A", "A", "->>", null, "")]
    [InlineData("A->>B: a: b", "A", "B", "->>", null, "a: b")]
    public void Messages(string line, string from, string to, string arrow, string? activation, string label)
    {
        var message = Assert.Single(Parse("sequenceDiagram\n    " + line).Messages);
        Assert.Equal((0, from, to, arrow, activation, label, 2), (message.Index, message.From, message.To, message.Arrow, message.Activation, message.Label, message.Line));
        Assert.Equal(':', ("    " + line)[message.ColonIndex]);
    }

    [Fact]
    public void MessageIndex_IsDocumentOrderAcrossBlocks()
    {
        var model = Parse("sequenceDiagram\n  A->>B: 0\n  loop x\n    B->>A: 1\n    alt y\n      A->>B: 2\n    else z\n      A->>C: 3\n    end\n  end\n  rect rgb(0,0,0)\n    C->>A: 4\n  end");
        Assert.Equal(new[] { "0", "1", "2", "3", "4" }, model.Messages.Select(m => m.Label));
        Assert.Equal(new[] { 0, 1, 2, 2, 1 }, model.Messages.Select(m => m.Depth));
        Assert.Equal(Enumerable.Range(0, 5), model.Messages.Select(m => m.Index));
    }

    [Fact]
    public void NotesActivationsAutonumberAndComments_AreNotMessages()
    {
        var model = Parse("sequenceDiagram\n  autonumber\n  %% A->>B: commented\n  Note over A,B: A->>B: in note\n  activate A\n  deactivate A\n  A->>B: real");
        Assert.Equal("real", Assert.Single(model.Messages).Label);
    }

    [Theory]
    [InlineData("Note left of A: x", "left of", new[] { "A" })]
    [InlineData("note right of B : y", "right of", new[] { "B" })]
    [InlineData("Note over A,B: z", "over", new[] { "A", "B" })]
    [InlineData("NOTE OVER A , C: z", "over", new[] { "A", "C" })]
    public void Notes(string line, string placement, string[] participants)
    {
        var note = Assert.Single(Parse("sequenceDiagram\n  " + line).Notes);
        Assert.Equal(placement, note.Placement);
        Assert.Equal(participants, note.Participants);
    }

    [Fact]
    public void ImplicitParticipants_InFirstSeenOrder()
    {
        var model = Parse("sequenceDiagram\n  C->>A: x\n  participant B\n  A->>B: y");
        Assert.Equal(new[] { "C", "A", "B" }, model.ParticipantIds);
        Assert.True(model.IsImplicit("C"));
        Assert.False(model.IsImplicit("B"));
        Assert.True(model.HasParticipant("A"));
        Assert.False(model.HasParticipant("a"));
    }

    [Fact]
    public void Box_DeclarationsCountAtDepthOne()
    {
        var model = Parse("sequenceDiagram\n  box Aqua Team\n    participant A\n    actor B\n  end\n  participant C");
        Assert.Equal(new[] { 1, 1, 0 }, model.Declarations.Select(d => d.Depth));
        var box = Assert.Single(model.Blocks);
        Assert.Equal(("box", 2, 5), (box.Keyword, box.StartLine, box.EndLine));
    }

    [Fact]
    public void Blocks_NestedSpansAndKinds()
    {
        var model = Parse("sequenceDiagram\n  critical c\n    par p\n      A->>B: x\n    and q\n      A->>C: y\n    end\n  option o\n    B->>A: z\n  end\n  break b\n    A->>A: w\n  end\n  opt o\n  end");
        Assert.Equal(new[] { "critical", "par", "break", "opt" }, model.Blocks.Select(b => b.Keyword));
        Assert.Equal(new[] { (2, 10), (3, 7), (11, 13), (14, 15) }, model.Blocks.Select(b => (b.StartLine, b.EndLine)));
        Assert.Equal(SequenceLineKind.BlockContinuation, model.GetLine(5)!.Kind);
        Assert.Equal(SequenceLineKind.BlockContinuation, model.GetLine(8)!.Kind);
        Assert.Equal(0, model.OpenDepth);
    }

    [Fact]
    public void UnclosedBlock_HasEndLineZeroAndOpenDepth()
    {
        var model = Parse("sequenceDiagram\n  loop forever\n    A->>B: x");
        Assert.Equal(1, model.OpenDepth);
        Assert.Equal(0, Assert.Single(model.Blocks).EndLine);
    }

    [Fact]
    public void ActivationDestroyAndLinkLines_HaveTargets()
    {
        var model = Parse("sequenceDiagram\n  activate A\n  deactivate B\n  destroy C\n  link D: Docs @ https://x\n  links E: {\"a\": \"b\"}");
        Assert.Equal(
            new (SequenceLineKind, string?)[] { (SequenceLineKind.Activation, "A"), (SequenceLineKind.Activation, "B"), (SequenceLineKind.Destroy, "C"), (SequenceLineKind.Link, "D"), (SequenceLineKind.Link, "E") },
            model.Lines.Skip(1).Select(l => (l.Kind, l.Target)));
    }

    [Fact]
    public void DirectivesAndAccDescrBlock()
    {
        var model = Parse("sequenceDiagram\n  title: T\n  accTitle: a\n  accDescr {\n    A->>B: not a message\n  }\n  A->>B: yes");
        Assert.Equal("yes", Assert.Single(model.Messages).Label);
        Assert.Equal(5, model.Lines.Count(l => l.Kind == SequenceLineKind.Directive));
    }

    [Fact]
    public void MarkdownSecondFence_UsesDocumentLines()
    {
        var text = "intro\n```mermaid\ngraph LR\n A-->B\n```\n```mermaid\n%% comment\nsequenceDiagram\n  A->>B: hi\n```";
        var model = Parse(text, isMarkdown: true, index: 1);
        Assert.Equal(9, Assert.Single(model.Messages).Line);
        Assert.Equal(SequenceLineKind.Comment, model.GetLine(7)!.Kind);
        Assert.Equal(SequenceLineKind.Header, model.GetLine(8)!.Kind);
        Assert.Null(model.GetLine(10));
    }

    [Fact]
    public void CrlfAndTabs_ParseTheSame()
    {
        var model = Parse("sequenceDiagram\r\n\tparticipant A\r\n\tA->>B: hi\r\n");
        Assert.Equal("A", Assert.Single(model.Declarations).Id);
        Assert.Equal("hi", Assert.Single(model.Messages).Label);
    }
}
