using System;
using System.Linq;
using MermaidDiagramApp.Services;

namespace MermaidDiagramApp.Tests.Services;

public class StateStatementParserTests
{
    private static StateDiagramModel Parse(string body, string header = "stateDiagram-v2")
    {
        var model = StateStatementParser.Parse(header + "\n" + body);
        Assert.NotNull(model);
        return model!;
    }

    [Fact]
    public void Header_V2_AndV1_AreAccepted()
    {
        Assert.Equal("stateDiagram-v2", Parse("A --> B").Header);
        Assert.Equal("stateDiagram", Parse("A --> B", "stateDiagram").Header);
    }

    [Theory]
    [InlineData("flowchart TD\n A --> B")]
    [InlineData("sequenceDiagram\n A->>B: hi")]
    [InlineData("")]
    [InlineData(null)]
    public void NonStateDiagram_ReturnsNull(string? text)
    {
        Assert.Null(StateStatementParser.Parse(text));
    }

    [Fact]
    public void Parse_NullArguments_Throw()
    {
        var block = MermaidElementLocator.EnumerateBlocks("stateDiagram-v2\nA", false)[0];
        Assert.Throws<ArgumentNullException>(() => StateStatementParser.Parse(null!, block));
        Assert.Throws<ArgumentNullException>(() => StateStatementParser.Parse(new[] { "x" }, null!));
    }

    [Fact]
    public void Markdown_Block_IsParsedWithDocumentLines()
    {
        const string text = "# Title\n\n```mermaid\nstateDiagram-v2\n    [*] --> Idle\n```\n";
        var lines = MarkdownFenceScanner.SplitLines(text);
        var block = MermaidElementLocator.EnumerateBlocks(text, true)[0];
        var model = StateStatementParser.Parse(lines, block)!;
        Assert.Equal(5, model.Transitions[0].Line);
        Assert.Equal(new[] { "__start", "Idle" }, model.States.Select(s => s.Id).ToArray());
    }

    [Fact]
    public void BareState_IsDeclared()
    {
        var state = Assert.Single(Parse("Idle").States);
        Assert.Equal("Idle", state.Id);
        Assert.Equal(StateNodeKind.Normal, state.Kind);
        Assert.Equal("Idle", state.Label);
        Assert.Null(state.ParentId);
        Assert.Equal(2, state.FirstLine);
    }

    [Fact]
    public void Description_AddsToLabel()
    {
        var model = Parse("Idle : Waiting for input\nIdle : second line");
        var state = Assert.Single(model.States);
        Assert.Equal(new[] { "Waiting for input", "second line" }, state.Descriptions.ToArray());
        Assert.Equal("Idle\nWaiting for input\nsecond line", state.Label);
    }

    [Fact]
    public void Alias_StateDescAsId()
    {
        var state = Assert.Single(Parse("state \"Long state name\" as LSN").States);
        Assert.Equal("LSN", state.Id);
        Assert.Equal("Long state name", state.DisplayName);
        Assert.Equal("Long state name", state.Label);
    }

    [Fact]
    public void Alias_StateIdAsDesc()
    {
        var state = Assert.Single(Parse("state LSN as \"Long name\"").States);
        Assert.Equal("LSN", state.Id);
        Assert.Equal("Long name", state.DisplayName);
    }

    [Fact]
    public void Transition_Simple()
    {
        var model = Parse("Still --> Moving");
        var t = Assert.Single(model.Transitions);
        Assert.Equal(("Still", "Moving", (string?)null), (t.From, t.To, t.Label));
        Assert.Equal(0, t.Ordinal);
        Assert.Equal(2, model.States.Count);
    }

    [Theory]
    [InlineData("A --> B : go", "go")]
    [InlineData("A-->B:go", "go")]
    [InlineData("A --> B : label with: colon", "label with: colon")]
    [InlineData("A --> B :", null)]
    public void Transition_Labels(string line, string? label)
    {
        Assert.Equal(label, Parse(line).Transitions[0].Label);
    }

    [Fact]
    public void Transition_HyphenatedAndDottedIds()
    {
        var t = Parse("First-State --> second.state").Transitions[0];
        Assert.Equal(("First-State", "second.state"), (t.From, t.To));
    }

    [Fact]
    public void Transition_Ordinals_AreSequential()
    {
        var model = Parse("A --> B\nB --> C\nC --> A");
        Assert.Equal(new[] { 0, 1, 2 }, model.Transitions.Select(t => t.Ordinal).ToArray());
        Assert.Equal(new[] { 2, 3, 4 }, model.Transitions.Select(t => t.Line).ToArray());
    }

    [Fact]
    public void StartAndEnd_AtTopLevel()
    {
        var model = Parse("[*] --> Still\nStill --> [*]");
        Assert.Equal(StateNodeKind.Start, model.Find("__start")!.Kind);
        Assert.Equal(StateNodeKind.End, model.Find("__end")!.Kind);
        Assert.Equal("__start", model.Transitions[0].From);
        Assert.Equal("__end", model.Transitions[1].To);
        Assert.Equal(string.Empty, model.Find("__start")!.Label);
        Assert.True(model.Find("__end")!.IsPseudo);
    }

    [Fact]
    public void StartAndEnd_AreReusedWithinAScope()
    {
        var model = Parse("[*] --> A\n[*] --> B\nA --> [*]\nB --> [*]");
        Assert.Equal(1, model.States.Count(s => s.Kind == StateNodeKind.Start));
        Assert.Equal(1, model.States.Count(s => s.Kind == StateNodeKind.End));
    }

    [Fact]
    public void StartAndEnd_AreScopedPerComposite()
    {
        var model = Parse("[*] --> First\nstate First {\n    [*] --> second\n    second --> [*]\n}\nFirst --> [*]");
        Assert.NotNull(model.Find("__start"));
        Assert.NotNull(model.Find("First__start"));
        Assert.Equal("First", model.Find("First__start")!.ParentId);
        Assert.Equal("First", model.Find("First__end")!.ParentId);
        Assert.Null(model.Find("__end")!.ParentId);
        Assert.Equal("First", model.Transitions[1].ParentId);
    }

    [Fact]
    public void Composite_ChildrenAndLines()
    {
        var model = Parse("state Moving {\n    Slow --> Fast\n}");
        var composite = model.Find("Moving")!;
        Assert.Equal(StateNodeKind.Composite, composite.Kind);
        Assert.Equal(2, composite.BlockStartLine);
        Assert.Equal(4, composite.BlockEndLine);
        Assert.Equal(new[] { "Slow", "Fast" }, model.ChildrenOf("Moving").Select(s => s.Id).ToArray());
        Assert.Equal(new[] { "Moving" }, model.ChildrenOf(null).Select(s => s.Id).ToArray());
    }

    [Fact]
    public void Composite_WithAlias()
    {
        var model = Parse("state \"Engine running\" as Running {\n    Idle\n}");
        var composite = model.Find("Running")!;
        Assert.Equal(StateNodeKind.Composite, composite.Kind);
        Assert.Equal("Engine running", composite.DisplayName);
        Assert.Equal("Running", model.Find("Idle")!.ParentId);
    }

    [Fact]
    public void Composite_Nested()
    {
        var model = Parse("state A {\n  state B {\n    C\n  }\n  D\n}\nE");
        Assert.Equal("A", model.Find("B")!.ParentId);
        Assert.Equal("B", model.Find("C")!.ParentId);
        Assert.Equal("A", model.Find("D")!.ParentId);
        Assert.Null(model.Find("E")!.ParentId);
        Assert.False(model.HasOpenBlock);
    }

    [Fact]
    public void Composite_OneLineEmpty()
    {
        var model = Parse("state Empty {}\nAfter");
        var empty = model.Find("Empty")!;
        Assert.Equal(StateNodeKind.Composite, empty.Kind);
        Assert.Equal(empty.BlockStartLine, empty.BlockEndLine);
        Assert.Null(model.Find("After")!.ParentId);
    }

    [Fact]
    public void Composite_StateReferencedBeforeBlock_KeepsTopLevelParent()
    {
        var model = Parse("A --> Big\nstate Big {\n  Inner\n}");
        Assert.Null(model.Find("Big")!.ParentId);
        Assert.Equal(StateNodeKind.Composite, model.Find("Big")!.Kind);
        Assert.Equal("Big", model.Find("Inner")!.ParentId);
    }

    [Fact]
    public void Composite_Unclosed_IsFlagged()
    {
        var model = Parse("state A {\n  B");
        Assert.True(model.HasOpenBlock);
        Assert.Equal(0, model.Find("A")!.BlockEndLine);
        Assert.Contains(model.Warnings, w => w.Contains("never closed"));
    }

    [Fact]
    public void UnmatchedClosingBrace_IsWarned()
    {
        var model = Parse("A\n}");
        Assert.Contains(model.Warnings, w => w.Contains("unmatched"));
    }

    [Fact]
    public void Nesting_BeyondLimit_IsFlattened()
    {
        var body = string.Concat(Enumerable.Range(0, 20).Select(i => $"state S{i} {{\n")) + "Leaf\n" + new string('}', 0) +
                   string.Concat(Enumerable.Repeat("}\n", 20));
        var model = Parse(body);
        Assert.True(model.ExceededNesting);
        Assert.False(model.HasOpenBlock);
        Assert.Equal("S15", model.Find("Leaf")!.ParentId);
        Assert.Equal("S15", model.Find("S16")!.ParentId);
    }

    [Fact]
    public void Nesting_AtLimit_IsNotFlagged()
    {
        var body = string.Concat(Enumerable.Range(0, 16).Select(i => $"state S{i} {{\n")) + "Leaf\n" + string.Concat(Enumerable.Repeat("}\n", 16));
        var model = Parse(body);
        Assert.False(model.ExceededNesting);
        Assert.Equal("S15", model.Find("Leaf")!.ParentId);
    }

    [Theory]
    [InlineData("<<choice>>", "Choice")]
    [InlineData("<<fork>>", "Fork")]
    [InlineData("<<join>>", "Join")]
    [InlineData("<<CHOICE>>", "Choice")]
    public void SpecialStates(string stereotype, string kind)
    {
        var model = Parse($"state X {stereotype}\n[*] --> X");
        Assert.Equal(Enum.Parse<StateNodeKind>(kind), model.Find("X")!.Kind);
    }

    [Fact]
    public void Concurrency_Regions()
    {
        var model = Parse("state Active {\n    [*] --> NumLockOff\n    --\n    [*] --> CapsLockOff\n    --\n    Scroll\n}");
        var active = model.Find("Active")!;
        Assert.Equal(3, active.RegionCount);
        Assert.Equal(0, model.Find("NumLockOff")!.RegionIndex);
        Assert.Equal(1, model.Find("CapsLockOff")!.RegionIndex);
        Assert.Equal(2, model.Find("Scroll")!.RegionIndex);
    }

    [Fact]
    public void Concurrency_OutsideComposite_IsWarned()
    {
        var model = Parse("A\n--\nB");
        Assert.Contains(model.Warnings, w => w.Contains("outside a composite"));
        Assert.Equal(2, model.States.Count);
    }

    [Fact]
    public void Direction_TopLevelAndComposite()
    {
        var model = Parse("direction LR\nstate C {\n  direction TD\n  X\n}");
        Assert.Equal("LR", model.Direction);
        Assert.Equal("TB", model.Find("C")!.Direction);
    }

    [Fact]
    public void ClassDef_AndClass_AndTripleColon()
    {
        var model = Parse("classDef bad fill:#f00,color:white\nclassDef good fill:#0f0\nA --> B:::good\nclass A, C bad\nD:::bad");
        Assert.Equal(new[] { "bad", "good" }, model.ClassDefs.Select(p => p.Key).ToArray());
        Assert.Equal("fill:#f00,color:white", model.ClassDefs[0].Value);
        Assert.Equal(new[] { "bad" }, model.Find("A")!.CssClasses.ToArray());
        Assert.Equal(new[] { "good" }, model.Find("B")!.CssClasses.ToArray());
        Assert.Equal(new[] { "bad" }, model.Find("C")!.CssClasses.ToArray());
        Assert.Equal(new[] { "bad" }, model.Find("D")!.CssClasses.ToArray());
    }

    [Fact]
    public void ClassDef_Duplicate_LaterWins()
    {
        var model = Parse("classDef x fill:#111\nclassDef x fill:#222;");
        var def = Assert.Single(model.ClassDefs);
        Assert.Equal("fill:#222", def.Value);
    }

    [Fact]
    public void TripleColon_OnStartOfTransition()
    {
        var model = Parse("A:::hot --> B");
        Assert.Equal(new[] { "hot" }, model.Find("A")!.CssClasses.ToArray());
        Assert.Equal("A", model.Transitions[0].From);
    }

    [Fact]
    public void Style_Directive_IsRecorded()
    {
        var style = Assert.Single(Parse("A\nstyle A fill:#f9f,stroke:#333").Styles);
        Assert.Equal(("A", "fill:#f9f,stroke:#333", 3), (style.Id, style.Style, style.Line));
    }

    [Fact]
    public void Notes_SingleLine_AreRecordedNotStates()
    {
        var model = Parse("A\nnote right of A : Important info");
        var note = Assert.Single(model.Notes);
        Assert.Equal(("A", "right of", "Important info"), (note.Target, note.Position, note.Text));
        Assert.Single(model.States);
    }

    [Fact]
    public void Notes_MultiLine_AreRecordedAndSkipped()
    {
        var model = Parse("A\nnote left of A\n    line one\n    B --> C\nend note\nD");
        var note = Assert.Single(model.Notes);
        Assert.Equal("line one\nB --> C", note.Text);
        Assert.Equal((3, 6), (note.StartLine, note.EndLine));
        Assert.Equal(new[] { "A", "D" }, model.States.Select(s => s.Id).ToArray());
        Assert.Empty(model.Transitions);
    }

    [Fact]
    public void Notes_Unclosed_AreWarned()
    {
        var model = Parse("A\nnote left of A\n text");
        Assert.Equal(0, Assert.Single(model.Notes).EndLine);
        Assert.Contains(model.Warnings, w => w.Contains("end note"));
    }

    [Fact]
    public void Comments_AndBlankLines_AreIgnored()
    {
        var model = Parse("%% a comment\n\n   %% indented --> comment\nA --> B");
        Assert.Single(model.Transitions);
        Assert.Empty(model.Warnings);
    }

    [Fact]
    public void IgnoredDirectives_DoNotBecomeStates()
    {
        var model = Parse("hide empty description\nscale 350 width\naccTitle: Title\naccDescr: Desc\naccDescr {\n multi\n line }\nA");
        Assert.Equal(new[] { "A" }, model.States.Select(s => s.Id).ToArray());
        Assert.Empty(model.Warnings);
    }

    [Fact]
    public void FrontMatterAndInit_BeforeHeader_AreSkipped()
    {
        var model = StateStatementParser.Parse("---\ntitle: Simple\n---\n%%{init: {'theme':'dark'}}%%\nstateDiagram-v2\n[*] --> A")!;
        Assert.Equal("stateDiagram-v2", model.Header);
        Assert.Equal(6, model.Transitions[0].Line);
    }

    [Fact]
    public void UnknownLines_AreReported()
    {
        var model = Parse("A\n??? what\nB");
        var unparsed = Assert.Single(model.UnparsedLines);
        Assert.Equal(3, unparsed.Key);
        Assert.Contains(model.Warnings, w => w.StartsWith("Line 3"));
    }

    [Fact]
    public void TrailingJunkAfterStateDeclaration_IsWarned()
    {
        var model = Parse("state X something");
        Assert.NotNull(model.Find("X"));
        Assert.Contains(model.Warnings, w => w.Contains("ignored"));
    }

    [Fact]
    public void StatesKeepFirstSeenOrder()
    {
        var model = Parse("C --> A\nB\nA --> B");
        Assert.Equal(new[] { "C", "A", "B" }, model.States.Select(s => s.Id).ToArray());
    }

    [Fact]
    public void MermaidDocsExample_Parses()
    {
        const string text = @"stateDiagram-v2
    [*] --> Still
    Still --> [*]

    Still --> Moving
    Moving --> Still
    Moving --> Crash
    Crash --> [*]";
        var model = StateStatementParser.Parse(text)!;
        Assert.Equal(6, model.Transitions.Count);
        Assert.Equal(new[] { "__start", "Still", "__end", "Moving", "Crash" }, model.States.Select(s => s.Id).ToArray());
        Assert.Empty(model.Warnings);
    }

    [Fact]
    public void CompositeExampleWithChoice_Parses()
    {
        const string text = @"stateDiagram-v2
    state if_state <<choice>>
    [*] --> IsPositive
    IsPositive --> if_state
    if_state --> False: if n < 0
    if_state --> True : if n >= 0";
        var model = StateStatementParser.Parse(text)!;
        Assert.Equal(StateNodeKind.Choice, model.Find("if_state")!.Kind);
        Assert.Equal("if n < 0", model.Transitions[2].Label);
        Assert.Equal("if n >= 0", model.Transitions[3].Label);
    }

    [Fact]
    public void LargeDiagram_ParsesQuickly()
    {
        var body = string.Join("\n", Enumerable.Range(0, 3000).Select(i => $"S{i} --> S{i + 1} : step {i}"));
        var watch = System.Diagnostics.Stopwatch.StartNew();
        var model = Parse(body);
        Assert.Equal(3000, model.Transitions.Count);
        Assert.True(watch.ElapsedMilliseconds < 5000);
    }
}
