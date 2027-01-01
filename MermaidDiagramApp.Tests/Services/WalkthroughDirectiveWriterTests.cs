using System.Collections.Generic;
using System.Linq;
using FsCheck.Xunit;
using MermaidDiagramApp.Models;
using MermaidDiagramApp.Services;

namespace MermaidDiagramApp.Tests.Services;

public sealed class WalkthroughDirectiveWriterTests
{
    private const string Flow = "flowchart LR\n    Client --> API --> DB\n    subgraph G [My Group]\n    DB --> Cache\n    end";

    private static WalkthroughStep Step(int index, string title, string? notes, WalkthroughTarget[] visible, WalkthroughTarget[] focus, string zoom = "auto") =>
        new(index, title, notes, visible, focus, zoom, 0);

    private static WalkthroughDocument Doc(string? intro, params WalkthroughStep[] steps) =>
        new(0, "Diagram 1", intro, steps, System.Array.Empty<string>());

    private static WalkthroughTarget N(string id) => WalkthroughTarget.ForNode(id);

    private static WalkthroughTarget E(string from, string to, int k = 1) => WalkthroughTarget.ForEdge(from, to, k);

    private static WalkthroughDocument RoundTrip(string baseSource, WalkthroughDocument doc) =>
        WalkthroughDirectiveParser.Parse(baseSource + "\n" + string.Join("\n", WalkthroughDirectiveWriter.Write(doc)), doc.DiagramIndex);

    private static void AssertSame(WalkthroughDocument expected, WalkthroughDocument actual)
    {
        Assert.Equal(expected.IntroNotes, actual.IntroNotes);
        Assert.Equal(expected.Steps.Count, actual.Steps.Count);
        for (var i = 0; i < expected.Steps.Count; i++)
        {
            var e = expected.Steps[i];
            var a = actual.Steps[i];
            Assert.Equal(e.Title, a.Title);
            Assert.Equal(e.Notes, a.Notes);
            Assert.Equal(e.Visible, a.Visible);
            Assert.Equal(e.Focus, a.Focus);
            Assert.Equal(e.Zoom, a.Zoom);
        }
    }

    [Fact]
    public void Write_SpecShapedLines()
    {
        var doc = Doc(null,
            Step(0, "Request arrives", "The client calls the API.", new[] { N("Client"), E("Client", "API") }, new[] { N("API") }, "1.6"),
            Step(1, "Step 2", null, new[] { N("Client"), E("Client", "API"), E("API", "DB"), N("DB") }, new[] { E("API", "DB"), N("DB") }),
            Step(2, "Whole picture", null, new[] { WalkthroughTarget.Everything }, System.Array.Empty<WalkthroughTarget>(), "fit"));

        var lines = WalkthroughDirectiveWriter.Write(doc);

        Assert.Equal(new[]
        {
            "    %% @step title=\"Request arrives\" show=Client,Client>API focus=API zoom=1.6",
            "    %% @note The client calls the API.",
            "    %% @step title=\"Step 2\" show=API>DB,DB",
            "    %% @step title=\"Whole picture\" show=* focus=none zoom=fit"
        }, lines);
    }

    [Fact]
    public void RoundTrip_SpecExample()
    {
        const string source = "flowchart LR\n    Client --> API --> DB\n" +
            "    %% @step title=\"Request arrives\" show=Client,Client>API focus=API zoom=1.6\n" +
            "    %% @note The client calls the public API over HTTPS.\n" +
            "    %% @step show=API>DB,DB focus=DB\n" +
            "    %% @step title=\"Whole picture\" show=* focus=none zoom=fit";
        var doc = WalkthroughDirectiveParser.Parse(source, 0);
        AssertSame(doc, RoundTrip("flowchart LR\n    Client --> API --> DB", doc));
    }

    [Fact]
    public void RoundTrip_AutoStepperFlowchart()
    {
        var doc = WalkthroughAutoStepper.Generate(Flow, 0);
        AssertSame(doc, RoundTrip(Flow, doc));
    }

    [Theory]
    [InlineData("sequenceDiagram\n participant A as Alice\n A->>B: Hello\n B-->>A: Hi\n B->>C: go")]
    [InlineData("stateDiagram-v2\n [*] --> Idle\n Idle --> Run\n Run --> [*]")]
    [InlineData("erDiagram\n CUSTOMER ||--o{ ORDER : places\n CUSTOMER ||--o{ ORDER : returns")]
    [InlineData("classDiagram\n Animal <|-- Duck\n Duck --> Pond")]
    [InlineData("flowchart TD\n A --> B\n A --> B\n B --> A")]
    [InlineData("pie\n \"A\" : 1")]
    public void RoundTrip_AutoStepperFamilies(string source)
    {
        var doc = WalkthroughAutoStepper.Generate(source, 0);
        var back = RoundTrip(source, doc);
        AssertSame(doc, back);
        Assert.Empty(back.Warnings);
    }

    [Fact]
    public void RoundTrip_IntroAndMultilineNotes()
    {
        var doc = Doc("Intro line 1\nIntro line 2",
            Step(0, "One", "a\n\nb", new[] { N("Client") }, new[] { N("Client") }));
        AssertSame(doc, RoundTrip(Flow, doc));
    }

    [Fact]
    public void RoundTrip_Hide()
    {
        var doc = Doc(null,
            Step(0, "One", null, new[] { N("Client"), N("API") }, new[] { N("Client"), N("API") }),
            Step(1, "Two", null, new[] { N("API"), N("DB") }, new[] { N("DB") }));
        var lines = WalkthroughDirectiveWriter.Write(doc);
        Assert.Contains("hide=Client show=DB", lines[1]);
        AssertSame(doc, RoundTrip(Flow, doc));
    }

    [Fact]
    public void RoundTrip_ReorderedVisible_UsesHideStar()
    {
        var doc = Doc(null,
            Step(0, "One", null, new[] { N("Client"), N("API") }, new[] { N("Client"), N("API") }),
            Step(1, "Two", null, new[] { N("API"), N("Client") }, new[] { N("API") }));
        Assert.Contains("hide=*", WalkthroughDirectiveWriter.Write(doc)[1]);
        AssertSame(doc, RoundTrip(Flow, doc));
    }

    [Fact]
    public void RoundTrip_AfterEverything_BackToSubset()
    {
        var doc = Doc(null,
            Step(0, "All", null, new[] { WalkthroughTarget.Everything }, new[] { WalkthroughTarget.Everything }),
            Step(1, "Subset", null, new[] { N("DB") }, new[] { N("DB") }));
        AssertSame(doc, RoundTrip(Flow, doc));
    }

    [Fact]
    public void RoundTrip_EverythingTwice_WithFocus()
    {
        var doc = Doc(null,
            Step(0, "All", null, new[] { WalkthroughTarget.Everything }, System.Array.Empty<WalkthroughTarget>(), "fit"),
            Step(1, "Focus DB", null, new[] { WalkthroughTarget.Everything }, new[] { N("DB") }, "2.5"));
        AssertSame(doc, RoundTrip(Flow, doc));
    }

    [Fact]
    public void RoundTrip_EmptyFocusWithShow_WritesFocusNone()
    {
        var doc = Doc(null, Step(0, "One", null, new[] { N("API") }, System.Array.Empty<WalkthroughTarget>()));
        Assert.Contains("focus=none", WalkthroughDirectiveWriter.Write(doc)[0]);
        AssertSame(doc, RoundTrip(Flow, doc));
    }

    [Fact]
    public void RoundTrip_QuotedTitleAndClusterWithSpaces()
    {
        var doc = Doc(null, Step(0, "Say \"hi\" \\ now", null, new[] { WalkthroughTarget.ForCluster("My Group") }, new[] { WalkthroughTarget.ForCluster("My Group") }));
        var line = WalkthroughDirectiveWriter.Write(doc)[0];
        Assert.Contains("show=\"s:My Group\"", line);
        AssertSame(doc, RoundTrip(Flow, doc));
    }

    [Fact]
    public void RoundTrip_DuplicateEdgesAndMessages()
    {
        var doc = Doc(null,
            Step(0, "Edges", null, new[] { E("A", "B"), E("A", "B", 2), WalkthroughTarget.ForMessage(3), WalkthroughTarget.ForParticipant("Alice") },
                new[] { E("A", "B", 2) }));
        var line = WalkthroughDirectiveWriter.Write(doc)[0];
        Assert.Contains("show=A>B,A>B#2,m:3,p:Alice", line);
        Assert.Contains("focus=A>B#2", line);
        AssertSame(doc, RoundTrip("pie", doc));
    }

    [Fact]
    public void Write_MultilineTitle_BecomesOneLine()
    {
        var doc = Doc(null, Step(0, "Two\nlines", null, new[] { N("A") }, new[] { N("A") }));
        Assert.Contains("title=\"Two lines\"", WalkthroughDirectiveWriter.Write(doc)[0]);
    }

    [Fact]
    public void Write_AutoZoomOmitted()
    {
        var doc = Doc(null, Step(0, "One", null, new[] { N("A") }, new[] { N("A") }));
        Assert.DoesNotContain("zoom", WalkthroughDirectiveWriter.Write(doc)[0]);
    }

    [Fact]
    public void Write_AllLinesAreDirectives()
    {
        var doc = WalkthroughAutoStepper.Generate(Flow, 0);
        Assert.All(WalkthroughDirectiveWriter.Write(doc), l => Assert.True(WalkthroughDirectiveParser.IsDirectiveLine(l)));
    }

    [Fact]
    public void Write_Null_Throws() => Assert.Throws<System.ArgumentNullException>(() => WalkthroughDirectiveWriter.Write(null!));

    // ---- BuildSourceEdit ----

    private static string ApplyEdit(string text, bool isMarkdown, int index, IReadOnlyList<string> lines)
    {
        var edit = WalkthroughDirectiveWriter.BuildSourceEdit(text, isMarkdown, index, lines);
        Assert.NotNull(edit);
        Assert.True(MermaidSourceEditService.TryApply(text, edit!, out var result));
        return result;
    }

    [Fact]
    public void SourceEdit_InsertsAtEndOfMmd()
    {
        var result = ApplyEdit("flowchart LR\n A --> B\n", false, 0, new[] { "    %% @step show=A" });
        Assert.Equal("flowchart LR\n A --> B\n    %% @step show=A\n", result);
    }

    [Fact]
    public void SourceEdit_InsertsBeforeClosingFence()
    {
        const string md = "# T\n\n```mermaid\nflowchart LR\n A --> B\n\n```\n\nText";
        var result = ApplyEdit(md, true, 0, new[] { "    %% @step show=A" });
        Assert.Equal("# T\n\n```mermaid\nflowchart LR\n A --> B\n    %% @step show=A\n\n```\n\nText", result);
    }

    [Fact]
    public void SourceEdit_ReplacesContiguousInPlace()
    {
        const string text = "flowchart LR\n %% @step show=A\n %% @note old\n A --> B";
        var result = ApplyEdit(text, false, 0, new[] { "    %% @step show=B" });
        Assert.Equal("flowchart LR\n    %% @step show=B\n A --> B", result);
    }

    [Fact]
    public void SourceEdit_NonContiguous_RemovesAndAppends()
    {
        const string text = "flowchart LR\n %% @step show=A\n A --> B\n %% @step show=B\n C";
        var result = ApplyEdit(text, false, 0, new[] { "    %% @step show=C" });
        Assert.Equal("flowchart LR\n A --> B\n C\n    %% @step show=C", result);
    }

    [Fact]
    public void SourceEdit_SecondDiagramOnly()
    {
        const string md = "```mermaid\nflowchart LR\n A\n```\n\n```mermaid\nflowchart LR\n B\n```";
        var result = ApplyEdit(md, true, 1, new[] { "%% @step show=B" });
        Assert.Equal("```mermaid\nflowchart LR\n A\n```\n\n```mermaid\nflowchart LR\n B\n%% @step show=B\n```", result);
    }

    [Theory]
    [InlineData("```mermaid\n```", true, 0)]
    [InlineData("flowchart LR\n A", false, 1)]
    [InlineData("", false, 0)]
    [InlineData("flowchart LR", false, -1)]
    public void SourceEdit_NullWhenNoTarget(string text, bool isMarkdown, int index) =>
        Assert.Null(WalkthroughDirectiveWriter.BuildSourceEdit(text, isMarkdown, index, new[] { "%% @step" }));

    [Fact]
    public void SourceEdit_IsOneContiguousEdit_WithExpectedLines()
    {
        var edit = WalkthroughDirectiveWriter.BuildSourceEdit("flowchart LR\n A --> B", false, 0, new[] { "%% @step show=A", "%% @step show=B" })!;
        Assert.Equal(2, edit.StartLine);
        Assert.Equal(1, edit.RemoveLineCount);
        Assert.Equal(new[] { " A --> B" }, edit.ExpectedOldLines);
        Assert.Equal(3, edit.NewLines.Count);
    }

    [Property(MaxTest = 100)]
    public bool Property_AutoThenWriteThenParse_IsStable(int seed)
    {
        var random = new System.Random(seed);
        var sb = new System.Text.StringBuilder("flowchart TD\n");
        var count = random.Next(1, 12);
        for (var i = 0; i < count; i++)
        {
            sb.Append(" N").Append(random.Next(0, 8)).Append(" --> N").Append(random.Next(0, 8)).Append('\n');
            if (random.Next(4) == 0) sb.Append(" subgraph S").Append(i).Append("\n N").Append(random.Next(0, 8)).Append("\n end\n");
        }
        var source = sb.ToString().TrimEnd('\n');
        var doc = WalkthroughAutoStepper.Generate(source, 0, new WalkthroughAutoOptions { GroupBySubgraph = random.Next(2) == 0 });
        var back = RoundTrip(source, doc);
        if (back.Steps.Count != doc.Steps.Count) return false;
        for (var i = 0; i < doc.Steps.Count; i++)
        {
            if (!doc.Steps[i].Visible.SequenceEqual(back.Steps[i].Visible) || !doc.Steps[i].Focus.SequenceEqual(back.Steps[i].Focus)
                || doc.Steps[i].Title != back.Steps[i].Title || doc.Steps[i].Zoom != back.Steps[i].Zoom) return false;
        }
        return true;
    }
}
