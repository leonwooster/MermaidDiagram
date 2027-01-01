using System.Text.Json;
using FsCheck;
using FsCheck.Xunit;
using MermaidDiagramApp.Services;

namespace MermaidDiagramApp.Tests.Services;

/// <summary>
/// v2.0 <see cref="MermaidStateCanvasEditService"/>: add / connect / delete state / delete transition / rename /
/// move-to-composite and the state <c>canvasMap</c>, across .mmd and Markdown, LF and CRLF. Every success is one
/// <see cref="SourceEdit"/>.
/// </summary>
public class MermaidStateCanvasEditServiceTests
{
    public enum Host { Mmd, Markdown, MmdCrlf, MarkdownCrlf }

    private static bool IsMarkdown(Host host) => host is Host.Markdown or Host.MarkdownCrlf;

    private static int Index(Host host) => IsMarkdown(host) ? 1 : 0;

    private static string Wrap(string diagram, Host host)
    {
        var text = IsMarkdown(host)
            ? "# T\n\n```mermaid\nstateDiagram-v2\n  Q --> R\n```\n\n```mermaid\n" + diagram + "\n```\n"
            : diagram;
        return host is Host.MmdCrlf or Host.MarkdownCrlf ? text.Replace("\n", "\r\n") : text;
    }

    public static IEnumerable<object[]> Hosts() => Enum.GetValues<Host>().Select(h => new object[] { h });

    private static void AssertEdit(string source, CanvasEditResult result, string expected)
    {
        Assert.True(result.Success, result.ErrorMessage);
        Assert.Equal(expected, result.UpdatedSource);
        Assert.NotNull(result.Edit);
        Assert.True(MermaidSourceEditService.TryApply(source, result.Edit!, out var applied));
        Assert.Equal(expected, applied);
    }

    private const string Doc =
        "stateDiagram-v2\n" +
        "    [*] --> Idle\n" +
        "    Idle --> Busy : start\n" +
        "    state Busy {\n" +
        "        [*] --> Working\n" +
        "        Working --> Done\n" +
        "    }\n" +
        "    Busy --> [*]\n" +
        "    note right of Idle : waiting\n" +
        "    classDef hot fill:#f00\n" +
        "    class Idle,Busy hot\n" +
        "    style Idle fill:#0f0";

    // ---------------- add ----------------

    [Theory, MemberData(nameof(Hosts))]
    public void AddState_TopLevel_BeforeStyling(Host host)
    {
        var source = Wrap(Doc, host);
        var result = MermaidStateCanvasEditService.AddState(source, Index(host), "New one", null, IsMarkdown(host));
        AssertEdit(source, result, Wrap(Doc.Replace("    note right of Idle : waiting\n", "    note right of Idle : waiting\n    state \"New one\" as s1\n"), host));
        Assert.Equal("s1", result.NodeId);
    }

    [Theory, MemberData(nameof(Hosts))]
    public void AddState_InComposite(Host host)
    {
        var source = Wrap(Doc, host);
        var result = MermaidStateCanvasEditService.AddState(source, Index(host), "Inner", "Busy", IsMarkdown(host));
        AssertEdit(source, result, Wrap(Doc.Replace("        Working --> Done\n", "        Working --> Done\n        state \"Inner\" as s1\n"), host));
        var model = StateStatementParser.Parse(MarkdownFenceScanner.SplitLines(result.UpdatedSource), MermaidElementLocator.EnumerateBlocks(result.UpdatedSource, IsMarkdown(host))[Index(host)])!;
        Assert.Equal("Busy", model.Find("s1")!.ParentId);
    }

    [Fact]
    public void AddState_OpensInlineComposite()
    {
        const string source = "stateDiagram-v2\n  state P {}";
        AssertEdit(source, MermaidStateCanvasEditService.AddState(source, 0, "x", "P"), "stateDiagram-v2\n  state P {\n      state \"x\" as s1\n  }");
    }

    [Fact]
    public void AddState_IdSkipsTaken_QuotesEncoded()
    {
        const string source = "stateDiagram-v2\n  s1 --> S2";
        var result = MermaidStateCanvasEditService.AddState(source, 0, "say \"hi\"");
        AssertEdit(source, result, "stateDiagram-v2\n  s1 --> S2\n  state \"say #quot;hi#quot;\" as s3");
    }

    [Fact]
    public void AddState_EmptyBody()
    {
        const string source = "stateDiagram-v2";
        AssertEdit(source, MermaidStateCanvasEditService.AddState(source, 0, "A"), "stateDiagram-v2\n    state \"A\" as s1");
    }

    [Theory]
    [InlineData("", null, "Enter a label")]
    [InlineData("a\nb", null, "Use <br/> for line breaks")]
    [InlineData("x", "Idle", "Composite state 'Idle' not found")]
    [InlineData("x", "Nope", "Composite state 'Nope' not found")]
    public void AddState_Errors(string label, string? parent, string message) =>
        Assert.Equal(message, MermaidStateCanvasEditService.AddState(Doc, 0, label, parent).ErrorMessage);

    [Fact]
    public void GenerateStateId_FirstFree() =>
        Assert.Equal("s3", MermaidStateCanvasEditService.GenerateStateId(new[] { "S1", "s2", "x" }));

    // ---------------- connect ----------------

    [Theory, MemberData(nameof(Hosts))]
    public void Connect_TopLevel_WithLabel(Host host)
    {
        var source = Wrap("stateDiagram-v2\n    A\n    B", host);
        var result = MermaidStateCanvasEditService.ConnectStates(source, Index(host), "A", "B", "go", IsMarkdown(host));
        AssertEdit(source, result, Wrap("stateDiagram-v2\n    A\n    B\n    A --> B : go", host));
    }

    [Fact]
    public void Connect_InsideCommonComposite()
    {
        var result = MermaidStateCanvasEditService.ConnectStates(Doc, 0, "Done", "Working");
        AssertEdit(Doc, result, Doc.Replace("        Working --> Done\n", "        Working --> Done\n        Done --> Working\n"));
    }

    [Fact]
    public void Connect_PseudoEnd_UsesScopeOfRealState()
    {
        var result = MermaidStateCanvasEditService.ConnectStates(Doc, 0, "Done", "[*]");
        AssertEdit(Doc, result, Doc.Replace("        Working --> Done\n", "        Working --> Done\n        Done --> [*]\n"));
    }

    [Fact]
    public void Connect_AcrossScopes_GoesToTopLevel()
    {
        var result = MermaidStateCanvasEditService.ConnectStates(Doc, 0, "Working", "Idle");
        Assert.True(result.Success);
        Assert.Contains("    note right of Idle : waiting\n    Working --> Idle\n", result.UpdatedSource);
    }

    [Theory]
    [InlineData("[*]", "[*]")]
    [InlineData("Nope", "Idle")]
    [InlineData("Idle", "__start")]
    public void Connect_Errors(string from, string to) =>
        Assert.False(MermaidStateCanvasEditService.ConnectStates(Doc, 0, from, to).Success);

    // ---------------- delete ----------------

    [Theory, MemberData(nameof(Hosts))]
    public void DeleteState_RemovesTransitionsNotesStylesAndClassEntry(Host host)
    {
        var source = Wrap(Doc, host);
        var result = MermaidStateCanvasEditService.DeleteState(source, Index(host), "Idle", IsMarkdown(host));
        var expected = "stateDiagram-v2\n" +
                       "    state Busy {\n" +
                       "        [*] --> Working\n" +
                       "        Working --> Done\n" +
                       "    }\n" +
                       "    Busy --> [*]\n" +
                       "    classDef hot fill:#f00\n" +
                       "    class Busy hot";
        AssertEdit(source, result, Wrap(expected, host));
        Assert.Equal(2, result.RemovedEdgeCount);
    }

    [Fact]
    public void DeleteState_Composite_RemovesBlockAndChildren()
    {
        const string source = "stateDiagram-v2\n  A --> P\n  state P {\n    X --> Y\n  }\n  Y --> B\n  B : desc";
        var result = MermaidStateCanvasEditService.DeleteState(source, 0, "P");
        AssertEdit(source, result, "stateDiagram-v2\n  B : desc");
        Assert.Equal(3, result.RemovedEdgeCount);
    }

    [Fact]
    public void DeleteState_ClassLineOnlyEntry_IsRemoved()
    {
        const string source = "stateDiagram-v2\n  A --> B\n  class A hot\n  state \"Bee\" as B";
        AssertEdit(source, MermaidStateCanvasEditService.DeleteState(source, 0, "A"), "stateDiagram-v2\n  state \"Bee\" as B");
    }

    [Fact]
    public void DeleteState_MultiLineNote()
    {
        const string source = "stateDiagram-v2\n  A --> B\n  note left of A\n    text\n  end note\n  B";
        AssertEdit(source, MermaidStateCanvasEditService.DeleteState(source, 0, "A"), "stateDiagram-v2\n  B");
    }

    [Theory]
    [InlineData("Nope", "State 'Nope' not found")]
    [InlineData("__start", "Delete the transition instead")]
    public void DeleteState_Errors(string id, string message) =>
        Assert.Equal(message, MermaidStateCanvasEditService.DeleteState(Doc, 0, id).ErrorMessage);

    [Theory, MemberData(nameof(Hosts))]
    public void DeleteTransition_ByOccurrence(Host host)
    {
        var source = Wrap("stateDiagram-v2\n  A --> B : one\n  A --> B : two", host);
        var result = MermaidStateCanvasEditService.DeleteTransition(source, Index(host), "A", "B", 1, IsMarkdown(host));
        AssertEdit(source, result, Wrap("stateDiagram-v2\n  A --> B : one", host));
    }

    [Fact]
    public void DeleteTransition_PseudoIds()
    {
        AssertEdit(Doc, MermaidStateCanvasEditService.DeleteTransition(Doc, 0, "Busy__start", "Working"), Doc.Replace("        [*] --> Working\n", string.Empty));
        AssertEdit(Doc, MermaidStateCanvasEditService.DeleteTransition(Doc, 0, "Busy", "__end"), Doc.Replace("    Busy --> [*]\n", string.Empty));
        Assert.False(MermaidStateCanvasEditService.DeleteTransition(Doc, 0, "Idle", "Busy", 1).Success);
        Assert.False(MermaidStateCanvasEditService.DeleteTransition(Doc, 0, "Idle", "Busy", -1).Success);
    }

    // ---------------- rename / move ----------------

    [Fact]
    public void RenameLabel_Delegates()
    {
        var result = MermaidStateCanvasEditService.RenameLabel(Doc, 0, CanvasLabelTarget.ForEdge("Idle", "Busy"), "begin");
        AssertEdit(Doc, result, Doc.Replace("Idle --> Busy : start", "Idle --> Busy : begin"));
        var state = MermaidStateCanvasEditService.RenameLabel(Doc, 0, CanvasLabelTarget.ForState("Working"), "At work");
        Assert.True(state.Success);
        Assert.Contains("        state \"At work\" as Working\n        [*] --> Working", state.UpdatedSource);
    }

    [Fact]
    public void MoveToComposite_Delegates()
    {
        const string source = "stateDiagram-v2\n  state P {\n    A\n  }\n  B";
        AssertEdit(source, MermaidStateCanvasEditService.MoveToComposite(source, 0, "B", "P"), "stateDiagram-v2\n  state P {\n    B\n    A\n  }");
    }

    [Fact]
    public void NotStateDiagram_Fails()
    {
        Assert.Equal(MermaidStateCanvasEditService.NotStateMessage, MermaidStateCanvasEditService.AddState("graph TD\n A", 0, "x").ErrorMessage);
        Assert.Equal(MermaidCanvasEditService.StaleDiagramMessage, MermaidStateCanvasEditService.AddState("stateDiagram-v2\n A", 3, "x").ErrorMessage);
    }

    [Theory]
    [InlineData("s1", true)]
    [InlineData("a.b-c", true)]
    [InlineData("1a", false)]
    [InlineData("", false)]
    [InlineData("a b", false)]
    public void IsValidStateId(string id, bool expected) => Assert.Equal(expected, MermaidStateCanvasEditService.IsValidStateId(id));

    // ---------------- canvas map ----------------

    [Fact]
    public void CanvasMap_StatesAndTransitions()
    {
        var json = MermaidStateCanvasEditService.SerializeStateCanvasMap(Doc, false);
        using var document = JsonDocument.Parse(json);
        var item = document.RootElement[0];
        Assert.Equal(0, item.GetProperty("d").GetInt32());
        Assert.Equal("state", item.GetProperty("family").GetString());
        var states = item.GetProperty("states").EnumerateArray().ToList();
        var busy = states.Single(s => s.GetProperty("id").GetString() == "Busy");
        Assert.True(busy.GetProperty("composite").GetBoolean());
        Assert.Equal(4, busy.GetProperty("line").GetInt32());
        var working = states.Single(s => s.GetProperty("id").GetString() == "Working");
        Assert.Equal("Busy", working.GetProperty("parent").GetString());
        Assert.Equal(JsonValueKind.Null, states.Single(s => s.GetProperty("id").GetString() == "Idle").GetProperty("parent").ValueKind);
        var transitions = item.GetProperty("transitions").EnumerateArray().ToList();
        Assert.Equal(5, transitions.Count);
        Assert.Equal(3, transitions[1].GetProperty("line").GetInt32());
        Assert.Equal(0, transitions[1].GetProperty("occ").GetInt32());
    }

    [Fact]
    public void CanvasMap_Markdown_OnlyStateBlocks_WithOccurrences()
    {
        const string md = "```mermaid\ngraph TD\n  A\n```\n\n```mermaid\nstateDiagram-v2\n  A --> B\n  A --> B\n```\n";
        using var document = JsonDocument.Parse(MermaidStateCanvasEditService.SerializeStateCanvasMap(md, true));
        var item = Assert.Single(document.RootElement.EnumerateArray());
        Assert.Equal(1, item.GetProperty("d").GetInt32());
        var transitions = item.GetProperty("transitions").EnumerateArray().ToList();
        Assert.Equal(new[] { 0, 1 }, transitions.Select(t => t.GetProperty("occ").GetInt32()));
        Assert.Equal(new[] { 8, 9 }, transitions.Select(t => t.GetProperty("line").GetInt32()));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("graph TD\n A")]
    public void CanvasMap_NothingToMap(string? text) => Assert.Equal("[]", MermaidStateCanvasEditService.SerializeStateCanvasMap(text, false));

    [Fact]
    public void CanvasMap_EscapesForScript()
    {
        var json = MermaidStateCanvasEditService.SerializeStateCanvasMap("stateDiagram-v2\n  A --> B", false);
        Assert.DoesNotContain("</", json);
        Assert.StartsWith("[{\"d\":0,\"family\":\"state\"", json);
    }

    // ---------------- fuzz ----------------

    [Property(MaxTest = 150)]
    public void Property_RandomInput_NeverThrows(NonNull<string> body, string? a, string? b, int occ)
    {
        var text = "stateDiagram-v2\n" + body.Get;
        MermaidStateCanvasEditService.AddState(text, 0, a!, b);
        MermaidStateCanvasEditService.ConnectStates(text, 0, a!, b!, a);
        MermaidStateCanvasEditService.DeleteState(text, 0, a!);
        MermaidStateCanvasEditService.DeleteTransition(text, 0, a!, b!, occ);
        MermaidStateCanvasEditService.RenameLabel(text, 0, CanvasLabelTarget.ForState(a!), b!);
        MermaidStateCanvasEditService.SerializeStateCanvasMap(text, false);
    }

    [Property(MaxTest = 100)]
    public bool Property_DeleteEveryState_StaysParseable(int seed)
    {
        var random = new Random(seed);
        var lines = new List<string> { "stateDiagram-v2" };
        for (var i = 0; i < 10; i++)
        {
            lines.Add(random.Next(3) switch
            {
                0 => "  S" + random.Next(5) + " --> S" + random.Next(5) + " : t",
                1 => "  S" + random.Next(5) + " : desc",
                _ => "  state \"L\" as S" + random.Next(5)
            });
        }
        var text = string.Join("\n", lines);
        var model = StateStatementParser.Parse(text)!;
        foreach (var state in model.States.Where(s => !s.IsPseudo))
        {
            var result = MermaidStateCanvasEditService.DeleteState(text, 0, state.Id);
            if (!result.Success) return false;
            var after = StateStatementParser.Parse(result.UpdatedSource);
            if (after == null || after.Find(state.Id) != null) return false;
        }
        return true;
    }
}
