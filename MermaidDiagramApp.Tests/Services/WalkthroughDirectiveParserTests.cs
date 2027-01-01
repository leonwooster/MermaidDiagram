using System.Linq;
using System.Text;
using FsCheck.Xunit;
using MermaidDiagramApp.Models;
using MermaidDiagramApp.Services;

namespace MermaidDiagramApp.Tests.Services;

public sealed class WalkthroughDirectiveParserTests
{
    private const string SpecExample =
        "flowchart LR\n" +
        "    Client --> API --> DB\n" +
        "    %% @step title=\"Request arrives\" show=Client,Client>API focus=API zoom=1.6\n" +
        "    %% @note The client calls the public API over HTTPS.\n" +
        "    %% @step show=API>DB,DB focus=DB\n" +
        "    %% @step title=\"Whole picture\" show=* focus=none zoom=fit";

    private static string[] Tokens(System.Collections.Generic.IEnumerable<WalkthroughTarget> targets) => targets.Select(t => t.ToToken()).ToArray();

    [Fact]
    public void SpecExample_ParsesThreeSteps()
    {
        var doc = WalkthroughDirectiveParser.Parse(SpecExample, 0);

        Assert.Equal(3, doc.Steps.Count);
        Assert.True(doc.FromDirectives);
        Assert.Equal("flowchart", doc.DiagramType);
        Assert.Empty(doc.Warnings);
    }

    [Fact]
    public void SpecExample_FirstStep()
    {
        var step = WalkthroughDirectiveParser.Parse(SpecExample, 0).Steps[0];

        Assert.Equal(0, step.Index);
        Assert.Equal("Request arrives", step.Title);
        Assert.Equal(new[] { "Client", "Client>API" }, Tokens(step.Visible));
        Assert.Equal(new[] { "API" }, Tokens(step.Focus));
        Assert.Equal("1.6", step.Zoom);
        Assert.Equal(3, step.SourceLine);
        Assert.Equal("The client calls the public API over HTTPS.", step.Notes);
    }

    [Fact]
    public void SpecExample_VisibilityIsCumulative()
    {
        var step = WalkthroughDirectiveParser.Parse(SpecExample, 0).Steps[1];

        Assert.Equal("Step 2", step.Title);
        Assert.Equal(new[] { "Client", "Client>API", "API>DB", "DB" }, Tokens(step.Visible));
        Assert.Equal(new[] { "DB" }, Tokens(step.Focus));
        Assert.Equal("auto", step.Zoom);
        Assert.Null(step.Notes);
    }

    [Fact]
    public void SpecExample_WholePicture()
    {
        var step = WalkthroughDirectiveParser.Parse(SpecExample, 0).Steps[2];

        Assert.Equal("Whole picture", step.Title);
        Assert.Equal(new[] { WalkthroughTarget.Everything }, step.Visible);
        Assert.True(step.ShowsEverything);
        Assert.Empty(step.Focus);
        Assert.Equal("fit", step.Zoom);
    }

    [Fact]
    public void FocusDefaultsToShownTargets()
    {
        var doc = WalkthroughDirectiveParser.Parse("flowchart TD\n A --> B\n %% @step show=A,B", 0);
        Assert.Equal(new[] { "A", "B" }, Tokens(doc.Steps[0].Focus));
    }

    [Fact]
    public void HideRemovesFromVisible()
    {
        var doc = WalkthroughDirectiveParser.Parse("flowchart TD\n A --> B\n %% @step show=A,B\n %% @step hide=A", 0);
        Assert.Equal(new[] { "B" }, Tokens(doc.Steps[1].Visible));
        Assert.Empty(doc.Steps[1].Focus);
    }

    [Fact]
    public void HideAfterStar_ExpandsToConcreteTargets()
    {
        var doc = WalkthroughDirectiveParser.Parse("flowchart TD\n A --> B\n %% @step show=*\n %% @step hide=A", 0);
        var visible = Tokens(doc.Steps[1].Visible);
        Assert.DoesNotContain("A", visible);
        Assert.Contains("B", visible);
        Assert.Contains("A>B", visible);
    }

    [Fact]
    public void HideStar_ClearsEverything()
    {
        var doc = WalkthroughDirectiveParser.Parse("flowchart TD\n A --> B\n %% @step show=A\n %% @step hide=* show=B", 0);
        Assert.Equal(new[] { "B" }, Tokens(doc.Steps[1].Visible));
    }

    [Fact]
    public void ShowAndHide_ApplyInWrittenOrder()
    {
        var doc = WalkthroughDirectiveParser.Parse("flowchart TD\n A --> B\n %% @step show=A hide=A", 0);
        Assert.Empty(doc.Steps[0].Visible);
    }

    [Theory]
    [InlineData("A", "node", "A", 0)]
    [InlineData("n:A", "node", "A", 0)]
    [InlineData("s:Group", "cluster", "Group", 0)]
    [InlineData("A>B", "edge", "A>B", 1)]
    [InlineData("A>B#2", "edge", "A>B", 2)]
    [InlineData("e:A>B#3", "edge", "A>B", 3)]
    [InlineData("p:Alice", "participant", "Alice", 0)]
    [InlineData("m:3", "message", "3", 3)]
    [InlineData("*", "all", "*", 0)]
    public void TargetGrammar(string token, string kind, string id, int occurrence)
    {
        Assert.True(WalkthroughDirectiveParser.TryParseTarget(token, "flowchart", null, out var target, out _));
        Assert.Equal(kind, target!.Kind);
        Assert.Equal(id, target.Id);
        Assert.Equal(occurrence, target.Occurrence);
    }

    [Theory]
    [InlineData("m:0")]
    [InlineData("m:x")]
    [InlineData("A>")]
    [InlineData(">B")]
    [InlineData("A>B#0")]
    [InlineData("A>B#x")]
    [InlineData("A>B>C")]
    public void InvalidTargets_AreRejected(string token)
    {
        Assert.False(WalkthroughDirectiveParser.TryParseTarget(token, "flowchart", null, out _, out var error));
        Assert.False(string.IsNullOrEmpty(error));
    }

    [Fact]
    public void EdgeTarget_HasFromAndTo()
    {
        WalkthroughDirectiveParser.TryParseTarget("Api>Db#2", "flowchart", null, out var target, out _);
        Assert.Equal("Api", target!.From);
        Assert.Equal("Db", target.To);
    }

    [Fact]
    public void UnknownIds_WarnWithLine_AndKeepStep()
    {
        var doc = WalkthroughDirectiveParser.Parse("flowchart TD\n A --> B\n %% @step show=A,Zed,A>B#2", 0);

        Assert.Single(doc.Steps);
        Assert.Contains(doc.Warnings, w => w.StartsWith("Line 3:") && w.Contains("Zed"));
        Assert.Contains(doc.Warnings, w => w.Contains("A>B#2"));
        Assert.Equal(3, doc.Steps[0].Visible.Count);
    }

    [Fact]
    public void KnownDuplicateEdge_NoWarning()
    {
        var doc = WalkthroughDirectiveParser.Parse("flowchart TD\n A --> B\n A -.-> B\n %% @step show=A>B#2", 0);
        Assert.Empty(doc.Warnings);
    }

    [Fact]
    public void Subgraph_IsKnownCluster()
    {
        var doc = WalkthroughDirectiveParser.Parse("flowchart TD\n subgraph G [Group]\n A\n end\n %% @step show=s:G,A", 0);
        Assert.Empty(doc.Warnings);
        Assert.Equal(WalkthroughTargetKinds.Cluster, doc.Steps[0].Visible[0].Kind);
    }

    [Fact]
    public void Sequence_ParticipantsAndMessages()
    {
        const string source = "sequenceDiagram\n Alice->>Bob: Hi\n Bob-->>Alice: Yo\n %% @step show=p:Alice,Bob,m:2";
        var doc = WalkthroughDirectiveParser.Parse(source, 0);

        Assert.Empty(doc.Warnings);
        Assert.Equal(new[] { "p:Alice", "p:Bob", "m:2" }, Tokens(doc.Steps[0].Visible));
    }

    [Fact]
    public void Sequence_MessageOutOfRange_Warns()
    {
        var doc = WalkthroughDirectiveParser.Parse("sequenceDiagram\n A->>B: x\n %% @step show=m:5", 0);
        Assert.Contains(doc.Warnings, w => w.Contains("m:5"));
    }

    [Fact]
    public void State_StarEdges_MapToPseudoStates()
    {
        var doc = WalkthroughDirectiveParser.Parse("stateDiagram-v2\n [*] --> Idle\n Idle --> [*]\n %% @step show=[*]>Idle,Idle,Idle>[*]", 0);

        Assert.Equal(new[] { "[*]start>Idle", "Idle", "Idle>[*]end" }, Tokens(doc.Steps[0].Visible));
        Assert.Empty(doc.Warnings);
    }

    [Fact]
    public void ErAndClass_KnownIds()
    {
        var er = WalkthroughDirectiveParser.Parse("erDiagram\n CUSTOMER ||--o{ ORDER : places\n %% @step show=CUSTOMER,ORDER,CUSTOMER>ORDER", 0);
        var cls = WalkthroughDirectiveParser.Parse("classDiagram\n Animal <|-- Duck\n %% @step show=Animal,Duck,Animal>Duck", 0);
        Assert.Empty(er.Warnings);
        Assert.Empty(cls.Warnings);
    }

    [Fact]
    public void OtherFamilies_AreNotValidated()
    {
        var doc = WalkthroughDirectiveParser.Parse("pie\n \"A\" : 1\n %% @step show=anything", 0);
        Assert.Empty(doc.Warnings);
        Assert.Single(doc.Steps);
    }

    [Fact]
    public void IntroNotes_BeforeFirstStep()
    {
        var doc = WalkthroughDirectiveParser.Parse("flowchart TD\n A\n %% @note Welcome\n %% @note  second line \n %% @step show=A\n %% @note s1", 0);
        Assert.Equal("Welcome\nsecond line", doc.IntroNotes);
        Assert.Equal("s1", doc.Steps[0].Notes);
    }

    [Fact]
    public void Notes_KeepInnerBlankLines()
    {
        var doc = WalkthroughDirectiveParser.Parse("flowchart TD\n A\n %% @step show=A\n %% @note a\n %% @note\n %% @note b", 0);
        Assert.Equal("a\n\nb", doc.Steps[0].Notes);
    }

    [Fact]
    public void Notes_CappedAt2000()
    {
        var sb = new StringBuilder("flowchart TD\n A\n %% @step show=A\n");
        for (var i = 0; i < 30; i++) sb.Append(" %% @note ").Append(new string('x', 100)).Append('\n');
        var doc = WalkthroughDirectiveParser.Parse(sb.ToString(), 0);
        Assert.True(doc.Steps[0].Notes!.Length <= WalkthroughDirectiveParser.MaxNotesLength);
        Assert.Contains(doc.Warnings, w => w.Contains("2,000"));
    }

    [Fact]
    public void Steps_CappedAt200()
    {
        var sb = new StringBuilder("flowchart TD\n A\n");
        for (var i = 0; i < 230; i++) sb.Append(" %% @step show=A\n");
        var doc = WalkthroughDirectiveParser.Parse(sb.ToString(), 0);
        Assert.Equal(200, doc.Steps.Count);
        Assert.Single(doc.Warnings, w => w.Contains("200 steps"));
    }

    [Fact]
    public void Targets_CappedAt2000PerStep()
    {
        var ids = string.Join(",", Enumerable.Range(0, 2100).Select(i => "n" + i));
        var doc = WalkthroughDirectiveParser.Parse("pie\n %% @step show=" + ids, 0);
        Assert.Equal(WalkthroughDirectiveParser.MaxTargetsPerStep, doc.Steps[0].Visible.Count);
        Assert.True(doc.Steps[0].Focus.Count <= WalkthroughDirectiveParser.MaxTargetsPerStep);
    }

    [Theory]
    [InlineData("zoom=2", "2")]
    [InlineData("zoom=1.25", "1.25")]
    [InlineData("zoom=FIT", "fit")]
    [InlineData("zoom=Auto", "auto")]
    [InlineData("zoom=9", "4")]
    [InlineData("zoom=0.5", "1")]
    [InlineData("zoom=big", "auto")]
    public void Zoom_Values(string option, string expected)
    {
        var doc = WalkthroughDirectiveParser.Parse("pie\n %% @step " + option, 0);
        Assert.Equal(expected, doc.Steps[0].Zoom);
    }

    [Fact]
    public void QuotedValues_WithEscapes()
    {
        var doc = WalkthroughDirectiveParser.Parse("flowchart TD\n A\n %% @step title=\"Say \\\"hi\\\" \\\\ bye\" show=\"s:My Group\"", 0);
        Assert.Equal("Say \"hi\" \\ bye", doc.Steps[0].Title);
        Assert.Equal("My Group", doc.Steps[0].Visible[0].Id);
    }

    [Fact]
    public void UnknownOptionAndBareWord_Warn()
    {
        var doc = WalkthroughDirectiveParser.Parse("pie\n %% @step colour=red oops", 0);
        Assert.Equal(2, doc.Warnings.Count);
        Assert.Single(doc.Steps);
    }

    [Theory]
    [InlineData("%% @step", true)]
    [InlineData("   %%   @step show=A", true)]
    [InlineData("\t%%@note hello", true)]
    [InlineData("%% @steps", false)]
    [InlineData("%% step", false)]
    [InlineData("A --> B %% @step", false)]
    [InlineData("%% @notes x", false)]
    [InlineData("", false)]
    public void DirectiveLineDetection(string line, bool expected) =>
        Assert.Equal(expected, WalkthroughDirectiveParser.IsDirectiveLine(line));

    [Fact]
    public void NoDirectives_EmptyDocumentWithTitle()
    {
        var doc = WalkthroughDirectiveParser.Parse("---\ntitle: My flow\n---\nflowchart TD\n A --> B", 2);
        Assert.Empty(doc.Steps);
        Assert.False(doc.FromDirectives);
        Assert.Equal("My flow", doc.Title);
        Assert.Equal(2, doc.DiagramIndex);
    }

    [Fact]
    public void Title_FromAccTitle_ElseDiagramNumber()
    {
        Assert.Equal("Checkout", WalkthroughDirectiveParser.Parse("flowchart TD\n accTitle: Checkout\n A", 0).Title);
        Assert.Equal("Diagram 4", WalkthroughDirectiveParser.Parse("flowchart TD\n A", 3).Title);
    }

    [Fact]
    public void HasSteps_AndHasDirectives()
    {
        Assert.True(WalkthroughDirectiveParser.HasSteps(SpecExample));
        Assert.False(WalkthroughDirectiveParser.HasSteps("flowchart TD\n %% @note only"));
        Assert.True(WalkthroughDirectiveParser.HasDirectives("flowchart TD\n %% @note only"));
        Assert.False(WalkthroughDirectiveParser.HasDirectives(null));
    }

    [Fact]
    public void ParseInDocument_FindsMarkdownFence()
    {
        const string md = "# T\n\n```mermaid\nflowchart TD\n A\n```\n\n```mermaid\nflowchart TD\n B\n %% @step show=B\n```\n";
        var doc = WalkthroughDirectiveParser.ParseInDocument(md, true, 1, out var firstLine);
        Assert.NotNull(doc);
        Assert.Equal(9, firstLine);
        Assert.Equal(3, doc!.Steps[0].SourceLine);
        Assert.Null(WalkthroughDirectiveParser.ParseInDocument(md, true, 5, out _));
    }

    [Fact]
    public void CrLf_IsHandled()
    {
        var doc = WalkthroughDirectiveParser.Parse(SpecExample.Replace("\n", "\r\n"), 0);
        Assert.Equal(3, doc.Steps.Count);
        Assert.Equal("Request arrives", doc.Steps[0].Title);
    }

    [Fact]
    public void Parse_IsDeterministic()
    {
        var a = WalkthroughDirectiveParser.Parse(SpecExample, 0);
        var b = WalkthroughDirectiveParser.Parse(SpecExample, 0);
        Assert.Equal(a.Steps.Select(s => s.Title + string.Join(",", Tokens(s.Visible))), b.Steps.Select(s => s.Title + string.Join(",", Tokens(s.Visible))));
    }

    [Property(MaxTest = 200)]
    public bool Fuzz_ArbitraryText_NeverThrows(string? text)
    {
        var doc = WalkthroughDirectiveParser.Parse(text, 0);
        return doc != null && doc.Steps.Count <= WalkthroughDirectiveParser.MaxSteps;
    }

    [Property(MaxTest = 200)]
    public bool Fuzz_DirectiveLines_NeverThrow(string? rest, string? rest2)
    {
        static string OneLine(string? s) => (s ?? string.Empty).Replace('\r', ' ').Replace('\n', ' ');
        rest = OneLine(rest);
        rest2 = OneLine(rest2);
        var source = "flowchart TD\n A --> B\n%% @step " + rest + "\n%% @note " + rest2 + "\n%% @step show=" + rest2;
        var doc = WalkthroughDirectiveParser.Parse(source, 0);
        return doc.Steps.Count == 2 && doc.Steps.All(s => s.Visible.Count <= WalkthroughDirectiveParser.MaxTargetsPerStep);
    }
}
