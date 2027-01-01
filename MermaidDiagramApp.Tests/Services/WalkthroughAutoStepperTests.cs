using System.Linq;
using System.Text;
using FsCheck.Xunit;
using MermaidDiagramApp.Models;
using MermaidDiagramApp.Services;

namespace MermaidDiagramApp.Tests.Services;

public sealed class WalkthroughAutoStepperTests
{
    private static readonly WalkthroughAutoOptions NoGroups = new() { GroupBySubgraph = false };

    private static WalkthroughDocument Gen(string source, WalkthroughAutoOptions? o = null) => WalkthroughAutoStepper.Generate(source, 0, o);

    private static string[] Titles(WalkthroughDocument doc) => doc.Steps.Select(s => s.Title).ToArray();

    private static string[] Tokens(System.Collections.Generic.IEnumerable<WalkthroughTarget> targets) => targets.Select(t => t.ToToken()).ToArray();

    /// <summary>The node revealed by each content step (last node-kind target of the step's focus).</summary>
    private static string[] NodeOrder(WalkthroughDocument doc) =>
        doc.Steps.Take(doc.Steps.Count - 1).Select(s => s.Focus.Last(t => t.Kind == WalkthroughTargetKinds.Node).Id).ToArray();

    [Fact]
    public void Flowchart_LinearChain_TopologicalOrder()
    {
        var doc = Gen("flowchart LR\n C --> D\n A --> B --> C");
        Assert.Equal(new[] { "A", "B", "C", "D" }, NodeOrder(doc));
    }

    [Fact]
    public void Flowchart_Ties_ByFirstAppearance()
    {
        var doc = Gen("flowchart TD\n Z --> M\n Y --> M\n X");
        Assert.Equal(new[] { "Z", "Y", "M", "X" }, NodeOrder(doc));
    }

    [Fact]
    public void Flowchart_ReadyNodeWithLowerIndexWins()
    {
        // After A, B (index 1) and D (index 3) are ready; after B, C (index 2) becomes ready and beats D
        var doc = Gen("flowchart TD\n A --> B\n B --> C\n A --> D");
        Assert.Equal(new[] { "A", "B", "C", "D" }, NodeOrder(doc));
    }

    [Fact]
    public void Flowchart_Cycle_BrokenAtEarliestDeclared()
    {
        var doc = Gen("flowchart TD\n B --> C\n C --> B\n A --> B");
        // A is the only in-degree-0 node; then B still waits for C, so the cycle is broken at B (earliest remaining)
        Assert.Equal(new[] { "A", "B", "C" }, NodeOrder(doc));
    }

    [Fact]
    public void Flowchart_PureCycle_StartsAtFirstNode()
    {
        var doc = Gen("flowchart TD\n P --> Q --> R --> P");
        Assert.Equal(new[] { "P", "Q", "R" }, NodeOrder(doc));
    }

    [Fact]
    public void Flowchart_StepRevealsIncomingEdgesFromVisibleNodes()
    {
        var doc = Gen("flowchart LR\n A --> B\n A --> C\n B --> C");
        var cStep = doc.Steps[2];
        Assert.Contains("A>C", Tokens(cStep.Visible));
        Assert.Contains("B>C", Tokens(cStep.Visible));
        Assert.Equal(new[] { "C", "A>C", "B>C" }, Tokens(cStep.Focus));
    }

    [Fact]
    public void Flowchart_BackEdgeAppearsOnceBothEndsVisible()
    {
        var doc = Gen("flowchart LR\n A --> B\n B --> A");
        Assert.Contains("B>A", Tokens(doc.Steps[1].Visible));
    }

    [Fact]
    public void Flowchart_DuplicateEdges_UseOccurrence()
    {
        var doc = Gen("flowchart LR\n A --> B\n A -.-> B");
        Assert.Contains("A>B#2", Tokens(doc.Steps[1].Visible));
        Assert.Contains("A>B", Tokens(doc.Steps[1].Visible));
    }

    [Fact]
    public void Flowchart_TitlesFromLabels()
    {
        var doc = Gen("flowchart LR\n A[Start here] --> B((Second<br/>line))");
        Assert.Equal(new[] { "Start here", "Second line", "Whole picture" }, Titles(doc));
    }

    [Fact]
    public void Flowchart_LongLabel_CappedAt60()
    {
        var doc = Gen("flowchart LR\n A[" + new string('w', 90) + "]");
        Assert.Equal(60, doc.Steps[0].Title.Length);
        Assert.EndsWith("…", doc.Steps[0].Title);
    }

    [Fact]
    public void Flowchart_GroupBySubgraph_OneStepTitledWithSubgraph()
    {
        var doc = Gen("flowchart LR\n A --> B\n subgraph G [Backend]\n B --> C\n end\n C --> D");
        Assert.Equal(new[] { "A", "Backend", "D", "Whole picture" }, Titles(doc));
        var group = doc.Steps[1];
        Assert.Equal(new[] { "s:G", "B", "C", "A>B", "B>C" }, Tokens(group.Focus));
    }

    [Fact]
    public void Flowchart_WithoutGrouping_ClusterRevealedWithFirstMember()
    {
        var doc = Gen("flowchart LR\n A --> B\n subgraph G [Backend]\n B --> C\n end", NoGroups);
        Assert.Equal(new[] { "A", "B", "C", "Whole picture" }, Titles(doc));
        Assert.Equal(new[] { "s:G", "B", "A>B" }, Tokens(doc.Steps[1].Focus));
        Assert.DoesNotContain(doc.Steps[2].Focus, t => t.Kind == WalkthroughTargetKinds.Cluster);
    }

    [Fact]
    public void Flowchart_NestedSubgraphs_RevealParentChain()
    {
        var doc = Gen("flowchart TD\n subgraph O [Outer]\n subgraph I [Inner]\n X\n end\n end", NoGroups);
        Assert.Equal(new[] { "s:O", "s:I", "X" }, Tokens(doc.Steps[0].Focus));
    }

    [Fact]
    public void LastStep_IsWholePicture()
    {
        var doc = Gen("flowchart LR\n A --> B");
        var last = doc.Steps[^1];
        Assert.Equal(WalkthroughAutoStepper.WholePictureTitle, last.Title);
        Assert.Equal(new[] { WalkthroughTarget.Everything }, last.Visible);
        Assert.Empty(last.Focus);
        Assert.Equal("fit", last.Zoom);
    }

    [Fact]
    public void Steps_AreIndexedAndCumulative()
    {
        var doc = Gen("flowchart LR\n A --> B --> C");
        for (var i = 0; i < doc.Steps.Count; i++) Assert.Equal(i, doc.Steps[i].Index);
        for (var i = 1; i < doc.Steps.Count - 1; i++)
        {
            Assert.True(doc.Steps[i - 1].Visible.All(t => doc.Steps[i].Visible.Contains(t)));
        }
        Assert.All(doc.Steps.Take(doc.Steps.Count - 1), s => Assert.Equal("auto", s.Zoom));
    }

    [Fact]
    public void Sequence_OneStepPerMessage_WithParticipants()
    {
        var doc = Gen("sequenceDiagram\n participant A as Alice\n A->>B: Hello\n B-->>A: Hi back\n B->>C: ");
        Assert.Equal(4, doc.Steps.Count);
        Assert.Equal("Hello", doc.Steps[0].Title);
        Assert.Equal(new[] { "p:A", "p:B", "m:1" }, Tokens(doc.Steps[0].Focus));
        Assert.Equal(new[] { "m:2" }, Tokens(doc.Steps[1].Focus));
        Assert.Equal("B → C", doc.Steps[2].Title);
        Assert.Equal(new[] { "p:C", "m:3" }, Tokens(doc.Steps[2].Focus));
    }

    [Fact]
    public void State_BfsFromStart()
    {
        var doc = Gen("stateDiagram-v2\n [*] --> Idle\n Idle --> Running\n Idle --> Paused\n Running --> Done\n Done --> [*]");
        Assert.Equal(new[] { "Idle", "Running", "Paused", "Done", "Whole picture" }, Titles(doc));
    }

    [Fact]
    public void State_PseudoStatesRevealedWithNeighbour()
    {
        var doc = Gen("stateDiagram-v2\n [*] --> Idle\n Idle --> [*]");
        var tokens = Tokens(doc.Steps[0].Visible);
        Assert.Contains("[*]start", tokens);
        Assert.Contains("[*]end", tokens);
        Assert.Contains("[*]start>Idle", tokens);
        Assert.Contains("Idle>[*]end", tokens);
    }

    [Fact]
    public void State_Unreached_AfterBfs_InDeclarationOrder()
    {
        var doc = Gen("stateDiagram-v2\n Lonely\n [*] --> A\n Other --> B");
        Assert.Equal(new[] { "A", "Lonely", "Other", "B", "Whole picture" }, Titles(doc));
    }

    [Fact]
    public void State_Composite_EnteredThroughInnerStart()
    {
        var doc = Gen("stateDiagram-v2\n [*] --> Active\n state Active {\n [*] --> Inner\n }");
        var titles = Titles(doc);
        Assert.Equal("Active", titles[0]);
        Assert.Equal("Inner", titles[1]);
        Assert.Contains("Active/[*]start", Tokens(doc.Steps[1].Visible));
        Assert.Contains("Active", Tokens(doc.Steps[1].Visible));
    }

    [Fact]
    public void Er_DeclarationOrder_WithRelationships()
    {
        var doc = Gen("erDiagram\n CUSTOMER ||--o{ ORDER : places\n ORDER ||--|{ LINE : contains\n CUSTOMER ||--o{ ORDER : returns");
        Assert.Equal(new[] { "CUSTOMER", "ORDER", "LINE", "Whole picture" }, Titles(doc));
        Assert.Equal(new[] { "ORDER", "CUSTOMER>ORDER", "CUSTOMER>ORDER#2" }, Tokens(doc.Steps[1].Focus));
    }

    [Fact]
    public void Class_DeclarationOrder_WithRelationships()
    {
        var doc = Gen("classDiagram\n class Animal\n class Duck\n Animal <|-- Duck\n Duck --> Pond");
        Assert.Equal(new[] { "Animal", "Duck", "Pond", "Whole picture" }, Titles(doc));
        Assert.Contains("Animal>Duck", Tokens(doc.Steps[1].Focus));
        Assert.Contains("Duck>Pond", Tokens(doc.Steps[2].Focus));
    }

    [Theory]
    [InlineData("pie\n \"A\" : 1")]
    [InlineData("gantt\n title X")]
    [InlineData("mindmap\n root")]
    [InlineData("")]
    [InlineData("not a diagram")]
    public void OtherFamilies_SingleWholePictureStep(string source)
    {
        var doc = Gen(source);
        Assert.Single(doc.Steps);
        Assert.Equal("Whole picture", doc.Steps[0].Title);
        Assert.True(doc.Steps[0].ShowsEverything);
    }

    [Fact]
    public void MaxSteps_TruncatesAndKeepsWholePicture()
    {
        var sb = new StringBuilder("flowchart LR\n");
        for (var i = 0; i < 60; i++) sb.Append(" N").Append(i).Append(" --> N").Append(i + 1).Append('\n');
        var doc = Gen(sb.ToString(), new WalkthroughAutoOptions { MaxSteps = 10 });
        Assert.Equal(10, doc.Steps.Count);
        Assert.Equal("Whole picture", doc.Steps[^1].Title);
        Assert.Single(doc.Warnings);
    }

    [Fact]
    public void MaxSteps_DefaultIs40()
    {
        var sb = new StringBuilder("flowchart LR\n");
        for (var i = 0; i < 60; i++) sb.Append(" N").Append(i).Append('\n');
        var doc = Gen(sb.ToString());
        Assert.Equal(40, new WalkthroughAutoOptions().MaxSteps);
        Assert.True(new WalkthroughAutoOptions().GroupBySubgraph);
        Assert.Equal(40, doc.Steps.Count);
    }

    [Theory]
    [InlineData(0, 2)]
    [InlineData(1, 2)]
    [InlineData(1000, 61)]
    public void MaxSteps_IsClamped(int max, int expected)
    {
        var sb = new StringBuilder("flowchart LR\n");
        for (var i = 0; i < 60; i++) sb.Append(" N").Append(i).Append('\n');
        Assert.Equal(expected, Gen(sb.ToString(), new WalkthroughAutoOptions { MaxSteps = max }).Steps.Count);
    }

    [Fact]
    public void Document_Metadata()
    {
        var doc = WalkthroughAutoStepper.Generate("flowchart LR\n accTitle: Flow\n A", 3, null);
        Assert.Equal(3, doc.DiagramIndex);
        Assert.Equal("Flow", doc.Title);
        Assert.False(doc.FromDirectives);
        Assert.Null(doc.IntroNotes);
        Assert.Equal("flowchart", doc.DiagramType);
        Assert.All(doc.Steps, s => Assert.Equal(0, s.SourceLine));
    }

    [Fact]
    public void Generate_IsDeterministic()
    {
        const string source = "flowchart LR\n A --> B\n subgraph G\n B --> C\n end\n C --> A";
        var a = Gen(source);
        var b = Gen(source);
        Assert.Equal(a.Steps.Select(s => s.Title + "|" + string.Join(",", Tokens(s.Visible))), b.Steps.Select(s => s.Title + "|" + string.Join(",", Tokens(s.Visible))));
    }

    [Fact]
    public void Output_ParsesBackThroughWriter()
    {
        var doc = Gen("flowchart LR\n A --> B\n subgraph G [Group]\n B --> C\n end");
        var source = "flowchart LR\n A --> B\n subgraph G [Group]\n B --> C\n end\n" + string.Join("\n", WalkthroughDirectiveWriter.Write(doc));
        var parsed = WalkthroughDirectiveParser.Parse(source, 0);
        Assert.Empty(parsed.Warnings);
        Assert.Equal(doc.Steps.Count, parsed.Steps.Count);
    }

    [Property(MaxTest = 150)]
    public bool Fuzz_NeverThrows_AndEndsWithWholePicture(string? body, bool group)
    {
        foreach (var header in new[] { "flowchart TD\n", "sequenceDiagram\n", "stateDiagram-v2\n", "erDiagram\n", "classDiagram\n", "" })
        {
            var doc = WalkthroughAutoStepper.Generate(header + body, 0, new WalkthroughAutoOptions { GroupBySubgraph = group });
            if (doc.Steps.Count == 0 || doc.Steps[^1].Title != WalkthroughAutoStepper.WholePictureTitle) return false;
        }
        return true;
    }
}
